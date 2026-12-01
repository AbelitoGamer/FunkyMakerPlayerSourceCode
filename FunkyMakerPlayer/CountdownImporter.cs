#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using SharpCompress.Archives;
using SharpCompress.Common;
using SixLabors.ImageSharp;

namespace FunkyMakerPlayer;

/// <summary>
/// Imports and creates custom Countdown packs (ready.png, set.png, go.png + optional
/// three/two/one/go .ogg/.wav/.mp3 sounds) from explicit UI slots, archives (.zip / .rar),
/// or folders into mods/countdowns/.
/// </summary>
public static class CountdownImporter
{
    public readonly record struct ImportResult(bool Success, string? PackName, string Message);

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".ogg", ".wav", ".mp3"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ogg", ".wav", ".mp3"
    };

    private static readonly (string DestStem, string[] Aliases)[] SoundSlots =
    {
        ("three", new[] { "three", "intro3" }),
        ("two",   new[] { "two",   "intro2" }),
        ("one",   new[] { "one",   "intro1" }),
        ("go",    new[] { "go",    "introgo" }),
    };

    public static ImportResult CreateFromSlots(
        string? packName,
        string? readyPng,
        string? setPng,
        string? goPng,
        string? threeAudio,
        string? twoAudio,
        string? oneAudio,
        string? goAudio)
    {
        if (string.IsNullOrWhiteSpace(readyPng) || !File.Exists(readyPng) ||
            string.IsNullOrWhiteSpace(setPng)   || !File.Exists(setPng) ||
            string.IsNullOrWhiteSpace(goPng)    || !File.Exists(goPng))
            return new ImportResult(false, null, "READY, SET, and GO images are all required.");

        string staging = CreateTempDir("fmp_cd_slots_");
        try
        {
            ValidateImageFile(readyPng, "READY");
            ValidateImageFile(setPng, "SET");
            ValidateImageFile(goPng, "GO");

            File.Copy(readyPng, Path.Combine(staging, "ready.png"), overwrite: true);
            File.Copy(setPng,   Path.Combine(staging, "set.png"),   overwrite: true);
            File.Copy(goPng,    Path.Combine(staging, "go.png"),    overwrite: true);

            CopyOptionalAudio(threeAudio, staging, "three");
            CopyOptionalAudio(twoAudio,   staging, "two");
            CopyOptionalAudio(oneAudio,   staging, "one");
            CopyOptionalAudio(goAudio,    staging, "go");

            string preferred = !string.IsNullOrWhiteSpace(packName)
                ? packName.Trim()
                : "Custom Countdown";

            return InstallFlatStagingDirectory(staging, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Failed to create countdown: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    public static ImportResult ImportFromArchive(string archivePath, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new ImportResult(false, null, "Archive file does not exist.");

        string extracted = CreateTempDir("fmp_cd_arc_");
        string flat = CreateTempDir("fmp_cd_flat_");
        try
        {
            ExtractArchiveSafe(archivePath, extracted);
            if (!TryCollectCountdownFiles(extracted, flat, out string err))
                return new ImportResult(false, null, err);

            string preferred = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileNameWithoutExtension(archivePath);
            return InstallFlatStagingDirectory(flat, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Archive import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(extracted);
            TryDeleteDir(flat);
        }
    }

    public static ImportResult ImportFromFolder(string folderPath, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return new ImportResult(false, null, "Selected folder does not exist.");

        string flat = CreateTempDir("fmp_cd_dir_");
        try
        {
            if (!TryCollectCountdownFiles(folderPath, flat, out string err))
                return new ImportResult(false, null, err);

            string preferred = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return InstallFlatStagingDirectory(flat, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Folder import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(flat);
        }
    }

    private static bool TryCollectCountdownFiles(string rootDir, string flatOutDir, out string error)
    {
        error = "";
        var allFiles = new List<string>();
        CollectFilesRecursive(rootDir, allFiles, depth: 0);

        string? ready = FindFirstByFileName(allFiles, "ready.png");
        string? set   = FindFirstByFileName(allFiles, "set.png");
        string? go    = FindFirstByFileName(allFiles, "go.png");

        if (ready == null || set == null || go == null)
        {
            var missing = new List<string>();
            if (ready == null) missing.Add("ready.png");
            if (set == null)   missing.Add("set.png");
            if (go == null)    missing.Add("go.png");
            error = $"Missing required image(s): {string.Join(", ", missing)}.";
            return false;
        }

        ValidateImageFile(ready, "READY");
        ValidateImageFile(set, "SET");
        ValidateImageFile(go, "GO");

        File.Copy(ready, Path.Combine(flatOutDir, "ready.png"), overwrite: true);
        File.Copy(set,   Path.Combine(flatOutDir, "set.png"),   overwrite: true);
        File.Copy(go,    Path.Combine(flatOutDir, "go.png"),    overwrite: true);

        foreach (var (destStem, aliases) in SoundSlots)
        {
            string? audio = FindFirstAudio(allFiles, aliases);
            if (audio != null)
            {
                string ext = Path.GetExtension(audio).ToLowerInvariant();
                File.Copy(audio, Path.Combine(flatOutDir, destStem + ext), overwrite: true);
            }
        }

        return true;
    }

    private static ImportResult InstallFlatStagingDirectory(string flatStagingDir, string preferredName)
    {
        string countdownsRoot = PlatformPaths.GetCountdownsPath();
        Directory.CreateDirectory(countdownsRoot);
        string destName = EnsureUniqueCountdownName(countdownsRoot, preferredName);
        string destDir = Path.Combine(countdownsRoot, destName);
        Directory.CreateDirectory(destDir);

        foreach (string file in Directory.GetFiles(flatStagingDir))
        {
            string ext = Path.GetExtension(file);
            if (!AllowedExtensions.Contains(ext)) continue;
            File.Copy(file, Path.Combine(destDir, Path.GetFileName(file)), overwrite: true);
        }

        Console.WriteLine($"[CountdownImporter] Installed '{destName}'");
        return new ImportResult(true, destName, $"Added countdown '{destName}'!");
    }

    private static void ValidateImageFile(string path, string slotLabel)
    {
        var info = Image.Identify(path);
        if (info == null || info.Width <= 0 || info.Height <= 0)
            throw new InvalidDataException($"{slotLabel} image is not a valid PNG.");
    }

    private static void CopyOptionalAudio(string? srcPath, string destDir, string destStem)
    {
        if (string.IsNullOrWhiteSpace(srcPath) || !File.Exists(srcPath)) return;
        string ext = Path.GetExtension(srcPath).ToLowerInvariant();
        if (!AudioExtensions.Contains(ext)) return;
        File.Copy(srcPath, Path.Combine(destDir, destStem + ext), overwrite: true);
    }

    private static void CollectFilesRecursive(string dir, List<string> acc, int depth)
    {
        if (depth > 4 || acc.Count >= 256 || !Directory.Exists(dir)) return;
        try
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                if (AllowedExtensions.Contains(Path.GetExtension(f)))
                    acc.Add(f);
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                if (string.Equals(Path.GetFileName(sub), "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
                CollectFilesRecursive(sub, acc, depth + 1);
            }
        }
        catch { }
    }

    private static string? FindFirstByFileName(List<string> files, string targetName)
        => files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), targetName, StringComparison.OrdinalIgnoreCase));

    private static string? FindFirstAudio(List<string> files, string[] stems)
    {
        foreach (string stem in stems)
        {
            foreach (string ext in SoundFiles.Extensions)
            {
                string want = stem + ext;
                string? hit = files.FirstOrDefault(f => string.Equals(Path.GetFileName(f), want, StringComparison.OrdinalIgnoreCase));
                if (hit != null) return hit;
            }
        }
        return null;
    }

    private static string EnsureUniqueCountdownName(string root, string preferred)
    {
        string clean = SanitizeFolderName(preferred);
        if (string.IsNullOrWhiteSpace(clean)) clean = "Custom Countdown";
        string candidate = clean;
        int n = 2;
        while (DefaultMods.IsDefaultCountdown(candidate) ||
               Directory.EnumerateDirectories(root)
                   .Any(d => string.Equals(Path.GetFileName(d), candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{clean} ({n++})";
        }
        return candidate;
    }

    private static string SanitizeFolderName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(raw.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim('.', ' ');
        return cleaned.Length > 48 ? cleaned[..48].Trim() : cleaned;
    }

    private static void ExtractArchiveSafe(string archivePath, string outDir)
    {
        string rootFull = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
        if (string.Equals(Path.GetExtension(archivePath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var zip = ZipFile.OpenRead(archivePath);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/')) continue;
                    string rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                    string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!AllowedExtensions.Contains(Path.GetExtension(destPath))) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    entry.ExtractToFile(destPath, overwrite: true);
                }
                return;
            }
            catch { }
        }

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrEmpty(entry.Key)) continue;
            string rel = entry.Key.Replace('\\', '/').TrimStart('/');
            string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
            if (!AllowedExtensions.Contains(Path.GetExtension(destPath))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.WriteToFile(destPath, new ExtractionOptions { ExtractFullPath = false, Overwrite = true });
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string dir = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { }
    }
}
