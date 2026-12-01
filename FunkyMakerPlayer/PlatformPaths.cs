using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace FunkyMakerPlayer;

/// <summary>
/// Platform-specific path handling for FunkyMaker Player.
/// Handles differences between Windows/Linux (local folders) and Android (storage).
/// 
/// Android Strategy:
/// - Use app-private storage as the working directory
/// - When user selects a custom folder via SAF, copy files to app-private storage
/// - All file operations work on local copies (fast and reliable)
/// </summary>
public static class PlatformPaths
{
    private const string APP_FOLDER = "FunkyMakerPlayer";
    private const string MODS_FOLDER = "mods";
    
    /// <summary>
    /// Get the base mods directory
    /// - Windows/Linux: ./mods/ (next to exe)
    /// - Android: App-private storage (fast, always accessible)
    /// </summary>
    /// <summary>
    /// Gets the actual directory containing the executable (handles single-file builds cleanly
    /// where AppContext.BaseDirectory points to a temp extraction folder).
    /// </summary>
    public static string GetAppBaseDirectory()
    {
        try
        {
            string? processPath = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(processPath))
            {
                string? dir = Path.GetDirectoryName(processPath);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    return dir;
            }
        }
        catch { }

        return AppDomain.CurrentDomain.BaseDirectory;
    }

    public static string GetModsBasePath()
    {
#if ANDROID
        var context = Android.App.Application.Context;
        var appStorage = context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir?.AbsolutePath ?? "";
        var modsPath = Path.Combine(appStorage, MODS_FOLDER);
        
        if (!Directory.Exists(modsPath))
        {
            Directory.CreateDirectory(modsPath);
            Console.WriteLine($"[PlatformPaths] Created mods directory: {modsPath}");
        }
        if (!_modsCaseNormalized)
        {
            _modsCaseNormalized = true;
            NormalizeModsFolderCase(modsPath);
        }

        return modsPath;
#else
        // Fork: AppData (default) or next to the exe, chosen in Settings → AUDIO & VIDEO → Move Mods Folder.
        return ModsStorage.CurrentPath;
#endif
    }
    
#if ANDROID
    // The FOLDER ACCESS import (SAF folder → app storage) lives in ModsImport.cs.

    private static string SanitizeSafName(string? raw, string fallback)
    {
        string leaf = string.IsNullOrWhiteSpace(raw) ? fallback : Path.GetFileName(raw.Replace('\\', '/'));
        if (string.IsNullOrWhiteSpace(leaf) || leaf == "." || leaf == "..") leaf = fallback;
        foreach (char c in Path.GetInvalidFileNameChars())
            leaf = leaf.Replace(c, '_');
        return string.IsNullOrWhiteSpace(leaf) ? fallback : leaf;
    }
#endif
    
