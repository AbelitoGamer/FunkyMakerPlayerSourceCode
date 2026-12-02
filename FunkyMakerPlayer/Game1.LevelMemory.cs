using System;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Fork: "Level Memory" (Settings → HUD → Debug). Shows, under the FPS counter, what the level on
/// screen takes: its textures on the GPU (VRAM; shared RAM on phones), the level data kept in RAM
/// (sprite PNGs, .FML atlas pages, music file and decoded music) and the whole process' RAM.
/// </summary>
public partial class Game1
{
    public static bool ShowLevelMemory = false;

    private object? _memLevel;
    private int _memTexCount = -1;
    private long _memVram;
    private double _memNextRefresh;
    private string? _memText;

    /// <summary>The overlay line, refreshed twice a second (textures only when they change).</summary>
    private string? LevelMemoryText()
    {
        double totalSeconds = Environment.TickCount64 / 1000.0;
        if (!ShowLevelMemory || _level == null) return null;
        if (_memText != null && totalSeconds < _memNextRefresh && ReferenceEquals(_memLevel, _level)) return _memText;
        _memNextRefresh = totalSeconds + 0.5;

        if (!ReferenceEquals(_memLevel, _level) || _memTexCount != _levelTextures.Count)
        {
            _memLevel = _level;
            _memTexCount = _levelTextures.Count;
            _memVram = 0;
            foreach (var t in _levelTextures)
                if (t != null && !t.IsDisposed) _memVram += TextureBytes(t);
        }

        long ram = _musicPcm?.LongLength ?? 0;
        ram += _level.MusicData?.LongLength ?? 0;
        foreach (var img in _level.LooseImages.Values) ram += img.LongLength;
        foreach (var (_, (_, frames)) in _level.Sprites)
            foreach (var f in frames) ram += f?.LongLength ?? 0;
        var fml = _level.Fml;
        if (fml != null)
            for (int i = 0; i < fml.PageCount; i++) ram += fml.GetPageBytes(i)?.LongLength ?? 0;

        _memText = $"VRAM: {Mb(_memVram)} ({_memTexCount} tex)  RAM nivel: {Mb(ram)}  Proceso: {Mb(Environment.WorkingSet)}{(fml != null ? "  [.FML]" : "")}";
        return _memText;
    }

    private static string Mb(long bytes) => bytes >= 1024L * 1024 * 1024
        ? $"{bytes / (1024.0 * 1024 * 1024):0.00} GB"
        : $"{bytes / (1024.0 * 1024):0} MB";

    /// <summary>Bytes a texture takes on the GPU (mip levels included).</summary>
    private static long TextureBytes(Texture2D t)
    {
        double bpp = t.Format switch
        {
            SurfaceFormat.Alpha8 => 1,
            SurfaceFormat.Bgr565 or SurfaceFormat.Bgra5551 or SurfaceFormat.Bgra4444 => 2,
            SurfaceFormat.Dxt1 or SurfaceFormat.Dxt1a or SurfaceFormat.Dxt1SRgb or SurfaceFormat.RgbEtc1
                or SurfaceFormat.Rgb8Etc2 or SurfaceFormat.RgbPvrtc4Bpp or SurfaceFormat.RgbaPvrtc4Bpp => 0.5,
            SurfaceFormat.Dxt3 or SurfaceFormat.Dxt5 or SurfaceFormat.Rgba8Etc2 => 1,
            SurfaceFormat.HalfVector4 or SurfaceFormat.Rgba64 => 8,
            SurfaceFormat.Vector4 => 16,
            _ => 4,
        };
        double bytes = (double)t.Width * t.Height * bpp;
        if (t.LevelCount > 1) bytes *= 4.0 / 3.0;
        return (long)bytes;
    }
}
