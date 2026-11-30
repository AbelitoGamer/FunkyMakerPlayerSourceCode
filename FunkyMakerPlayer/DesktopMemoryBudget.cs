#if !ANDROID && !BLAZORGL
using System;
using System.Runtime.InteropServices;

namespace FunkyMakerPlayer;

/// <summary>
/// Queries real GPU VRAM (when exposed by OpenGL vendor extensions on Windows/Linux) with a
/// physical system-RAM fallback via <see cref="GC.GetGCMemoryInfo"/>, and computes generous
/// desktop budgets for <see cref="AtlasPacker"/> and <see cref="FnmmSceneRenderer"/>.
///
/// Compared to Android (<see cref="Platforms.Android.AndroidMemoryBudget"/>), desktop 64-bit
/// systems get much higher VRAM budgets and up to 16384px atlas pages when GPU VRAM / RAM allows,
/// while still protecting lower-VRAM GPUs (e.g. 1-2 GB cards) and 32-bit processes from OOM.
/// </summary>
public static class DesktopMemoryBudget
{
    private const long MB = 1024L * 1024L;
    private const int GL_GPU_MEMORY_INFO_DEDICATED_VIDMEM_NVX = 0x9047;
    private const int GL_GPU_MEMORY_INFO_CURRENT_AVAILABLE_VIDMEM_NVX = 0x9049;
    private const int GL_TEXTURE_FREE_MEMORY_ATI = 0x87FC;

    [DllImport("opengl32.dll", EntryPoint = "glGetIntegerv")]
    private static extern void glGetIntegerv_Windows(int pname, out int value);

    [DllImport("opengl32.dll", EntryPoint = "glGetIntegerv")]
    private static extern void glGetIntegerv_Array_Windows(int pname, [Out] int[] values);

    [DllImport("opengl32.dll", EntryPoint = "glGetError")]
    private static extern uint glGetError_Windows();

    [DllImport("libGL.so.1", EntryPoint = "glGetIntegerv")]
    private static extern void glGetIntegerv_Linux(int pname, out int value);

    [DllImport("libGL.so.1", EntryPoint = "glGetIntegerv")]
    private static extern void glGetIntegerv_Array_Linux(int pname, [Out] int[] values);

    [DllImport("libGL.so.1", EntryPoint = "glGetError")]
    private static extern uint glGetError_Linux();

    private static readonly object _glCacheLock = new();
    private static long _cachedDedicatedVramBytes;
    private static long _cachedAvailVramBytes;
    private static string _cachedVramSource = "SystemRAM";

    public readonly struct Snapshot
    {
        public long DedicatedVramBytes { get; init; }
        public long AvailVramBytes { get; init; }
        public long TotalRamBytes { get; init; }
        public long EffectiveVramBytes { get; init; }
        public string Source { get; init; }
        public bool Is64Bit { get; init; }

        public long LevelVramBudgetBytes { get; init; }
        public long StripVramBudgetBytes { get; init; }
        public float MinAdaptiveScale { get; init; }
        public int MaxAtlasPageDim { get; init; }
    }

    private static void DrainGlErrors(bool windows)
    {
        for (int i = 0; i < 16; i++)
        {
            uint err = windows ? glGetError_Windows() : glGetError_Linux();
            if (err == 0) break;
        }
    }

    private static uint ReadGlError(bool windows)
        => windows ? glGetError_Windows() : glGetError_Linux();

    private static void ProbeOpenGlVramOnMainThread()
    {
        try
        {
            bool windows = OperatingSystem.IsWindows();
            long dedicated = 0;
            long avail = 0;
            string source = "SystemRAM";

            // Drain any unrelated prior GL errors so extension probing checks only its own result.
            DrainGlErrors(windows);

            int nvDedicatedKb = 0;
            if (windows) glGetIntegerv_Windows(GL_GPU_MEMORY_INFO_DEDICATED_VIDMEM_NVX, out nvDedicatedKb);
            else glGetIntegerv_Linux(GL_GPU_MEMORY_INFO_DEDICATED_VIDMEM_NVX, out nvDedicatedKb);

            if (ReadGlError(windows) == 0 && nvDedicatedKb > 0 && nvDedicatedKb <= 256L * 1024 * 1024)
            {
                dedicated = nvDedicatedKb * 1024L;
                source = "GL_NVX";

                int nvAvailKb = 0;
                if (windows) glGetIntegerv_Windows(GL_GPU_MEMORY_INFO_CURRENT_AVAILABLE_VIDMEM_NVX, out nvAvailKb);
                else glGetIntegerv_Linux(GL_GPU_MEMORY_INFO_CURRENT_AVAILABLE_VIDMEM_NVX, out nvAvailKb);

                if (ReadGlError(windows) == 0 && nvAvailKb > 0 && nvAvailKb <= nvDedicatedKb * 2L)
                    avail = nvAvailKb * 1024L;
                else
                    DrainGlErrors(windows);
            }
            else
            {
                DrainGlErrors(windows);

                int[] atiMem = new int[4];
                if (windows) glGetIntegerv_Array_Windows(GL_TEXTURE_FREE_MEMORY_ATI, atiMem);
                else glGetIntegerv_Array_Linux(GL_TEXTURE_FREE_MEMORY_ATI, atiMem);

                if (ReadGlError(windows) == 0 && atiMem[0] > 0 && atiMem[0] <= 256L * 1024 * 1024)
                {
                    dedicated = atiMem[0] * 1024L;
                    avail = atiMem[0] * 1024L;
                    source = "GL_ATI";
                }
                else
                {
                    DrainGlErrors(windows);
                }
            }

            lock (_glCacheLock)
            {
                _cachedDedicatedVramBytes = dedicated;
                _cachedAvailVramBytes = avail;
                _cachedVramSource = source;
            }
        }
        catch
        {
            // OpenGL context unavailable or vendor library missing — keep RAM fallback.
        }
    }

