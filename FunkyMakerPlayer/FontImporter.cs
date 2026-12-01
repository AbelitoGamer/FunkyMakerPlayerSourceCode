#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using Microsoft.Xna.Framework.Graphics;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace FunkyMakerPlayer;

/// <summary>
/// Imports custom TrueType / OpenType fonts (.ttf / .otf) from a single file,
/// archive (.zip / .rar), or folder directly into mods/fonts/.
/// </summary>
public static class FontImporter
{
    public readonly record struct ImportResult(bool Success, string? FontFilePath, string Message);

    private static readonly HashSet<string> FontExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ttf", ".otf"
    };

    public static ImportResult ImportFromFile(string? fontPath, GraphicsDevice gd, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(fontPath) || !File.Exists(fontPath))
            return new ImportResult(false, null, "Selected font file does not exist.");

        string ext = Path.GetExtension(fontPath).ToLowerInvariant();
        if (!FontExtensions.Contains(ext))
            return new ImportResult(false, null, "Only .ttf and .otf font files are supported.");

        try
        {
            // Validate by loading via FontRenderer
            _ = new FontRenderer(gd, fontPath);

            string fontsRoot = PlatformPaths.GetFontsPath();
            Directory.CreateDirectory(fontsRoot);

            string rawName = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileNameWithoutExtension(fontPath);

            string destFile = EnsureUniqueFontFileName(fontsRoot, rawName, ext);
            string destPath = Path.Combine(fontsRoot, destFile);
            File.Copy(fontPath, destPath, overwrite: true);

            Console.WriteLine($"[FontImporter] Installed '{destFile}'");
            return new ImportResult(true, destPath, $"Added font '{Path.GetFileNameWithoutExtension(destFile)}'!");
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Invalid or unreadable font: {ex.Message}");
        }
    }

    public static ImportResult ImportFromArchive(string archivePath, GraphicsDevice gd, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            return new ImportResult(false, null, "Archive file does not exist.");

        string staging = CreateTempDir("fmp_font_arc_");
        try
        {
            ExtractFontsSafe(archivePath, staging);
            string? picked = FindBestFontFile(staging);
            if (picked == null)
                return new ImportResult(false, null, "No .ttf or .otf font file found inside archive.");

            string? nameHint = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileNameWithoutExtension(picked);
            return ImportFromFile(picked, gd, nameHint);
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

        try
        {
            string? picked = FindBestFontFile(folderPath);
            if (picked == null)
                return new ImportResult(false, null, "No .ttf or .otf font file found in folder.");

            string? nameHint = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName.Trim()
                : Path.GetFileNameWithoutExtension(picked);
            return ImportFromFile(picked, gd, nameHint);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, $"Folder import failed: {ex.Message}");
        }
    }

    private static string? FindBestFontFile(string dir)
    {
        var files = new List<string>();
        CollectFontsRecursive(dir, files, depth: 0);
        if (files.Count == 0) return null;
        return files.FirstOrDefault(f => Path.GetFileNameWithoutExtension(f).Contains("regular", StringComparison.OrdinalIgnoreCase))
               ?? files[0];
    }

    private static void CollectFontsRecursive(string dir, List<string> acc, int depth)
    {
        if (depth > 4 || acc.Count >= 64 || !Directory.Exists(dir)) return;
        try
        {
            foreach (string f in Directory.GetFiles(dir))
            {
                if (FontExtensions.Contains(Path.GetExtension(f)))
                    acc.Add(f);
            }
            foreach (string sub in Directory.GetDirectories(dir))
            {
                if (string.Equals(Path.GetFileName(sub), "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
                CollectFontsRecursive(sub, acc, depth + 1);
            }
        }
        catch { }
    }

    private static string EnsureUniqueFontFileName(string fontsRoot, string preferredBase, string ext)
    {
        string clean = SanitizeFileBase(preferredBase);
        if (string.IsNullOrWhiteSpace(clean)) clean = "CustomFont";

        string defaultBase = Path.GetFileNameWithoutExtension(DefaultMods.FontFileName);
        if (clean.Equals(defaultBase, StringComparison.OrdinalIgnoreCase))
            clean += " Custom";

        string candidate = clean + ext;
        int n = 2;
        while (File.Exists(Path.Combine(fontsRoot, candidate)))
            candidate = $"{clean} ({n++}){ext}";

        return candidate;
    }

    private static string SanitizeFileBase(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        string stripped = raw.Trim();
        if (stripped.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) ||
            stripped.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
            stripped = Path.GetFileNameWithoutExtension(stripped);

        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(stripped.Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim('.', ' ');
        return cleaned.Length > 48 ? cleaned[..48].Trim() : cleaned;
    }

    private static void ExtractFontsSafe(string archivePath, string outDir)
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
                    if (!FontExtensions.Contains(Path.GetExtension(destPath))) continue;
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
            if (!FontExtensions.Contains(Path.GetExtension(destPath))) continue;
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
