using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FunkyMakerPlayer;

/// <summary>
/// Android "FOLDER ACCESS" import: copies a folder the player picked (Storage Access Framework) into
/// the game's own mods folder. Rewritten 2026-11-28 (fork).
///
/// What was wrong before: since 2026-11-27 the import ran in the background with nothing on screen
/// until it ended (it used to freeze the game until done). It copied levels first (the biggest part),
/// and Freeplay rescans when opened, so players saw their FNF songs, thought it was done and left;
/// Android then freezes the app and note styles, splashes, countdowns, characters and osu! songs /
/// skins never arrived. It was also slow (3-4 SAF queries per file), one file that failed skipped the
/// rest of its folder, editor backups (levels/Backups) were flattened into levels/, and unpacked
/// level folders were dropped (only .fnmm/.zip/.rar files were copied).
///
/// Now: one query per folder, a scan first (totals for a real progress bar), small categories
/// first, every file on its own (an error is counted and the rest goes on), written as .part and
/// renamed when complete, and <see cref="ModsHelpScreen"/> shows the progress and a per-category
/// summary at the end. The status part is platform-neutral so the screen also builds (and can be
/// previewed with FMP_OPEN=importing / imported) on desktop.
/// </summary>
public static class ModsImport
{
    public sealed class Category
    {
        public string Label = "";
        public bool Found;
        public int Files;
        public long Bytes;
        public int Copied;
        public int Skipped;
        public int Failed;
    }

    public sealed record Snapshot(bool Running, bool Finished, string Phase, string Current,
        int TotalFiles, int DoneFiles, long TotalBytes, long DoneBytes,
        IReadOnlyList<Category> Categories, IReadOnlyList<string> Errors, string? Fatal);

    private static readonly object _lock = new();
    private static bool _running, _finished;
    private static string _phase = "", _current = "";
    private static int _totalFiles, _doneFiles;
    private static long _totalBytes, _doneBytes;
    private static List<Category> _categories = new();
    private static readonly List<string> _errors = new();
    private static string? _fatal;
    private const int MaxErrors = 4;

    /// <summary>The import screen must stay up: copying, or the summary hasn't been closed yet.</summary>
    public static bool NeedsScreen { get { lock (_lock) return _running || _finished; } }
    public static bool Running { get { lock (_lock) return _running; } }

    /// <summary>Starts a new import; false when one is already running.</summary>
    public static bool TryBegin()
    {
        lock (_lock)
        {
            if (_running) return false;
            _running = true;
            _finished = false;
            _phase = "Looking for your mods...";
            _current = "";
            _totalFiles = _doneFiles = 0;
            _totalBytes = _doneBytes = 0;
            _categories = new List<Category>();
            _errors.Clear();
            _fatal = null;
            return true;
        }
    }

    public static void End(string? fatal = null)
    {
        lock (_lock)
        {
            _running = false;
            _finished = true;
            _current = "";
            if (fatal != null) _fatal = fatal;
        }
    }

    /// <summary>Closes the summary (DONE).</summary>
    public static void Dismiss() { lock (_lock) _finished = false; }

    public static Snapshot Get()
    {
        lock (_lock)
        {
            var cats = _categories.Select(c => new Category
            {
                Label = c.Label, Found = c.Found, Files = c.Files, Bytes = c.Bytes,
                Copied = c.Copied, Skipped = c.Skipped, Failed = c.Failed,
            }).ToList();
            return new Snapshot(_running, _finished, _phase, _current, _totalFiles, _doneFiles,
                _totalBytes, _doneBytes, cats, _errors.ToList(), _fatal);
        }
    }

    private static void SetPhase(string phase) { lock (_lock) _phase = phase; }

    private static void AddError(string message)
    {
        Console.WriteLine($"[ModsImport] {message}");
        lock (_lock) if (_errors.Count < MaxErrors) _errors.Add(message);
    }

