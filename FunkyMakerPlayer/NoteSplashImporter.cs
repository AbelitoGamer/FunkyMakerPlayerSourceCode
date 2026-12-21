#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework.Graphics;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace FunkyMakerPlayer;

/// <summary>
/// Imports and creates custom NoteSplash styles (PNG + Sparrow XML + splash.json)
/// from explicit UI slots, archives (.zip / .rar), or folders into mods/notesplashes/.
/// </summary>
public static class NoteSplashImporter
{
    public readonly record struct ImportResult(bool Success, string? StyleName, string Message);

    public sealed class SplashOptions
    {
        public float Fps { get; set; } = 24f;
        public float Scale { get; set; } = 0.5f;
        public float Alpha { get; set; } = 1.0f;
        public bool Fade { get; set; } = false;
        public bool ColorizeByLane { get; set; } = true;
        public bool UseCustomColors { get; set; } = true;
        public int[][] Colors { get; set; } =
        {
            new[] { 0xC5, 0x76, 0xA8 },
            new[] { 0x4A, 0xEB, 0xEB },
            new[] { 0x55, 0xE8, 0x4F },
            new[] { 0xE4, 0x6E, 0x75 },
        };
        public int[] OffsetX { get; set; } = { 0, 0, 0, 0 };
        public int[] OffsetY { get; set; } = { 0, 0, 0, 0 };

