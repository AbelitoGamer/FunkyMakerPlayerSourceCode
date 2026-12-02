using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace FunkyMakerPlayer;

/// <summary>
/// Fork: on-disk cache of the song icons shown by Freeplay, the details panel and the online waiting
/// room, so a level isn't opened again just for its icon (an .FML level has to decode a whole atlas page
/// for it). One file per level in <see cref="Folder"/> holding the level's path, a stamp of the level
/// (file: write time + size; folder: newest write time of scene.json and sprites/) and up to three
/// already cut and shrunk PNGs (opponent, player, osu! banner). An entry whose stamp no longer matches is
/// rebuilt; <see cref="PruneAsync"/> deletes the entries of levels that are gone or changed.
/// </summary>
public static class LevelIconCache
{
    private const uint Magic = 0x31434946; // "FIC1"
    /// <summary>Bump when the icon images change (size, cropping) so old entries are rebuilt.</summary>
    private const int FormatVersion = 1;
    private const string Extension = ".icon";
    public const int Slots = 3;

    private static string? _folder;
    private static int _pruning;
    private static long _lastPruneTicks;

    public static string Folder => _folder ??= ResolveFolder();

    private static string ResolveFolder()
    {
#if ANDROID
        string root = Environment.GetFolderPath(Environment.SpecialFolder.Personal);
#else
        string root = ModsStorage.AppDataRoot;
#endif
        return Path.Combine(root, "cache", "icons");
    }

    /// <summary>What a level looked like on disk; a different value means its icons must be rebuilt.</summary>
    public static string Stamp(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var fi = new FileInfo(path);
                return $"f:{fi.LastWriteTimeUtc.Ticks}:{fi.Length}";
            }
            if (Directory.Exists(path))
            {
                // A folder's own time doesn't change when a file inside is edited: look at what icons use.
                long newest = Directory.GetLastWriteTimeUtc(path).Ticks;
                int count = 0;
                string scene = CaseInsensitivePaths.Find(path, "scene.json");
                if (File.Exists(scene)) newest = Math.Max(newest, File.GetLastWriteTimeUtc(scene).Ticks);
                string sprites = CaseInsensitivePaths.FindDir(path, "sprites");
                if (Directory.Exists(sprites))
                {
                    foreach (var e in new DirectoryInfo(sprites).EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
                    {
                        newest = Math.Max(newest, e.LastWriteTimeUtc.Ticks);
                        count++;
                    }
                }
                return $"d:{newest}:{count}";
            }
        }
        catch { }
        return "missing";
    }

    /// <summary>The cached PNGs (<see cref="Slots"/> entries, null = no image) when the entry matches <paramref name="stamp"/>.</summary>
    public static byte[]?[]? TryLoad(string path, string stamp)
    {
        string file = FileFor(path);
        try
        {
            if (!File.Exists(file)) return null;
            using var br = new BinaryReader(File.OpenRead(file), Encoding.UTF8);
            if (!ReadHeader(br, out string p, out string s) || s != stamp ||
                !string.Equals(p, path, StringComparison.OrdinalIgnoreCase)) return null;
            int n = br.ReadInt32();
            if (n != Slots) return null;
            var pngs = new byte[]?[Slots];
            for (int i = 0; i < Slots; i++)
            {
                int len = br.ReadInt32();
                if (len < 0) continue;
                if (len > 16 * 1024 * 1024) return null;
                pngs[i] = br.ReadBytes(len);
                if (pngs[i]!.Length != len) return null;
            }
            return pngs;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[IconCache] Unreadable entry for {Path.GetFileName(path)}: {ex.Message}");
            TryDelete(file);
            return null;
        }
    }

    /// <summary>Stores a level's icons (also "no icons", so such levels aren't opened again either).</summary>
    public static void Save(string path, string stamp, byte[]?[] pngs)
    {
        if (stamp == "missing") return;
        string file = FileFor(path);
        string tmp = file + "." + Environment.CurrentManagedThreadId + ".tmp";
        try
        {
            Directory.CreateDirectory(Folder);
            using (var bw = new BinaryWriter(File.Create(tmp), Encoding.UTF8))
            {
                bw.Write(Magic);
                bw.Write(FormatVersion);
                bw.Write(path);
                bw.Write(stamp);
                bw.Write(Slots);
                for (int i = 0; i < Slots; i++)
                {
                    byte[]? png = i < pngs.Length ? pngs[i] : null;
                    bw.Write(png?.Length ?? -1);
                    if (png != null) bw.Write(png);
                }
            }
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[IconCache] Couldn't save icons of {Path.GetFileName(path)}: {ex.Message}");
            TryDelete(tmp);
        }
    }

    /// <summary>
    /// In the background, deletes the entries of levels that no longer exist (deleted, renamed, moved
    /// with the mods folder) or changed since, and unreadable or outdated files. At most every 30 s.
    /// </summary>
    public static void PruneAsync()
    {
        long now = DateTime.UtcNow.Ticks;
        if (now - Interlocked.Read(ref _lastPruneTicks) < TimeSpan.FromSeconds(30).Ticks) return;
        if (Interlocked.Exchange(ref _pruning, 1) == 1) return;
        Interlocked.Exchange(ref _lastPruneTicks, now);
        Task.Run(() =>
        {
            int kept = 0, removed = 0;
            try
            {
                if (!Directory.Exists(Folder)) return;
                foreach (var file in Directory.EnumerateFiles(Folder))
                {
                    if (file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                    {
                        if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(5)) { TryDelete(file); removed++; }
                        continue;
                    }
                    bool keep = false;
                    try
                    {
                        using var br = new BinaryReader(File.OpenRead(file), Encoding.UTF8);
                        keep = file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase) &&
                               ReadHeader(br, out string p, out string s) &&
                               string.Equals(Path.GetFileName(file), FileName(p), StringComparison.OrdinalIgnoreCase) &&
                               (File.Exists(p) || Directory.Exists(p)) && Stamp(p) == s;
                    }
                    catch { keep = false; }
                    if (keep) kept++;
                    else { TryDelete(file); removed++; }
                }
            }
            catch (Exception ex) { Console.WriteLine($"[IconCache] Prune failed: {ex.Message}"); }
            finally
            {
                if (removed > 0) Console.WriteLine($"[IconCache] Pruned {removed} entr{(removed == 1 ? "y" : "ies")}, {kept} kept");
                Interlocked.Exchange(ref _pruning, 0);
            }
        });
    }

    private static bool ReadHeader(BinaryReader br, out string path, out string stamp)
    {
        path = stamp = "";
        if (br.ReadUInt32() != Magic || br.ReadInt32() != FormatVersion) return false;
        path = br.ReadString();
        stamp = br.ReadString();
        return true;
    }

    private static string FileFor(string path) => Path.Combine(Folder, FileName(path));

    private static string FileName(string path)
    {
        string key = Path.GetFullPath(path).TrimEnd('/', '\\');
        if (OperatingSystem.IsWindows()) key = key.ToLowerInvariant();
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(key))).ToLowerInvariant() + Extension;
    }

    private static void TryDelete(string file)
    {
        try { File.Delete(file); } catch { }
    }
}