    /// <summary>Preview data for the dev harness (FMP_OPEN=importing / imported).</summary>
    public static void DevFake(bool finished)
    {
        TryBegin();
        lock (_lock)
        {
            _categories = new List<Category>
            {
                new() { Label = "Note styles", Found = true, Files = 120, Bytes = 9_000_000, Copied = 118, Failed = finished ? 2 : 0 },
                new() { Label = "Note splashes", Found = true, Files = 6, Bytes = 800_000, Copied = 6 },
                new() { Label = "Countdowns", Found = true, Files = 12, Bytes = 400_000, Copied = 3, Skipped = 9 },
                new() { Label = "Fonts", Found = false },
                new() { Label = "Characters", Found = true, Files = 40, Bytes = 6_000_000, Copied = finished ? 40 : 12 },
                new() { Label = "Levels", Found = true, Files = 35, Bytes = 900_000_000, Copied = finished ? 20 : 0, Skipped = finished ? 15 : 0 },
                new() { Label = "osu! songs & skins", Found = true, Files = 800, Bytes = 2_100_000_000, Copied = finished ? 800 : 0 },
            };
            _totalFiles = _categories.Sum(c => c.Files);
            _totalBytes = _categories.Sum(c => c.Bytes);
            _doneFiles = finished ? _totalFiles : 190;
            _doneBytes = finished ? _totalBytes : 640_000_000;
            _phase = "Copying Levels";
            _current = "Bopeebo (Erect).fnmm";
            if (finished)
            {
                _errors.Add("notestyles/Broken/arrows.png: Permission denied");
                _errors.Add("notestyles/Broken/arrows.xml: Permission denied");
            }
        }
        if (finished) End();
    }

#if ANDROID
    private const string MimeDir = "vnd.android.document/directory";

    private sealed record Entry(string Id, string Name, bool IsDir, long Size);
    private sealed record Job(Category Cat, string DocId, string Dest, long Size, string Shown);

    private sealed record Target(string Folder, string Label, Func<string> Dest, bool Levels = false);

    /// <summary>Small things first, so a cut import (app closed) still brings the most items.</summary>
    private static readonly Target[] Targets =
    {
        new("notestyles", "Note styles", PlatformPaths.GetNoteStylesPath),
        new("notesplashes", "Note splashes", PlatformPaths.GetNoteSplashesPath),
        new("countdowns", "Countdowns", PlatformPaths.GetCountdownsPath),
        new("fonts", "Fonts", PlatformPaths.GetFontsPath),
        new("characters", "Characters", PlatformPaths.GetCharactersPath),
        new("levels", "Levels", PlatformPaths.GetLevelsPath, Levels: true),
        new("osu", "osu! songs & skins", () => Osu.OsuLibrary.RootFolder),
    };