        public static SplashOptions Default() => new();
    }

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".xml", ".json", ".txt"
    };

    public static ImportResult CreateFromSlots(
        string? styleName,
        string? pngPath,
        string? xmlPath,
        SplashOptions? opts,
        GraphicsDevice gd)
    {
        if (string.IsNullOrWhiteSpace(pngPath) || !File.Exists(pngPath) ||
            string.IsNullOrWhiteSpace(xmlPath) || !File.Exists(xmlPath))
            return new ImportResult(false, null, "Both PNG and XML files are required.");

        string staging = CreateTempDir("fmp_sp_slots_");
        try
        {
            string stem = SanitizeFolderName(Path.GetFileNameWithoutExtension(pngPath));
            if (string.IsNullOrWhiteSpace(stem)) stem = "noteSplashes";

            File.Copy(pngPath, Path.Combine(staging, stem + ".png"), overwrite: true);
            File.Copy(xmlPath, Path.Combine(staging, stem + ".xml"), overwrite: true);
            if (opts != null)
                WriteSplashJson(Path.Combine(staging, "splash.json"), opts);

            string preferred = !string.IsNullOrWhiteSpace(styleName)
                ? styleName.Trim()
                : (string.IsNullOrWhiteSpace(stem) ? "Custom Splash" : stem);

            return InstallPreparedDirectory(staging, gd, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Failed to create splash: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    public static ImportResult ImportFromArchive(string archivePath, GraphicsDevice gd, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new ImportResult(false, null, "Archive file does not exist.");

        string staging = CreateTempDir("fmp_sp_arc_");
        try
        {
            ExtractArchiveSafe(archivePath, staging);
            string preferred = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileNameWithoutExtension(archivePath);
            return InstallPreparedDirectory(staging, gd, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Archive import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    public static ImportResult ImportFromFolder(string folderPath, GraphicsDevice gd, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return new ImportResult(false, null, "Selected folder does not exist.");

        string staging = CreateTempDir("fmp_sp_dir_");
        try
        {
            CopyAllowedTree(folderPath, staging, depth: 0);
            string preferred = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return InstallPreparedDirectory(staging, gd, preferred);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Folder import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    private static ImportResult InstallPreparedDirectory(string stagingDir, GraphicsDevice gd, string preferredName)
    {
        string? sourceRoot = FindPngAndXmlDirectory(stagingDir, depth: 0);
        if (sourceRoot == null)
            return new ImportResult(false, null, "No matching PNG + XML notesplash files found.");

        var testStyle = NoteSplashStyle.LoadFromFolder(sourceRoot, gd);
        if (testStyle == null || !testStyle.HasTextures)
            return new ImportResult(false, null, "Could not find valid splash frames in PNG + XML.");

        string splashesRoot = PlatformPaths.GetNoteSplashesPath();
        Directory.CreateDirectory(splashesRoot);
        string destName = EnsureUniqueSplashName(splashesRoot, preferredName);
        string destDir = Path.Combine(splashesRoot, destName);

        CopyAllowedTree(sourceRoot, destDir, depth: 0);
        Console.WriteLine($"[NoteSplashImporter] Installed '{destName}'");
        return new ImportResult(true, destName, $"Added splash '{destName}'!");
    }

    private static string? FindPngAndXmlDirectory(string dir, int depth)
    {
        if (!Directory.Exists(dir) || depth > 5) return null;
        if (NoteSplashStyle.HasVSliceSplash(dir))
            return dir;
        if (CaseInsensitivePaths.FilesWithExtension(dir, ".png").Any(p => CaseInsensitivePaths.Sibling(p, ".xml") != null))
            return dir;

        foreach (string sub in new[] { "noteSplashes", "images/noteSplashes", "images", "shared/images/noteSplashes", "shared/images" })
        {
            string cur = dir;
            foreach (string part in sub.Split('/'))
                cur = CaseInsensitivePaths.FindDir(cur, part);
            if (Directory.Exists(cur) &&
                CaseInsensitivePaths.FilesWithExtension(cur, ".png").Any(p => CaseInsensitivePaths.Sibling(p, ".xml") != null))
                return cur;
        }

        foreach (string sub in Directory.GetDirectories(dir))
        {
            if (string.Equals(Path.GetFileName(sub), "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
            string? found = FindPngAndXmlDirectory(sub, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    public static void WriteSplashJson(string path, SplashOptions opts)
    {
        var obj = new JsonObject
        {
            ["fps"] = MathF.Round(Math.Clamp(opts.Fps, 1f, 120f), 1),
            ["scale"] = MathF.Round(Math.Clamp(opts.Scale, 0.10f, 3.0f), 2),
            ["alpha"] = MathF.Round(Math.Clamp(opts.Alpha, 0f, 1f), 2),
            ["fade"] = opts.Fade,
            ["colorizeByLane"] = opts.ColorizeByLane,
        };

        if (opts.UseCustomColors)
        {
            var cols = new JsonArray();
            for (int i = 0; i < 4; i++)
            {
                int[] rgb = i < opts.Colors.Length ? opts.Colors[i] : new[] { 255, 255, 255 };
                int r = Math.Clamp(rgb[0], 0, 255);
                int g = Math.Clamp(rgb[1], 0, 255);
                int b = Math.Clamp(rgb[2], 0, 255);
                cols.Add($"#{r:X2}{g:X2}{b:X2}");
            }
            obj["colors"] = cols;
        }

        var ox = new JsonArray();
        var oy = new JsonArray();
        for (int i = 0; i < 4; i++)
        {
            ox.Add(i < opts.OffsetX.Length ? opts.OffsetX[i] : 0);
            oy.Add(i < opts.OffsetY.Length ? opts.OffsetY[i] : 0);
        }
        obj["offsetX"] = ox;
        obj["offsetY"] = oy;

        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(path, obj.ToJsonString(jsonOpts));
    }

    private static string EnsureUniqueSplashName(string root, string preferred)
    {
        string clean = SanitizeFolderName(preferred);
        if (string.IsNullOrWhiteSpace(clean)) clean = "Custom Splash";
        string candidate = clean;
        int n = 2;
        while (DefaultMods.IsDefaultSplash(candidate) ||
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
            catch { /* fall through to SharpCompress */ }
        }

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key)) continue;
            string rel = entry.Key.Replace('\\', '/').TrimStart('/');
            string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
            if (!AllowedExtensions.Contains(Path.GetExtension(destPath))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.WriteToFile(destPath, new ExtractionOptions { Overwrite = true });
        }
    }

    private static void CopyAllowedTree(string srcDir, string dstDir, int depth)
    {
        if (depth > 6) return;
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.GetFiles(srcDir))
        {
            if (!AllowedExtensions.Contains(Path.GetExtension(file))) continue;
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(srcDir))
        {
            string name = Path.GetFileName(sub);
            if (string.Equals(name, "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
            CopyAllowedTree(sub, Path.Combine(dstDir, name), depth + 1);
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