#if ANDROID
    /// <summary>The mod folders the game reads, by their exact (lower-case) names.</summary>
    private static readonly string[] ModSubfolders = { "levels", "notestyles", "notesplashes", "fonts", "countdowns", "characters", "osu" };

    private static bool _modsCaseNormalized;

    /// <summary>
    /// Android's file system is case-sensitive: a mods folder copied from Windows can have "Levels/" or
    /// "NoteStyles/" next to the "levels/" / "notestyles/" the game reads (and creates), and everything
    /// in them was ignored. Moves their contents into the lower-case folder (an item that already
    /// exists there is left where it was, nothing is overwritten) and removes them once empty.
    /// </summary>
    private static void NormalizeModsFolderCase(string modsPath)
    {
        try
        {
            foreach (var dir in Directory.GetDirectories(modsPath))
            {
                string name = Path.GetFileName(dir);
                string? canonical = Array.Find(ModSubfolders, s => s.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (canonical == null || name == canonical) continue;
                string target = Path.Combine(modsPath, canonical);
                Console.WriteLine($"[PlatformPaths] Merging mods/{name} into mods/{canonical}");
                if (!Directory.Exists(target))
                {
                    Directory.Move(dir, target);
                    continue;
                }
                foreach (var entry in Directory.GetFileSystemEntries(dir))
                {
                    string dest = Path.Combine(target, Path.GetFileName(entry));
                    if (File.Exists(dest) || Directory.Exists(dest)) continue; // never overwrite
                    try
                    {
                        if (Directory.Exists(entry)) Directory.Move(entry, dest);
                        else File.Move(entry, dest);
                    }
                    catch (Exception ex) { Console.WriteLine($"[PlatformPaths] Couldn't move {entry}: {ex.Message}"); }
                }
                try { if (Directory.GetFileSystemEntries(dir).Length == 0) Directory.Delete(dir); } catch { }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] Mods folder case check failed: {ex.Message}");
        }
    }
#endif

    /// <summary>
    /// Get the levels directory path (custom user levels)
    /// </summary>
    public static string GetLevelsPath()
    {
        var levelsPath = Path.Combine(GetModsBasePath(), "levels");
        
        if (!Directory.Exists(levelsPath))
        {
            Directory.CreateDirectory(levelsPath);
        }
        
        return levelsPath;
    }
    
    /// <summary>
    /// Get the notestyles directory path (custom note skins)
    /// </summary>
    public static string GetNoteStylesPath()
    {
        var noteStylesPath = Path.Combine(GetModsBasePath(), "notestyles");
        
        if (!Directory.Exists(noteStylesPath))
        {
            Directory.CreateDirectory(noteStylesPath);
        }
        
        return noteStylesPath;
    }
    
    /// <summary>
    /// Get the notesplashes directory path (custom splash effects)
    /// </summary>
    public static string GetNoteSplashesPath()
    {
        var noteSplashesPath = Path.Combine(GetModsBasePath(), "notesplashes");
        
        if (!Directory.Exists(noteSplashesPath))
        {
            Directory.CreateDirectory(noteSplashesPath);
        }
        
        return noteSplashesPath;
    }
    
    /// <summary>
    /// Get the fonts directory path (custom fonts)
    /// </summary>
    public static string GetFontsPath()
    {
        var fontsPath = Path.Combine(GetModsBasePath(), "fonts");
        
        if (!Directory.Exists(fontsPath))
        {
            Directory.CreateDirectory(fontsPath);
        }
        
        return fontsPath;
    }
    
    /// <summary>
    /// Get the countdowns directory path (custom countdown assets)
    /// </summary>
    public static string GetCountdownsPath()
    {
        var countdownsPath = Path.Combine(GetModsBasePath(), "countdowns");
        
        if (!Directory.Exists(countdownsPath))
        {
            Directory.CreateDirectory(countdownsPath);
        }
        
        return countdownsPath;
    }

    /// <summary>
    /// Get the characters directory path (custom playable/opponent characters for Chart Editor and Online)
    /// </summary>
    public static string GetCharactersPath()
    {
        var charactersPath = Path.Combine(GetModsBasePath(), "characters");

        if (!Directory.Exists(charactersPath))
        {
            Directory.CreateDirectory(charactersPath);
        }

        return charactersPath;
    }
    
    /// <summary>
    /// Get the Assets directory path (readonly, bundled with app)
    /// </summary>
    public static string GetAssetsPath()
    {
#if ANDROID
        // On Android, Assets are bundled inside the APK
        return "Assets"; // Will be accessed via ContentManager/AssetManager
#else
        string exeAssets = Path.Combine(GetAppBaseDirectory(), "Assets");
        // Verify bundled assets (e.g. images/) actually exist here so creating Assets/data/hud_settings.json
        // beside a single-file binary never shadows the extracted bundle's Assets/ folder!
        if (Directory.Exists(Path.Combine(exeAssets, "images")))
            return exeAssets;
        return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Assets");
#endif
    }
    
    /// <summary>
    /// Check if we need to request storage permissions (Android 6.0+)
    /// </summary>
    public static bool NeedsStoragePermission()
    {
#if ANDROID
        return Android.OS.Build.VERSION.SdkInt >= Android.OS.BuildVersionCodes.M;
#else
        return false;
#endif
    }
    
    /// <summary>
    /// Initialize all mod directories and scan for content.
    /// Call this once at app startup to ensure folders exist and content is detected.
    /// Returns a summary message for display.
    /// </summary>
    public static string InitializeModDirectories()
    {
        Console.WriteLine("[PlatformPaths] Initializing mod directories...");
        
        try
        {
            // Create all directories (these methods auto-create if missing)
            string modsBase = GetModsBasePath();
            string levels = GetLevelsPath();
            string noteStyles = GetNoteStylesPath();
            string noteSplashes = GetNoteSplashesPath();
            string fonts = GetFontsPath();
            string countdowns = GetCountdownsPath();
            string characters = GetCharactersPath();
            
            Console.WriteLine($"[PlatformPaths] [OK] Mods base: {modsBase}");
            Console.WriteLine($"[PlatformPaths] [OK] Levels: {levels}");
            Console.WriteLine($"[PlatformPaths] [OK] NoteStyles: {noteStyles}");
            Console.WriteLine($"[PlatformPaths] [OK] NoteSplashes: {noteSplashes}");
            Console.WriteLine($"[PlatformPaths] [OK] Fonts: {fonts}");
            Console.WriteLine($"[PlatformPaths] [OK] Countdowns: {countdowns}");
            Console.WriteLine($"[PlatformPaths] [OK] Characters: {characters}");
            
            // Scan for content and count items
            int totalLevels = ScanModContent(levels, "levels", new[] { ".fnmm", ".zip", ".rar" });
            int totalNoteStyles = ScanModContent(noteStyles, "notestyles", null);
            int totalNoteSplashes = ScanModContent(noteSplashes, "notesplashes", null);
            int totalFonts = ScanModContent(fonts, "fonts", new[] { ".otf", ".ttf" });
            int totalCountdowns = ScanModContent(countdowns, "countdowns", null);
            int totalCharacters = ScanModContent(characters, "characters", null);
            
            int totalItems = totalLevels + totalNoteStyles + totalNoteSplashes + totalFonts + totalCountdowns + totalCharacters;
            
            Console.WriteLine("[PlatformPaths] Mod directories initialized successfully!");
            
            // Build summary message
            if (totalItems > 0)
            {
                string summary = $"📁 Carpetas escaneadas!\n\n";
                if (totalLevels > 0) summary += $"🎵 {totalLevels} niveles\n";
                if (totalNoteStyles > 0) summary += $"🎹 {totalNoteStyles} note styles\n";
                if (totalNoteSplashes > 0) summary += $"✨ {totalNoteSplashes} note splashes\n";
                if (totalFonts > 0) summary += $"🔤 {totalFonts} fuentes\n";
                if (totalCountdowns > 0) summary += $"⏱️ {totalCountdowns} countdowns\n";
                return summary.TrimEnd();
            }
            else
            {
                return "📁 Carpetas de mods creadas!\n\nCrea una carpeta con una subcarpeta 'mods' y usa 'GRANT FOLDER ACCESS' para importarla, o 'IMPORT FILE' para un nivel suelto.";
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] ERROR initializing mod directories: {ex.Message}");
            return $"⚠️ Error al escanear carpetas:\n{ex.Message}";
        }
    }
    
    /// <summary>
    /// Scan a mod directory and log what's found
    /// Returns the total count of items found
    /// </summary>
    private static int ScanModContent(string path, string category, string[]? extensions)
    {
        try
        {
            Console.WriteLine($"[PlatformPaths] === Scanning {category} ===");
            Console.WriteLine($"[PlatformPaths] Path: {path}");
            Console.WriteLine($"[PlatformPaths] Exists: {Directory.Exists(path)}");
            
            if (!Directory.Exists(path))
            {
                Console.WriteLine($"[PlatformPaths] {category}: directory not found, skipping scan");
                return 0;
            }
            
            int totalCount = 0;
            
            // Count files
            if (extensions != null)
            {
                foreach (var ext in extensions)
                {
                    // For levels, search recursively to find files in mods/levels/ subdirectory
                    var searchOption = category == "levels" ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                    var files = CaseInsensitivePaths.FilesWithExtension(path, ext, searchOption).ToArray();
                    Console.WriteLine($"[PlatformPaths] Files with extension {ext}: {files.Length}");
                    if (files.Length > 0)
                    {
                        foreach (var file in files)
                        {
                            Console.WriteLine($"[PlatformPaths]   FILE: {Path.GetFileName(file)}");
                        }
                    }
                    totalCount += files.Length;
                }
                
                if (totalCount > 0)
                    Console.WriteLine($"[PlatformPaths] {category}: found {totalCount} file(s)");
            }
            
            // Count folders (for notestyles, notesplashes, countdowns, fonts)
            var dirs = Directory.GetDirectories(path);
            Console.WriteLine($"[PlatformPaths] Total directories found: {dirs.Length}");
            if (dirs.Length > 0)
            {
                totalCount += dirs.Length;
                Console.WriteLine($"[PlatformPaths] {category}: found {dirs.Length} folder(s)");
                foreach (var dir in dirs)
                {
                    Console.WriteLine($"[PlatformPaths]   FOLDER: {Path.GetFileName(dir)}");
                }
            }
            
            Console.WriteLine($"[PlatformPaths] === Total {category}: {totalCount} items ===");
            return totalCount;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] ERROR scanning {category}: {ex.Message}");
            return 0;
        }
    }
    
    /// <summary>
    /// Get a user-friendly message about where to place custom content
    /// </summary>
    public static string GetCustomContentInstructions()
    {
#if ANDROID
        return $"The app imports mods from a folder you select (it copies them into app storage).\n\n" +
               $"1. Create a folder with a 'mods' subfolder, e.g.:\n" +
               $"   Documents → FunkyMakerPlayerPublicMods → mods\n\n" +
               $"2. Put your content in mods:\n" +
               $"   • levels/ - Custom levels (.fnmm, .rar)\n" +
               $"   • notestyles/ - Note skins\n" +
               $"   • notesplashes/ - Splash effects\n" +
               $"   • fonts/ - Custom fonts\n" +
               $"   • countdowns/ - Countdown assets\n\n" +
               $"3. Use 'GRANT FOLDER ACCESS' and select the folder containing 'mods'.\n" +
               $"   Or use 'IMPORT FILE' to import a single level.\n\n" +
               $"The game's own mods folder also shows up as 'FunkyMaker Mods' in the\n" +
               $"system Files app (side menu), where you can add, rename or delete files.";
#else
        return $"Place custom content in the 'mods' folder next to the game executable.\n\n" +
               $"Subfolders: levels, notestyles, notesplashes, fonts, countdowns";
#endif
    }

