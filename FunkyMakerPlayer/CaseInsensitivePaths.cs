using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FunkyMakerPlayer;

/// <summary>
/// Fork: file lookups that ignore letter case. Android's (and Linux's) file system is
/// case-sensitive, so mods copied from Windows ("Ready.PNG", "Splash.XML") weren't found by
/// exact names or "*.png" patterns there, while they worked on Windows.
/// </summary>
public static class CaseInsensitivePaths
{
    /// <summary>True when <paramref name="dir"/> has a file ending in <paramref name="extension"/> (".png"), any case.</summary>
    public static bool HasFileWithExtension(string dir, string extension)
    {
        try { return Directory.EnumerateFiles(dir).Any(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase)); }
        catch { return false; }
    }

    /// <summary><paramref name="dir"/>/<paramref name="fileName"/> matched in any case, or the exact path when not found.</summary>
    public static string Find(string dir, string fileName)
    {
        string exact = Path.Combine(dir, fileName);
        if (File.Exists(exact)) return exact;
        try
        {
            return Directory.EnumerateFiles(dir).FirstOrDefault(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase)) ?? exact;
        }
        catch { return exact; }
    }

    /// <summary>
    /// Walks <paramref name="segments"/> case-insensitively under <paramref name="baseDir"/> and returns
    /// the resolved existing file path, or <c>null</c> if any segment or the final file does not exist.
    /// </summary>
    public static string? ResolveFile(string baseDir, params string[] segments)
    {
        if (string.IsNullOrEmpty(baseDir) || segments == null || segments.Length == 0 || !Directory.Exists(baseDir))
            return null;

        string current = baseDir;
        for (int i = 0; i < segments.Length - 1; i++)
        {
            string seg = segments[i];
            string exactDir = Path.Combine(current, seg);
            if (Directory.Exists(exactDir))
            {
                current = exactDir;
                continue;
            }
            try
            {
                string? matched = Directory.EnumerateDirectories(current)
                    .FirstOrDefault(d => string.Equals(Path.GetFileName(d), seg, StringComparison.OrdinalIgnoreCase));
                if (matched == null) return null;
                current = matched;
            }
            catch { return null; }
        }

        string found = Find(current, segments[^1]);
        return File.Exists(found) ? found : null;
    }

    /// <summary>
    /// <paramref name="relativePath"/> ("shared/images/fmm.png") under <paramref name="baseDir"/>, every
    /// segment matched in any case; null when it doesn't exist.
    /// </summary>
    public static string? ResolveRelative(string baseDir, string relativePath) =>
        ResolveFile(baseDir, relativePath.Split('/', '\\').Where(s => s.Length > 0).ToArray());

    /// <summary>
    /// The file next to <paramref name="path"/> with the same name and <paramref name="extension"/> in any
    /// case ("NOTE.PNG" → "NOTE.xml" / "note.XML"), or null when there is none.
    /// </summary>
    public static string? Sibling(string? path, string extension)
    {
        if (string.IsNullOrEmpty(path)) return null;
        string? dir = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return null;
        string found = Find(dir, Path.GetFileNameWithoutExtension(path) + extension);
        return File.Exists(found) ? found : null;
    }

    /// <summary><paramref name="dir"/>/<paramref name="name"/> as a folder matched in any case, or the exact path when not found.</summary>
    public static string FindDir(string dir, string name)
    {
        string exact = Path.Combine(dir, name);
        if (Directory.Exists(exact)) return exact;
        try
        {
            return Directory.EnumerateDirectories(dir).FirstOrDefault(d => string.Equals(Path.GetFileName(d), name, StringComparison.OrdinalIgnoreCase)) ?? exact;
        }
        catch { return exact; }
    }

    /// <summary>
    /// Files of <paramref name="dir"/> ending in <paramref name="extension"/> (".png") in any case. Use it
    /// instead of <c>Directory.EnumerateFiles(dir, "*.png")</c>, whose pattern is case-sensitive on
    /// Android / Linux ("0.PNG" isn't listed there). Empty when the folder is missing.
    /// </summary>
    public static IEnumerable<string> FilesWithExtension(string dir, string extension, SearchOption option = SearchOption.TopDirectoryOnly)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(dir, "*", option)
                .Where(f => f.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>Files of <paramref name="dir"/> named <paramref name="fileName"/> in any case (recursive by default).</summary>
    public static IEnumerable<string> FilesNamed(string dir, string fileName, SearchOption option = SearchOption.AllDirectories)
    {
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        try
        {
            return Directory.EnumerateFiles(dir, "*", option)
                .Where(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        catch { return Array.Empty<string>(); }
    }
}