    /// <summary>Runs the whole import (call it off the UI thread, after <see cref="TryBegin"/>).</summary>
    public static void Run(Android.Net.Uri treeUri)
    {
        try
        {
            var resolver = Android.App.Application.Context.ContentResolver
                           ?? throw new InvalidOperationException("No ContentResolver");
            string rootId = Android.Provider.DocumentsContract.GetTreeDocumentId(treeUri)
                            ?? throw new InvalidOperationException("Not a folder");
            Console.WriteLine($"[ModsImport] Import from {treeUri}");

            string? modsId = FindModsFolder(resolver, treeUri, rootId);
            if (modsId == null)
            {
                End("No \"mods\" folder found there. Pick the folder that HAS a \"mods\" folder inside (or the mods folder itself).");
                return;
            }

            // 1. Scan: every file to copy, with its size (one query per folder).
            var children = List(resolver, treeUri, modsId);
            var jobs = new List<Job>();
            var cats = new List<Category>();
            foreach (var t in Targets)
            {
                var cat = new Category { Label = t.Label };
                cats.Add(cat);
                lock (_lock) _categories = cats.ToList();
                SetPhase($"Looking for {t.Label.ToLowerInvariant()}...");
                // "Levels" and "levels" side by side (copied from Windows): both are read.
                foreach (var dir in children.Where(c => c.IsDir && c.Name.Equals(t.Folder, StringComparison.OrdinalIgnoreCase)))
                {
                    cat.Found = true;
                    string dest = t.Dest();
                    if (t.Levels) ScanLevels(resolver, treeUri, dir.Id, dest, cat, jobs, "levels");
                    else ScanTree(resolver, treeUri, dir.Id, dest, cat, jobs, t.Folder);
                }
                lock (_lock)
                {
                    _totalFiles += cat.Files;
                    _totalBytes += Math.Max(0, cat.Bytes);
                }
            }

            if (!cats.Any(c => c.Found))
            {
                End("That \"mods\" folder has none of: levels, notestyles, notesplashes, countdowns, fonts, characters, osu.");
                return;
            }

            // 2. Copy.
            var buffer = new byte[256 * 1024];
            foreach (var job in jobs)
            {
                long bytesBefore;
                lock (_lock)
                {
                    _phase = $"Copying {job.Cat.Label}";
                    _current = job.Shown;
                    bytesBefore = _doneBytes;
                }
                try
                {
                    if (File.Exists(job.Dest) && job.Size >= 0 && new FileInfo(job.Dest).Length == job.Size)
                    {
                        lock (_lock) job.Cat.Skipped++;
                    }
                    else
                    {
                        CopyOne(resolver, treeUri, job, buffer);
                        lock (_lock) job.Cat.Copied++;
                    }
                }
                catch (Exception ex)
                {
                    lock (_lock) job.Cat.Failed++;
                    AddError($"{job.Shown}: {ex.Message}");
                }
                lock (_lock)
                {
                    // CopyOne counts bytes as it goes; skipped / failed files count as done too.
                    _doneFiles++;
                    _doneBytes = bytesBefore + Math.Max(0, job.Size);
                }
            }

            foreach (var c in cats)
                Console.WriteLine($"[ModsImport] {c.Label}: found={c.Found} files={c.Files} copied={c.Copied} already={c.Skipped} failed={c.Failed}");
            End();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ModsImport] Import failed: {ex}");
            End($"The import stopped: {ex.Message}");
        }
    }

    /// <summary>The picked folder itself when it is "mods" or holds mod folders, else its "mods" child.</summary>
    private static string? FindModsFolder(Android.Content.ContentResolver resolver, Android.Net.Uri tree, string rootId)
    {
        string rootName = "";
        try
        {
            var uri = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(tree, rootId)!;
            using var c = resolver.Query(uri, new[] { Android.Provider.DocumentsContract.Document.ColumnDisplayName }, null, null, null);
            if (c != null && c.MoveToFirst()) rootName = c.GetString(0) ?? "";
        }
        catch (Exception ex) { Console.WriteLine($"[ModsImport] Root name: {ex.Message}"); }

        if (rootName.Equals("mods", StringComparison.OrdinalIgnoreCase)) return rootId;
        var children = List(resolver, tree, rootId);
        var mods = children.FirstOrDefault(c => c.IsDir && c.Name.Equals("mods", StringComparison.OrdinalIgnoreCase));
        if (mods != null) return mods.Id;
        // A mods folder with another name (e.g. "FunkyMods"): it holds levels/, notestyles/...
        bool looksLikeMods = children.Any(c => c.IsDir && Targets.Any(t => t.Folder.Equals(c.Name, StringComparison.OrdinalIgnoreCase)));
        return looksLikeMods ? rootId : null;
    }

    private static List<Entry> List(Android.Content.ContentResolver resolver, Android.Net.Uri tree, string parentId)
    {
        var result = new List<Entry>();
        var uri = Android.Provider.DocumentsContract.BuildChildDocumentsUriUsingTree(tree, parentId)!;
        string[] projection =
        {
            Android.Provider.DocumentsContract.Document.ColumnDocumentId,
            Android.Provider.DocumentsContract.Document.ColumnDisplayName,
            Android.Provider.DocumentsContract.Document.ColumnMimeType,
            Android.Provider.DocumentsContract.Document.ColumnSize,
        };
        using var c = resolver.Query(uri, projection, null, null, null);
        if (c == null) return result;
        while (c.MoveToNext())
        {
            string? id = c.GetString(0);
            string name = c.GetString(1) ?? "";
            if (string.IsNullOrEmpty(id) || name.Length == 0) continue;
            bool isDir = c.GetString(2) == MimeDir;
            long size = c.IsNull(3) ? -1 : c.GetLong(3);
            result.Add(new Entry(id, name, isDir, size));
        }
        return result;
    }

    /// <summary>Everything under a category folder, keeping the folder layout.</summary>
    private static void ScanTree(Android.Content.ContentResolver resolver, Android.Net.Uri tree, string dirId,
        string dest, Category cat, List<Job> jobs, string shown)
    {
        List<Entry> entries;
        try { entries = List(resolver, tree, dirId); }
        catch (Exception ex)
        {
            lock (_lock) cat.Failed++;
            AddError($"{shown}/: {ex.Message}");
            return;
        }
        foreach (var e in entries)
        {
            string safe = SafeName(e.Name);
            if (e.IsDir) ScanTree(resolver, tree, e.Id, Path.Combine(dest, safe), cat, jobs, $"{shown}/{e.Name}");
            else AddJob(cat, jobs, e, Path.Combine(dest, safe), $"{shown}/{e.Name}");
        }
    }

    /// <summary>
    /// levels/: .fnmm / .zip / .rar files anywhere go straight into levels/ (as before, so a re-import
    /// finds the files an older import copied); an unpacked level folder (data.json / meta.json)
    /// is copied whole; editor backups (Backups/) are skipped.
    /// </summary>
    private static void ScanLevels(Android.Content.ContentResolver resolver, Android.Net.Uri tree, string dirId,
        string levelsDest, Category cat, List<Job> jobs, string shown)
    {
        List<Entry> entries;
        try { entries = List(resolver, tree, dirId); }
        catch (Exception ex)
        {
            lock (_lock) cat.Failed++;
            AddError($"{shown}/: {ex.Message}");
            return;
        }
        foreach (var e in entries)
        {
            if (e.IsDir)
            {
                if (e.Name.Equals("Backups", StringComparison.OrdinalIgnoreCase)) continue;
                List<Entry> inner;
                try { inner = List(resolver, tree, e.Id); }
                catch (Exception ex) { AddError($"{shown}/{e.Name}/: {ex.Message}"); continue; }
                bool isLevel = inner.Any(i => !i.IsDir &&
                    (i.Name.Equals("data.json", StringComparison.OrdinalIgnoreCase) || i.Name.Equals("meta.json", StringComparison.OrdinalIgnoreCase)));
                if (isLevel) ScanTree(resolver, tree, e.Id, Path.Combine(levelsDest, SafeName(e.Name)), cat, jobs, $"{shown}/{e.Name}");
                else ScanLevels(resolver, tree, e.Id, levelsDest, cat, jobs, $"{shown}/{e.Name}");
            }
            else if (IsLevelArchive(e.Name))
            {
                AddJob(cat, jobs, e, Path.Combine(levelsDest, SafeName(e.Name)), $"{shown}/{e.Name}");
            }
        }
    }

    private static void AddJob(Category cat, List<Job> jobs, Entry e, string dest, string shown)
    {
        jobs.Add(new Job(cat, e.Id, dest, e.Size, shown));
        lock (_lock)
        {
            cat.Files++;
            if (e.Size > 0) cat.Bytes += e.Size;
        }
    }

    /// <summary>Copies to "&lt;dest&gt;.part" and renames it when complete, so a cut copy is never read as a mod.</summary>
    private static void CopyOne(Android.Content.ContentResolver resolver, Android.Net.Uri tree, Job job, byte[] buffer)
    {
        string? dir = Path.GetDirectoryName(job.Dest);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string part = job.Dest + ".part";
        var uri = Android.Provider.DocumentsContract.BuildDocumentUriUsingTree(tree, job.DocId)!;
        try
        {
            using (var input = resolver.OpenInputStream(uri) ?? throw new IOException("can't open it"))
            using (var output = File.Create(part))
            {
                int n;
                while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    output.Write(buffer, 0, n);
                    lock (_lock) _doneBytes += n;
                }
            }
            File.Move(part, job.Dest, overwrite: true);
        }
        catch
        {
            try { File.Delete(part); } catch { }
            throw;
        }
    }

    private static bool IsLevelArchive(string name) =>
        name.EndsWith(".fnmm", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
        name.EndsWith(".rar", StringComparison.OrdinalIgnoreCase);

    /// <summary>A display name as one safe path segment (no separators, no "." / "..").</summary>
    private static string SafeName(string raw)
    {
        string leaf = raw.Replace('\\', '_').Replace('/', '_').Replace('\0', '_').Trim();
        return leaf.Length == 0 || leaf == "." || leaf == ".." ? "_" : leaf;
    }
#endif
}