    /// <summary>
    /// Computes desktop VRAM budgets. Set <paramref name="allowGlProbe"/> to <c>true</c> only
    /// when called from the OpenGL main thread.
    /// </summary>
    public static Snapshot Query(bool allowGlProbe = false)
    {
        if (allowGlProbe)
            ProbeOpenGlVramOnMainThread();

        long dedicated;
        long avail;
        string source;
        lock (_glCacheLock)
        {
            dedicated = _cachedDedicatedVramBytes;
            avail = _cachedAvailVramBytes;
            source = _cachedVramSource;
        }

        bool is64Bit = Environment.Is64BitProcess;
        long totalRam = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if (totalRam <= 0)
            totalRam = is64Bit ? 8192L * MB : 2048L * MB;

        // Integrated GPUs (e.g. Intel/VM) don't expose NVX/ATI VRAM queries and share system RAM.
        long effectiveVram = dedicated > 0
            ? dedicated
            : Math.Max(512L * MB, totalRam / 2);

        long levelBudget;
        long stripBudget;
        float minScale;
        int maxPageDim;

        if (!is64Bit)
        {
            levelBudget = Math.Clamp(effectiveVram / 4, 112L * MB, 256L * MB);
            stripBudget = Math.Clamp(levelBudget / 6, 16L * MB, 32L * MB);
            minScale = 0.15f;
            maxPageDim = 4096;
        }
        else
        {
            minScale = 0.25f;
            long vramMb = effectiveVram / MB;

            if (vramMb <= 1536) // <= 1.5 GB VRAM (or <= 3 GB shared RAM)
            {
                levelBudget = Math.Max(512L * MB, (long)(effectiveVram * 0.65));
                stripBudget = 128L * MB;
                maxPageDim = 4096;
            }
            else if (vramMb <= 3072) // ~2-3 GB VRAM (or ~4-6 GB shared RAM)
            {
                levelBudget = (long)(effectiveVram * 0.72);
                stripBudget = 256L * MB;
                maxPageDim = 8192;
            }
            else if (vramMb <= 5120) // ~4 GB VRAM (or ~8-10 GB shared RAM)
            {
                levelBudget = (long)(effectiveVram * 0.78);
                stripBudget = 512L * MB;
                maxPageDim = 16384;
            }
            else // 6+ GB VRAM (or 12+ GB shared RAM)
            {
                levelBudget = (long)(effectiveVram * 0.80);
                stripBudget = Math.Clamp(effectiveVram / 6, 768L * MB, 2048L * MB);
                maxPageDim = 16384;
            }

            if (avail > 0)
            {
                long availCap = Math.Max(512L * MB, (long)(avail * 0.90));
                if (levelBudget > availCap)
                    levelBudget = availCap;
            }
        }

        if (stripBudget > levelBudget / 2)
            stripBudget = Math.Max(16L * MB, levelBudget / 2);

        return new Snapshot
        {
            DedicatedVramBytes = dedicated,
            AvailVramBytes = avail,
            TotalRamBytes = totalRam,
            EffectiveVramBytes = effectiveVram,
            Source = source,
            Is64Bit = is64Bit,
            LevelVramBudgetBytes = levelBudget,
            StripVramBudgetBytes = stripBudget,
            MinAdaptiveScale = minScale,
            MaxAtlasPageDim = maxPageDim,
        };
    }

    public static long GetLevelVramBudgetBytes() => Query().LevelVramBudgetBytes;
    public static long GetStripVramBudgetBytes() => Query().StripVramBudgetBytes;
    public static float GetMinAdaptiveScale() => Query().MinAdaptiveScale;
    public static int GetMaxAtlasPageDim() => Query().MaxAtlasPageDim;

    public static void LogSnapshot(in Snapshot s)
    {
        string vramInfo = s.DedicatedVramBytes > 0
            ? $"vram={s.DedicatedVramBytes / MB}MB" + (s.AvailVramBytes > 0 ? $" (free={s.AvailVramBytes / MB}MB)" : "")
            : $"effectiveVram={s.EffectiveVramBytes / MB}MB (ram={s.TotalRamBytes / MB}MB)";

        Console.WriteLine(
            $"[DesktopMemory] arch={(s.Is64Bit ? "64-bit" : "32-bit")}, src={s.Source}, {vramInfo} -> " +
            $"levelBudget={s.LevelVramBudgetBytes / MB}MB, stripBudget={s.StripVramBudgetBytes / MB}MB, maxPage={s.MaxAtlasPageDim}px");
    }
}
#endif