#if ANDROID
    /// <summary>
    /// Open Android file picker to select a .FNMM file
    /// Returns the path to the imported file in the levels directory, or null if cancelled
    /// </summary>
    public static System.Threading.Tasks.Task<string?> OpenFilePickerAsync()
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<string?>();
        
        try
        {
            var activity = Microsoft.Xna.Framework.Game.Activity as Platforms.Android.MainActivity;
            if (activity == null)
            {
                Console.WriteLine("[PlatformPaths] Failed to get MainActivity reference");
                tcs.SetResult(null);
                return tcs.Task;
            }
            
            activity.PickFile((uri, fileName, stream) =>
            {
                if (uri == null || stream == null)
                {
                    Console.WriteLine("[PlatformPaths] File picker cancelled or failed");
                    tcs.TrySetResult(null);
                    return;
                }

                // Copy on a background thread so large .fnmm/.osz files never trigger Android 5s ANR on UI thread
                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        using (stream)
                        {
                            // Save to levels directory with sanitized filename
                            var levelsPath = GetLevelsPath();
                            string safeName = SanitizeSafName(fileName, "imported.fnmm");
                            var destPath = Path.Combine(levelsPath, safeName);

                            // Ensure unique filename
                            int counter = 1;
                            while (File.Exists(destPath))
                            {
                                var nameWithoutExt = Path.GetFileNameWithoutExtension(safeName);
                                var ext = Path.GetExtension(safeName);
                                destPath = Path.Combine(levelsPath, $"{nameWithoutExt}_{counter}{ext}");
                                counter++;
                            }

                            using (var fileStream = File.Create(destPath))
                                stream.CopyTo(fileStream);

                            Console.WriteLine($"[PlatformPaths] File imported to: {destPath}");
                            tcs.TrySetResult(destPath);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[PlatformPaths] Failed to import file: {ex.Message}");
                        tcs.TrySetResult(null);
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] Failed to open file picker: {ex.Message}");
            tcs.TrySetResult(null);
        }
        
        return tcs.Task;
    }

    private static readonly HashSet<string> SkinImportExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".xml", ".json", ".ogg", ".wav", ".mp3", ".zip", ".rar", ".ttf", ".otf"
    };

    /// <summary>
    /// Opens Android's single-file picker and copies the chosen file into a unique temp path
    /// (does NOT place it in mods/levels/). Used by in-menu skin slot pickers.
    /// </summary>
    public static System.Threading.Tasks.Task<(string? FilePath, string DisplayName)> OpenSingleFileToStagingAsync(string stagingRoot)
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<(string? FilePath, string DisplayName)>();
        try
        {
            var activity = Microsoft.Xna.Framework.Game.Activity as Platforms.Android.MainActivity;
            if (activity == null)
            {
                tcs.SetResult((null, ""));
                return tcs.Task;
            }

            activity.PickFile((uri, fileName, stream) =>
            {
                if (uri == null || stream == null)
                {
                    tcs.TrySetResult((null, ""));
                    return;
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    try
                    {
                        using (stream)
                        {
                            Directory.CreateDirectory(stagingRoot);
                            string safeName = SanitizeSafName(fileName, "picked_file");
                            string dest = Path.Combine(stagingRoot, Guid.NewGuid().ToString("N")[..8] + "_" + safeName);
                            using (var dst = File.Create(dest))
                                stream.CopyTo(dst);
                            tcs.TrySetResult((dest, safeName));
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[PlatformPaths] Single-file staging failed: {ex.Message}");
                        tcs.TrySetResult((null, ""));
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] OpenSingleFileToStagingAsync failed: {ex.Message}");
            tcs.TrySetResult((null, ""));
        }
        return tcs.Task;
    }

    /// <summary>
    /// Opens Android's multi-file picker and copies chosen skin files into a temporary staging folder.
    /// </summary>
    public static System.Threading.Tasks.Task<(string? StagingDir, List<string> FilePaths)> OpenMultiFilePickerToStagingAsync()
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<(string? StagingDir, List<string> FilePaths)>();
        try
        {
            var activity = Microsoft.Xna.Framework.Game.Activity as Platforms.Android.MainActivity;
            if (activity == null)
            {
                tcs.SetResult((null, new List<string>()));
                return tcs.Task;
            }

            activity.PickMultipleFiles(items =>
            {
                if (items == null || items.Count == 0)
                {
                    tcs.TrySetResult((null, new List<string>()));
                    return;
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    string staging = Path.Combine(Path.GetTempPath(), "fmp_skin_" + Guid.NewGuid().ToString("N"));
                    Directory.CreateDirectory(staging);
                    var copied = new List<string>();
                    try
                    {
                        var cr = Android.App.Application.Context.ContentResolver;
                        foreach (var (uri, rawName) in items)
                        {
                            string safeName = SanitizeSafName(rawName, "skin_file");
                            string dest = Path.Combine(staging, safeName);
                            using var src = cr?.OpenInputStream(uri);
                            if (src == null) continue;
                            using (var dst = File.Create(dest))
                                src.CopyTo(dst);
                            copied.Add(dest);
                        }
                        tcs.TrySetResult(copied.Count > 0 ? (staging, copied) : (null, copied));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[PlatformPaths] Multi-file staging failed: {ex.Message}");
                        try { Directory.Delete(staging, true); } catch { }
                        tcs.TrySetResult((null, new List<string>()));
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] OpenMultiFilePickerToStagingAsync failed: {ex.Message}");
            tcs.TrySetResult((null, new List<string>()));
        }
        return tcs.Task;
    }

    /// <summary>
    /// Opens Android's folder picker and copies skin assets from the chosen directory tree into a temporary staging folder.
    /// </summary>
    public static System.Threading.Tasks.Task<(string? StagingDir, string FolderName)> OpenDirectoryPickerToStagingAsync()
    {
        var tcs = new System.Threading.Tasks.TaskCompletionSource<(string? StagingDir, string FolderName)>();
        try
        {
            var activity = Microsoft.Xna.Framework.Game.Activity as Platforms.Android.MainActivity;
            if (activity == null)
            {
                tcs.SetResult((null, ""));
                return tcs.Task;
            }

            activity.PickDirectory(folderUri =>
            {
                if (folderUri == null)
                {
                    tcs.TrySetResult((null, ""));
                    return;
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    string staging = Path.Combine(Path.GetTempPath(), "fmp_skindir_" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        var context = Android.App.Application.Context;
                        var root = AndroidX.DocumentFile.Provider.DocumentFile.FromTreeUri(context, folderUri);
                        if (root == null || !root.Exists())
                        {
                            tcs.TrySetResult((null, ""));
                            return;
                        }

                        Directory.CreateDirectory(staging);
                        string folderName = SanitizeSafName(root.Name, "Imported Skin");
                        int fileCount = 0;
                        CopySkinDocumentTree(context, root, staging, depth: 0, ref fileCount);
                        if (fileCount == 0)
                        {
                            try { Directory.Delete(staging, true); } catch { }
                            tcs.TrySetResult((null, ""));
                            return;
                        }
                        tcs.TrySetResult((staging, folderName));
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[PlatformPaths] Directory staging failed: {ex.Message}");
                        try { Directory.Delete(staging, true); } catch { }
                        tcs.TrySetResult((null, ""));
                    }
                });
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] OpenDirectoryPickerToStagingAsync failed: {ex.Message}");
            tcs.TrySetResult((null, ""));
        }
        return tcs.Task;
    }

    private static void CopySkinDocumentTree(Android.Content.Context context, AndroidX.DocumentFile.Provider.DocumentFile dir, string destDir, int depth, ref int fileCount)
    {
        const int MaxDepth = 4;
        const int MaxFiles = 256;
        const long MaxSingleFileBytes = 64L * 1024 * 1024;
        if (depth > MaxDepth || fileCount >= MaxFiles) return;

        var items = dir.ListFiles();
        if (items == null) return;
        foreach (var item in items)
        {
            if (fileCount >= MaxFiles) break;
            if (item.IsDirectory)
            {
                string subName = SanitizeSafName(item.Name, "sub");
                string subDest = Path.Combine(destDir, subName);
                Directory.CreateDirectory(subDest);
                CopySkinDocumentTree(context, item, subDest, depth + 1, ref fileCount);
            }
            else if (item.IsFile)
            {
                string fileName = SanitizeSafName(item.Name, "file");
                string ext = Path.GetExtension(fileName);
                if (!SkinImportExtensions.Contains(ext)) continue;
                long len = item.Length();
                if (len > MaxSingleFileBytes) continue;
                using var src = context.ContentResolver?.OpenInputStream(item.Uri);
                if (src == null) continue;
                using var dst = File.Create(Path.Combine(destDir, fileName));
                src.CopyTo(dst);
                fileCount++;
            }
        }
    }
    
    /// <summary>
    /// Get the crash logs directory path (app-private external storage — Scoped Storage safe on Android 10-16)
    /// </summary>
    public static string GetCrashLogsPath()
    {
        var context = Android.App.Application.Context;
        var appStorage = context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir?.AbsolutePath ?? "";
        var crashPath = Path.Combine(appStorage, "crashes");

        if (!Directory.Exists(crashPath))
        {
            Directory.CreateDirectory(crashPath);
            Console.WriteLine($"[PlatformPaths] Created crash logs directory: {crashPath}");
        }

        return crashPath;
    }
#endif

#if !BLAZORGL && !ANDROID
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OPENFILENAMEW
    {
        public int lStructSize;
        public IntPtr hwndOwner;
        public IntPtr hInstance;
        public string lpstrFilter;
        public IntPtr lpstrCustomFilter;
        public int nMaxCustFilter;
        public int nFilterIndex;
        public IntPtr lpstrFile;
        public int nMaxFile;
        public IntPtr lpstrFileTitle;
        public int nMaxFileTitle;
        public string? lpstrInitialDir;
        public string lpstrTitle;
        public int Flags;
        public short nFileOffset;
        public short nFileExtension;
        public string? lpstrDefExt;
        public IntPtr lCustData;
        public IntPtr lpfnHook;
        public string? lpTemplateName;
        public IntPtr pvReserved;
        public int dwReserved;
        public int flagsEx;
    }

    [DllImport("comdlg32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool GetOpenFileNameW(ref OPENFILENAMEW ofn);

    /// <summary>
    /// Opens a native Windows file picker dialog with the specified null-delimited filter.
    /// </summary>
    public static List<string> PickDesktopFiles(string filter, string title, bool allowMultiSelect = false)
    {
        var results = new List<string>();
        if (!OperatingSystem.IsWindows())
            return PickLinuxFiles(filter, title, allowMultiSelect);

        const int OFN_NOCHANGEDIR      = 0x00000008;
        const int OFN_ALLOWMULTISELECT = 0x00000200;
        const int OFN_PATHMUSTEXIST    = 0x00000800;
        const int OFN_FILEMUSTEXIST    = 0x00001000;
        const int OFN_EXPLORER         = 0x00080000;
        const int MAX_BUFFER_CHARS     = 65536;

        IntPtr fileBuffer = Marshal.AllocHGlobal(MAX_BUFFER_CHARS * 2);
        try
        {
            // Zero the entire buffer so single-file picks (which only write ONE trailing NUL) never
            // cause multi-string parsing to read uninitialized heap garbage past the first NUL!
            var zeros = new byte[MAX_BUFFER_CHARS * 2];
            Marshal.Copy(zeros, 0, fileBuffer, zeros.Length);

            int flags = OFN_EXPLORER | OFN_FILEMUSTEXIST | OFN_PATHMUSTEXIST | OFN_NOCHANGEDIR;
            if (allowMultiSelect) flags |= OFN_ALLOWMULTISELECT;

            var ofn = new OPENFILENAMEW
            {
                lStructSize = Marshal.SizeOf<OPENFILENAMEW>(),
                hwndOwner   = GetWindowsOwnerHwnd(),
                lpstrFilter = filter,
                nFilterIndex = 1,
                lpstrFile   = fileBuffer,
                nMaxFile    = MAX_BUFFER_CHARS,
                lpstrTitle  = title,
                Flags       = flags
            };

            if (GetOpenFileNameW(ref ofn))
            {
                if (!allowMultiSelect)
                {
                    string? single = Marshal.PtrToStringUni(fileBuffer);
                    if (!string.IsNullOrEmpty(single))
                        results.Add(single);
                }
                else
                {
                    var parts = new List<string>();
                    int offsetBytes = 0;
                    while (offsetBytes < MAX_BUFFER_CHARS * 2)
                    {
                        string? s = Marshal.PtrToStringUni(IntPtr.Add(fileBuffer, offsetBytes));
                        if (string.IsNullOrEmpty(s))
                            break;
                        parts.Add(s);
                        offsetBytes += (s.Length + 1) * 2;
                    }

                    if (parts.Count == 1)
                    {
                        results.Add(parts[0]);
                    }
                    else if (parts.Count > 1)
                    {
                        string directory = parts[0];
                        for (int i = 1; i < parts.Count; i++)
                            results.Add(Path.Combine(directory, parts[i]));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] Error opening desktop file dialog: {ex.Message}");
        }
        finally
        {
            Marshal.FreeHGlobal(fileBuffer);
        }

        return results;
    }

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialogCom { }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOpenDialogCom
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        void GetFileTypeIndex(out uint piFileType);
        void Advise(IntPtr pfde, out uint pdwCookie);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        void GetOptions(out uint pfos);
        void SetDefaultFolder(IShellItemCom psi);
        void SetFolder(IShellItemCom psi);
        void GetFolder(out IShellItemCom ppsi);
        void GetCurrentSelection(out IShellItemCom ppsi);
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        void GetResult(out IShellItemCom ppsi);
        void AddPlace(IShellItemCom psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemCom
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItemCom ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItemCom psi, uint hint, out int piOrder);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private static IntPtr GetWindowsOwnerHwnd()
    {
        try
        {
            IntPtr h = System.Diagnostics.Process.GetCurrentProcess().MainWindowHandle;
            return h != IntPtr.Zero ? h : GetForegroundWindow();
        }
        catch { return IntPtr.Zero; }
    }

    /// <summary>
    /// Opens a native desktop folder picker dialog (Windows IFileOpenDialog FOS_PICKFOLDERS, Linux zenity/kdialog).
    /// Returns the chosen directory path, or null if cancelled.
    /// </summary>
    public static string? PickDesktopFolder(string title)
    {
        if (!OperatingSystem.IsWindows())
            return PickLinuxFolder(title);

        const uint FOS_PICKFOLDERS = 0x00000020;
        const uint FOS_FORCEFILESYSTEM = 0x00000040;
        const uint FOS_PATHMUSTEXIST = 0x00000800;
        const uint SIGDN_FILESYSPATH = 0x80058000;

        IFileOpenDialogCom? dialog = null;
        try
        {
            dialog = (IFileOpenDialogCom)new FileOpenDialogCom();
            dialog.GetOptions(out uint options);
            dialog.SetOptions(options | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM | FOS_PATHMUSTEXIST);
            if (!string.IsNullOrWhiteSpace(title))
                dialog.SetTitle(title);

            int hr = dialog.Show(GetWindowsOwnerHwnd());
            if (hr != 0) return null; // cancelled (0x800704C7) or error
            dialog.GetResult(out var item);
            try
            {
                item.GetDisplayName(SIGDN_FILESYSPATH, out string path);
                return Directory.Exists(path) ? path : null;
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] Error opening desktop folder dialog: {ex.Message}");
            return null;
        }
        finally
        {
            if (dialog != null) Marshal.ReleaseComObject(dialog);
        }
    }

    private static string? PickLinuxFolder(string title)
    {
        var zenity = RunDialogTool("zenity", new List<string> { "--file-selection", "--directory", $"--title={title}" }, allowDirectories: true);
        if (zenity != null) return zenity.Count > 0 ? zenity[0] : null;

        var kdialog = RunDialogTool("kdialog", new List<string>
        {
            "--title", title, "--getexistingdirectory",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
        }, allowDirectories: true);
        if (kdialog != null) return kdialog.Count > 0 ? kdialog[0] : null;

        return null;
    }

    /// <summary>
    /// Linux/other Unix fallback for <see cref="PickDesktopFiles"/>: tries zenity, then kdialog.
    /// Converts the Win32 null-delimited filter ("Desc\0*.a;*.b\0...") into each tool's syntax.
    /// Returns an empty list if no dialog tool is available or the user cancels.
    /// </summary>
    private static List<string> PickLinuxFiles(string filter, string title, bool allowMultiSelect)
    {
        var filters = new List<(string Desc, string[] Patterns)>();
        string[] parts = (filter ?? "").Split('\0');
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            if (string.IsNullOrEmpty(parts[i]) || string.IsNullOrEmpty(parts[i + 1])) break;
            var rawPatterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Expand wildcard patterns for case-sensitive Linux GTK/Qt filters (e.g. *.fnmm -> *.fnmm *.FNMM; *.* -> *)
            var expanded = new List<string>(rawPatterns.Length * 2);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var pat in rawPatterns)
            {
                string norm = pat == "*.*" ? "*" : pat;
                if (seen.Add(norm)) expanded.Add(norm);
                string upper = norm.ToUpperInvariant();
                if (seen.Add(upper)) expanded.Add(upper);
                string lower = norm.ToLowerInvariant();
                if (seen.Add(lower)) expanded.Add(lower);
            }
            filters.Add((parts[i], expanded.ToArray()));
        }

        // zenity: --file-filter="Desc | *.a *.b"
        var zenityArgs = new List<string> { "--file-selection", $"--title={title}" };
        if (allowMultiSelect) { zenityArgs.Add("--multiple"); zenityArgs.Add("--separator=\n"); }
        foreach (var (desc, patterns) in filters)
            zenityArgs.Add($"--file-filter={desc} | {string.Join(' ', patterns)}");

        var picked = RunDialogTool("zenity", zenityArgs);
        if (picked != null) return picked;

        // kdialog: --getopenfilename <startDir> "*.a *.b|Desc\n*.c|Other"
        string kFilter = string.Join("\n", filters.ConvertAll(f => $"{string.Join(' ', f.Patterns)}|{f.Desc}"));
        var kdialogArgs = new List<string> { "--title", title, "--getopenfilename",
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), kFilter };
        if (allowMultiSelect) { kdialogArgs.Add("--multiple"); kdialogArgs.Add("--separate-output"); }

        picked = RunDialogTool("kdialog", kdialogArgs);
        if (picked != null) return picked;

        Console.WriteLine("[PlatformPaths] No file dialog tool found (install zenity or kdialog), " +
                          "or copy level files into the mods/levels folder.");
        return new List<string>();
    }

    /// <summary>
    /// Runs a dialog tool and returns the selected paths (one per line), an empty list on cancel,
    /// or null when the tool is not installed / cannot be started / failed abnormally.
    /// </summary>
    private static List<string>? RunDialogTool(string tool, List<string> args, bool allowDirectories = false)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = tool,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc == null) return null;
            // Drain stderr asynchronously so noisy GTK/Qt warnings never deadlock the stdout pipe
            proc.ErrorDataReceived += (_, _) => { };
            proc.BeginErrorReadLine();
            string output = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit();

            var results = new List<string>();
            if (proc.ExitCode == 1 || proc.ExitCode == 5) return results; // user cancelled or timed out
            if (proc.ExitCode != 0) return null; // abnormal tool failure — allow fallback to next dialog tool
            foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                string line = rawLine.TrimEnd('\r');
                if (File.Exists(line) || (allowDirectories && Directory.Exists(line))) results.Add(line);
            }
            return results;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null; // tool not installed
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[PlatformPaths] {tool} failed: {ex.Message}");
            return null;
        }
    }
#endif
}
