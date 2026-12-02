using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace FunkyMakerPlayer;

/// <summary>
/// Loads a .FNMM file.
/// Supports two container formats:
///   • ZIP  (PK header) — native format used by Funky Maker itself.
///   • RAR  (Rar! header) — older export format.
///
/// Internal layout variants:
///   • Flat  — files at root: data.json, scene.json, events.json, music.ogg, sprites/…
///   • Nested — files inside a single sub-folder (UUID-named).
/// </summary>
public static class FnmmLoader
{
    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas         = true,
        ReadCommentHandling         = JsonCommentHandling.Skip,
    };

    // ── Public entry point ──────────────────────────────────────────────────

    public static FnmmLevel Load(string fnmmPath, Action<float, string>? progressCallback = null, bool chartOnly = false)
    {
        // osu!mania difficulty (fork, Osu/): converted in memory
        if (Osu.OsuLibrary.IsOsuChart(fnmmPath))
            return Osu.OsuLevelLoader.Load(fnmmPath, progressCallback);

        progressCallback?.Invoke(0.05f, "Reading archive...");
        
        // Psych Engine mod folder or unpacked Funky Maker level folder
        if (Directory.Exists(fnmmPath))
        {
            string? unpackedLevelDir = FindLevelDir(fnmmPath);
            if (unpackedLevelDir != null)
            {
                return LoadFromDirectory(unpackedLevelDir, Path.GetFileName(fnmmPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), progressCallback, chartOnly);
            }

            // Check if it's a Psych Engine mod
            string dataDir = Path.Combine(fnmmPath, "data");
            if (Directory.Exists(dataDir))
            {
                throw new Exception("PSYCH_ENGINE_MOD"); // Special marker for Game1 to handle
            }
            throw new Exception($"Not a valid level folder: {fnmmPath}");
        }

        byte[] header = new byte[4];
        using (var fs = File.OpenRead(fnmmPath))
            _ = fs.Read(header, 0, 4);

        progressCallback?.Invoke(0.1f, "Reading archive...");

        bool isZip = header[0] == 0x50 && header[1] == 0x4B; // PK (.fnmm or .zip)
        bool isRar = header[0] == 0x52 && header[1] == 0x61; // Ra (.rar)

        if (isZip)
        {
            try
            {
                // Load directly from the ZIP on disk; legacy JSON files (data.json / evt.json /
                // scene.json / sprite.json) are converted on the fly inside LoadFromZipArchive
                // without unpacking and re-zipping the whole archive in RAM.
                return LoadFromZip(fnmmPath, progressCallback, chartOnly);
            }
            catch
            {
                // Fallback to SharpCompress extraction (same logic as .rar) — handles .zip files
                // that contain an inner .fnmm/.rar archive or non-standard directory structures
                return LoadFromRar(fnmmPath, progressCallback, chartOnly);
            }
        }
        if (isRar)
            return LoadFromRar(fnmmPath, progressCallback, chartOnly);

        // Final fallback: attempt SharpCompress extraction for any other supported archive container
        try
        {
            return LoadFromRar(fnmmPath, progressCallback, chartOnly);
        }
        catch
        {
            throw new Exception($"Unknown level container format (header: {header[0]:X2} {header[1]:X2})");
        }
    }

    /// <summary>
    /// Creates a lightweight chart-only .fnmm ZIP at <paramref name="destZipPath"/> containing ONLY
    /// canonical chart JSON (data.json), meta.json (if present), minimal orientation scene.json,
    /// and music.ogg — stripping all sprite PNGs and loose images so low-RAM / 32-bit multiplayer
    /// clients only download ~3-12 MB instead of 100-250 MB.
    /// </summary>
    public static long PackChartOnlyFnmm(string sourcePath, string destZipPath)
    {
        var loaded = Load(sourcePath, progressCallback: null, chartOnly: true);

        string? dataJson = null;
        string? metaJson = null;
        string? rawSceneJson = null;
        bool landscape = loaded.Scene.Landscape;
        byte[]? musicBytes = loaded.MusicData;

        // Preserve exact original/converted data.json & meta.json text when possible so every field survives verbatim.
        if (Directory.Exists(sourcePath))
        {
            string? dir = FindLevelDir(sourcePath);
            if (dir != null)
            {
                string df = CaseInsensitivePaths.Find(dir, "data.json");
                if (File.Exists(df))
                {
                    dataJson = File.ReadAllText(df);
                    if (dataJson.Contains("\"notes\"") && !dataJson.Contains("\"strumlines\""))
                        dataJson = FnmmConverter.ConvertData(dataJson);
                }
                string mf = CaseInsensitivePaths.Find(dir, "meta.json");
                if (File.Exists(mf)) metaJson = File.ReadAllText(mf);
                string sf = CaseInsensitivePaths.Find(dir, "scene.json");
                if (File.Exists(sf)) rawSceneJson = File.ReadAllText(sf);
            }
        }
        else
        {
            byte[] hdr = new byte[2];
            using (var fs = File.OpenRead(sourcePath)) _ = fs.Read(hdr, 0, 2);
            if (hdr[0] == 0x50 && hdr[1] == 0x4B)
            {
                try
                {
                    using var srcZip = ZipFile.OpenRead(sourcePath);
                    string prefix = "";
                    if (GetZipEntry(srcZip, "data.json") == null)
                    {
                        var nested = srcZip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/data.json", StringComparison.OrdinalIgnoreCase));
                        if (nested != null) prefix = nested.FullName.Replace('\\', '/')[..^"data.json".Length];
                    }
                    string? rawData = TryReadZipText(srcZip, prefix + "data.json");
                    bool isOld = false;
                    if (rawData != null)
                    {
                        isOld = FnmmConverter.IsOldZip(srcZip, prefix, rawData);
                        dataJson = isOld ? FnmmConverter.ConvertData(rawData) : rawData;
                    }
                    metaJson = TryReadZipText(srcZip, prefix + "meta.json");
                    rawSceneJson = TryReadZipText(srcZip, prefix + "scene.json");
                    if (rawSceneJson != null && isOld) rawSceneJson = FnmmConverter.ConvertScene(rawSceneJson);
                }
                catch { /* fall back to serialized Data below */ }
            }
        }

        if (string.IsNullOrEmpty(dataJson))
            dataJson = JsonSerializer.Serialize(loaded.Data);
        if (string.IsNullOrEmpty(metaJson))
            metaJson = JsonSerializer.Serialize(loaded.Meta);

        string sceneJson = ChartOnlySceneJson(rawSceneJson, loaded.Scene);

        if (File.Exists(destZipPath)) File.Delete(destZipPath);
        using (var outFs = File.Create(destZipPath))
        using (var outZip = new ZipArchive(outFs, ZipArchiveMode.Create, leaveOpen: false))
        {
            static void WriteTextEntry(ZipArchive z, string name, string content)
            {
                var e = z.CreateEntry(name, CompressionLevel.Fastest);
                using var sw = new StreamWriter(e.Open(), System.Text.Encoding.UTF8);
                sw.Write(content);
            }

            WriteTextEntry(outZip, "data.json", dataJson);
            WriteTextEntry(outZip, "meta.json", metaJson);
            WriteTextEntry(outZip, "scene.json", sceneJson);

            if (musicBytes != null && musicBytes.Length > 0)
            {
                // OGG is already compressed; store without re-compressing to keep packing fast.
                var musicEntry = outZip.CreateEntry("music.ogg", CompressionLevel.NoCompression);
                using var ms = musicEntry.Open();
                ms.Write(musicBytes, 0, musicBytes.Length);
            }
        }

        return new FileInfo(destZipPath).Length;
    }

    /// <summary>
    /// scene.json of a chart-only package: the source scene with its objects and icons emptied (no
    /// sprites are sent), but its cameras and every other field kept, so the match plays exactly like
    /// the full level loaded in Chart-Only mode (which keeps the cameras too).
    /// </summary>
    private static string ChartOnlySceneJson(string? rawSceneJson, FnmmScene loadedScene)
    {
        bool landscape = loadedScene.Landscape;
        // No readable source scene.json (RAR / nested containers): rebuild it from the loaded scene,
        // cameras in the format they came in (like FnmmSaver).
        var cameras = loadedScene.Cameras.Select(c => c.UsesNestedPositionFormat
            ? (object)new { position = new { x = c.X, y = c.Y }, scale = c.Scale }
            : new { x = c.X, y = c.Y, scale = c.Scale }).ToList();
        string fallback = JsonSerializer.Serialize(new { landscape, objects = Array.Empty<object>(), icons = Array.Empty<string>(), cameras });
        if (string.IsNullOrWhiteSpace(rawSceneJson)) return fallback;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(rawSceneJson.TrimStart('﻿')) is not System.Text.Json.Nodes.JsonObject scene)
                return fallback;
            scene["objects"] = new System.Text.Json.Nodes.JsonArray();
            scene["icons"] = new System.Text.Json.Nodes.JsonArray();
            scene["landscape"] = landscape;
            return scene.ToJsonString();
        }
        catch
        {
            return fallback;
        }
    }

    /// <summary>
    /// Reads only a level's data.json (fork: freeplay difficulty). Folders and ZIP .fnmm are read
    /// directly; old-format ZIPs, RAR and other containers go through the full <see cref="Load"/>.
    /// Returns null if the chart can't be read.
    /// </summary>
    public static FnmmData? TryLoadChartData(string path)
    {
        try
        {
            if (Osu.OsuLibrary.IsOsuChart(path))
                return Osu.OsuLevelLoader.LoadChartData(path);
            if (Directory.Exists(path))
            {
                string? dir = FindLevelDir(path);
                return dir == null ? null : ParseJson<FnmmData>(File.ReadAllText(CaseInsensitivePaths.Find(dir, "data.json")));
            }

            byte[] header = new byte[2];
            using (var fs = File.OpenRead(path))
                _ = fs.Read(header, 0, 2);

            if (header[0] == 0x50 && header[1] == 0x4B)
            {
                try
                {
                    using var zip = ZipFile.OpenRead(path);
                    var entry = zip.GetEntry("data.json")
                        ?? zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/data.json", StringComparison.OrdinalIgnoreCase));
                    if (entry != null)
                    {
                        using var sr = new StreamReader(entry.Open());
                        string dataText = sr.ReadToEnd();
                        if (dataText.Contains("\"notes\"") && !dataText.Contains("\"strumlines\""))
                            dataText = FnmmConverter.ConvertData(dataText);
                        return ParseJson<FnmmData>(dataText);
                    }
                }
                catch { /* fall through to SharpCompress archive reader */ }
            }

            // Non-ZIP archive (.rar or nested): read only data.json via SharpCompress without loading sprites/music
            using (var archive = ArchiveFactory.OpenArchive(path))
            {
                var dataEntry = archive.Entries.FirstOrDefault(e =>
                    !e.IsDirectory &&
                    (e.Key ?? "").Replace('\\', '/').Split('/').Last().Equals("data.json", StringComparison.OrdinalIgnoreCase));
                if (dataEntry != null)
                {
                    using var sr = new StreamReader(dataEntry.OpenEntryStream());
                    string dataText = sr.ReadToEnd();
                    if (dataText.Contains("\"notes\"") && !dataText.Contains("\"strumlines\""))
                        dataText = FnmmConverter.ConvertData(dataText);
                    return ParseJson<FnmmData>(dataText);
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Opens a level and lets <paramref name="use"/> read single files by their path inside the level
    /// ("music.ogg", "scene.json", "sprites/x/0.png"; null when missing), without loading the rest
    /// (fork: Freeplay audio preview and icons). Folders and ZIP .fnmm only (old-format JSONs are
    /// converted on the fly without re-zipping the archive); RAR and other containers return default.
    /// </summary>
    public static T? WithLevelFiles<T>(string path, Func<Func<string, byte[]?>, T?> use)
    {
        // .FML levels (provisional): sprites/<name>/sprite.json and <n>.png don't exist, so they are
        // built from the atlas when asked for. Opened on the first sprites/ read only.
        FmlSprites? fml = null;
        bool fmlChecked = false;
        try
        {
            if (Directory.Exists(path))
            {
                string? dir = FindLevelDir(path);
                if (dir == null) return default;
                return use(rel =>
                {
                    if (IsSpritePath(rel))
                    {
                        if (!fmlChecked)
                        {
                            fmlChecked = true;
                            string sd = CaseInsensitivePaths.FindDir(dir, "sprites");
                            if (Directory.Exists(sd)) fml = OpenFmlSprites(sd);
                        }
                        if (fml != null) return fml.ReadVirtual(rel);
                    }
                    string? f = CaseInsensitivePaths.ResolveFile(dir, rel.Split('/', StringSplitOptions.RemoveEmptyEntries));
                    return f != null ? File.ReadAllBytes(f) : null;
                });
            }

            byte[] header = new byte[2];
            using (var fs = File.OpenRead(path))
                _ = fs.Read(header, 0, 2);
            if (header[0] != 0x50 || header[1] != 0x4B) return default;

            using var zip = ZipFile.OpenRead(path);
            string prefix = "";
            if (zip.GetEntry("data.json") == null)
            {
                var nested = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/data.json", StringComparison.OrdinalIgnoreCase));
                if (nested == null) return default;
                prefix = nested.FullName.Replace('\\', '/')[..^"data.json".Length];
            }
            bool isOld = FnmmConverter.IsOldZip(zip, prefix);
            return use(rel =>
            {
                if (IsSpritePath(rel))
                {
                    if (!fmlChecked)
                    {
                        fmlChecked = true;
                        string sp = prefix + "sprites/";
                        var rootFiles = zip.Entries
                            .Select(e => e.FullName.Replace('\\', '/'))
                            .Where(n => n.StartsWith(sp, StringComparison.OrdinalIgnoreCase))
                            .Select(n => n[sp.Length..])
                            .Where(r => r.Length > 0 && !r.Contains('/'))
                            .ToList();
                        fml = FmlSprites.TryOpen(rootFiles, name => TryReadZipBytes(zip, sp + name));
                    }
                    if (fml != null) return fml.ReadVirtual(rel);
                }
                byte[]? raw = TryReadZipBytes(zip, prefix + rel);
                if (raw == null || !isOld) return raw;
                if (rel.Equals("scene.json", StringComparison.OrdinalIgnoreCase))
                    return System.Text.Encoding.UTF8.GetBytes(FnmmConverter.ConvertScene(System.Text.Encoding.UTF8.GetString(raw)));
                if (rel.EndsWith("/sprite.json", StringComparison.OrdinalIgnoreCase))
                    return System.Text.Encoding.UTF8.GetBytes(FnmmConverter.FixSpriteJson(System.Text.Encoding.UTF8.GetString(raw)));
                if (rel.Equals("data.json", StringComparison.OrdinalIgnoreCase))
                    return System.Text.Encoding.UTF8.GetBytes(FnmmConverter.ConvertData(System.Text.Encoding.UTF8.GetString(raw)));
                return raw;
            });
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FnmmLoader] WithLevelFiles({Path.GetFileName(path)}) failed: {ex.Message}");
            return default;
        }
        finally
        {
            fml?.Dispose();
        }
    }

    private static bool IsSpritePath(string rel) =>
        rel.Replace('\\', '/').StartsWith("sprites/", StringComparison.OrdinalIgnoreCase);

    /// <summary>Parses a level JSON file (same rules as the loader), or null if it's invalid.</summary>
    public static T? TryParseJson<T>(byte[]? utf8) where T : class
    {
        if (utf8 == null) return null;
        try
        {
            using var sr = new StreamReader(new MemoryStream(utf8)); // drops a BOM, like the loader's readers
            return ParseJson<T>(sr.ReadToEnd());
        }
        catch { return null; }
    }

    // ── ZIP loader ──────────────────────────────────────────────────────────

    private static FnmmLevel LoadFromZip(string path, Action<float, string>? progressCallback = null, bool chartOnly = false)
    {
        using var zip = ZipFile.OpenRead(path);
        return LoadFromZipArchive(zip, Path.GetFileNameWithoutExtension(path), progressCallback, chartOnly);
    }

    private static FnmmLevel LoadFromZipArchive(ZipArchive zip, string fallbackName, Action<float, string>? progressCallback = null, bool chartOnly = false)
    {
        progressCallback?.Invoke(0.15f, "Parsing level data...");
        
        // Detect layout: flat (data.json at root) or nested (subfolder/data.json)
        string prefix = "";
        if (GetZipEntry(zip, "data.json") == null)
        {
            var nested = zip.Entries
                .FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/data.json", StringComparison.OrdinalIgnoreCase));
            if (nested == null)
                throw new Exception("data.json not found in .FNMM archive.");
            prefix = nested.FullName.Replace('\\', '/')[..^"data.json".Length];
        }

        var level = new FnmmLevel();
        level.LevelName = fallbackName;

        // ── Core JSONs ───────────────────────────────────────────────────────
        progressCallback?.Invoke(0.25f, "Parsing level data...");
        string rawDataText = ReadZipText(zip, prefix + "data.json");
        bool isOldFormat = FnmmConverter.IsOldZip(zip, prefix, rawDataText);
        if (isOldFormat)
            Console.WriteLine("[FnmmConverter] Old format detected, converting JSONs in-place...");

        string dataText = isOldFormat ? FnmmConverter.ConvertData(rawDataText) : rawDataText;
        level.Data = ParseKeep<FnmmData>(level, "data.json", dataText);

        string? sceneText = TryReadZipText(zip, prefix + "scene.json");
        if (isOldFormat && sceneText != null)
            sceneText = FnmmConverter.ConvertScene(sceneText);

        string? eventsText = isOldFormat
            ? FnmmConverter.ConvertEvents(TryReadZipText(zip, prefix + "evt.json"), rawDataText)
            : TryReadZipText(zip, prefix + "events.json");
        level.Scene  = sceneText  != null ? ParseKeep<FnmmScene> (level, "scene.json",  sceneText)  : new FnmmScene();
        level.Events = eventsText != null ? ParseKeep<FnmmEvents>(level, "events.json", eventsText) : new FnmmEvents();

        // Detect if cameras use nested position format {position: {x, y}, scale}
        if (sceneText != null)
            DetectNestedCameraFormat(level.Scene, sceneText);

        progressCallback?.Invoke(0.35f, "Parsing level data...");
        
        string? metaText = TryReadZipText(zip, prefix + "meta.json");
        if (metaText != null)
        {
            level.Meta = ParseKeep<FnmmMeta>(level, "meta.json", metaText);
            if (!string.IsNullOrEmpty(level.Meta.Name))
                level.LevelName = level.Meta.Name;
        }

        // ── Music ────────────────────────────────────────────────────────────
        progressCallback?.Invoke(0.45f, "Loading audio...");
        level.MusicData = TryReadZipBytes(zip, prefix + "music.ogg");

        if (chartOnly)
        {
            // Chart-only mode: keep only orientation (Landscape) + chart + audio; skip all sprites, loose PNGs & visual events.
            level.Scene.Objects.Clear();
            level.Scene.Icons.Clear();
            level.Events = new FnmmEvents();
            progressCallback?.Invoke(1.0f, "Complete!");
            return level;
        }

        // ── Loose root PNGs ──────────────────────────────────────────────────
        progressCallback?.Invoke(0.55f, "Loading textures...");
        foreach (var entry in zip.Entries)
        {
            string rel = entry.FullName.Replace('\\', '/');
            if (!string.IsNullOrEmpty(prefix) && rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                rel = rel[prefix.Length..];
            if (!rel.Contains('/') && rel.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                string key = Path.GetFileNameWithoutExtension(rel);
                level.LooseImages[key] = ReadZipEntryBytes(entry);
            }
        }

        // ── Sprites ──────────────────────────────────────────────────────────
        progressCallback?.Invoke(0.65f, "Loading textures...");
        string spritesPrefix = prefix + "sprites/";
        var spriteEntries = zip.Entries
            .Select(e => (Entry: e, NormName: e.FullName.Replace('\\', '/')))
            .Where(x => x.NormName.StartsWith(spritesPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        // .FML levels (provisional, see FmlSprites): one manifest + atlas pages directly in sprites/.
        // The two formats never share a level, so a manifest replaces the per-sprite folders.
        var rootSpriteFiles = spriteEntries
            .Select(x => x.NormName[spritesPrefix.Length..])
            .Where(r => r.Length > 0 && !r.Contains('/'))
            .ToList();
        var fml = FmlSprites.Load(rootSpriteFiles, name => TryReadZipBytes(zip, spritesPrefix + name));
        if (fml != null)
        {
            // Kept as an atlas: the renderer draws from the pages, strips are only built on demand.
            foreach (var (name, sprite) in fml.CreateSpriteEntries())
                level.Sprites[name] = sprite;
            level.Fml = fml;
            progressCallback?.Invoke(0.95f, "Finalizing...");
            foreach (var obj in level.Scene.Objects)
                obj.SaveInitialState();
            progressCallback?.Invoke(1.0f, "Complete!");
            return level;
        }

        var spriteNames = spriteEntries
            .Select(x =>
            {
                string rel = x.NormName[spritesPrefix.Length..];
                int slash = rel.IndexOf('/');
                return slash >= 0 ? rel[..slash] : null;
            })
            .Where(n => n != null)
            .Distinct()
            .ToList();

        int spriteCount = 0;
        int totalSprites = spriteNames.Count;
        foreach (var sprName in spriteNames)
        {
            // Report progress while loading sprites (65% to 90%)
            float spriteProgress = 0.65f + (spriteCount / (float)Math.Max(1, totalSprites)) * 0.25f;
            progressCallback?.Invoke(spriteProgress, "Loading textures...");
            spriteCount++;
            
            string sprPrefix = spritesPrefix + sprName + "/";
            string? jsonText = TryReadZipText(zip, sprPrefix + "sprite.json");
            if (jsonText == null) continue;
            if (isOldFormat)
                jsonText = FnmmConverter.FixSpriteJson(jsonText);

            var def = ParseKeep<FnmmSprite>(level, $"sprites/{sprName}/sprite.json", jsonText);

            // Map frames by numeric filename to preserve index alignment
            // (missing files leave a gap filled with empty bytes → dummy texture)
            var pngEntries = spriteEntries
                .Where(x => x.NormName.StartsWith(sprPrefix, StringComparison.OrdinalIgnoreCase) &&
                            x.NormName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                .Select(x => (idx: int.TryParse(Path.GetFileNameWithoutExtension(x.NormName), out int i) ? i : -1, entry: x.Entry))
                .Where(x => x.idx >= 0)
                .OrderBy(x => x.idx)
                .ToList();

            int maxIdx = pngEntries.Count > 0 ? pngEntries.Max(x => x.idx) : -1;
            var frames = new List<byte[]>();
            for (int fi = 0; fi <= maxIdx; fi++)
            {
                var match = pngEntries.FirstOrDefault(x => x.idx == fi);
                frames.Add(match.entry != null
                    ? ReadZipEntryBytes(match.entry)
                    : Array.Empty<byte>());
            }

            level.Sprites[sprName!] = (def, frames);
        }

        // Save initial state of all scene objects so they can be reset on restart
        progressCallback?.Invoke(0.95f, "Finalizing...");
        foreach (var obj in level.Scene.Objects)
            obj.SaveInitialState();

        progressCallback?.Invoke(1.0f, "Complete!");
        return level;
    }

    // ── Archive extraction loader (RAR / ZIP / nested containers) ──────────

    private static FnmmLevel LoadFromRar(string path, Action<float, string>? progressCallback = null, bool chartOnly = false)
    {
        progressCallback?.Invoke(0.15f, "Extracting archive...");
        string tmp = Path.Combine(Path.GetTempPath(), "fnmm_" + Path.GetRandomFileName());
        Directory.CreateDirectory(tmp);

        try
        {
            ExtractRar(path, tmp);
            progressCallback?.Invoke(0.3f, "Parsing level data...");
            string? levelDir = FindLevelDir(tmp);
            if (levelDir != null)
            {
                FnmmConverter.ConvertDirectoryIfNeeded(levelDir);
                return LoadFromDirectory(levelDir, Path.GetFileNameWithoutExtension(path), progressCallback, chartOnly);
            }

            // Check if the archive contains an inner .fnmm / .zip / .rar level package
            var innerArchive = Directory.EnumerateFiles(tmp, "*.*", SearchOption.AllDirectories)
                .FirstOrDefault(FreeplayMenu.IsSupportedLevelFile);
            if (innerArchive != null)
            {
                var loaded = Load(innerArchive, progressCallback, chartOnly);
                if (string.IsNullOrEmpty(loaded.Meta.Name))
                    loaded.LevelName = Path.GetFileNameWithoutExtension(path);
                return loaded;
            }

            throw new Exception("No data.json or .FNMM level found in archive.");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static FnmmLevel LoadFromDirectory(string dir, string fallbackName, Action<float, string>? progressCallback = null, bool chartOnly = false)
    {
        var level = new FnmmLevel { LevelName = fallbackName };

        // Every name is matched in any case: Android / Linux file systems are case-sensitive and
        // levels made on Windows can have "Data.json", "Music.ogg", "Sprites/", "0.PNG"...
        level.Data  = ParseKeep<FnmmData>(level, "data.json", File.ReadAllText(CaseInsensitivePaths.Find(dir, "data.json")));

        string scenePath  = CaseInsensitivePaths.Find(dir, "scene.json");
        string eventsPath = CaseInsensitivePaths.Find(dir, "events.json");
        level.Scene  = File.Exists(scenePath)  ? ParseKeep<FnmmScene> (level, "scene.json",  File.ReadAllText(scenePath))  : new FnmmScene();
        level.Events = File.Exists(eventsPath) ? ParseKeep<FnmmEvents>(level, "events.json", File.ReadAllText(eventsPath)) : new FnmmEvents();

        // Detect if cameras use nested position format {position: {x, y}, scale}
        if (File.Exists(scenePath))
            DetectNestedCameraFormat(level.Scene, File.ReadAllText(scenePath));

        string metaPath = CaseInsensitivePaths.Find(dir, "meta.json");
        if (File.Exists(metaPath))
        {
            level.Meta = ParseKeep<FnmmMeta>(level, "meta.json", File.ReadAllText(metaPath));
            if (!string.IsNullOrEmpty(level.Meta.Name))
                level.LevelName = level.Meta.Name;
        }

        string musicPath = CaseInsensitivePaths.Find(dir, "music.ogg");
        if (File.Exists(musicPath))
            level.MusicData = File.ReadAllBytes(musicPath);

        if (chartOnly)
        {
            level.Scene.Objects.Clear();
            level.Scene.Icons.Clear();
            level.Events = new FnmmEvents();
            return level;
        }

        // Loose PNGs
        foreach (var f in CaseInsensitivePaths.FilesWithExtension(dir, ".png"))
            level.LooseImages[Path.GetFileNameWithoutExtension(f)] = File.ReadAllBytes(f);

        // Sprites
        string spritesDir = CaseInsensitivePaths.FindDir(dir, "sprites");
        var fml = Directory.Exists(spritesDir) ? OpenFmlSprites(spritesDir, keepPages: true) : null;
        if (fml != null)
        {
            foreach (var (name, sprite) in fml.CreateSpriteEntries())
                level.Sprites[name] = sprite;
            level.Fml = fml;
        }
        else if (Directory.Exists(spritesDir))
        {
            foreach (var sprDir in Directory.EnumerateDirectories(spritesDir))
            {
                string sprName = Path.GetFileName(sprDir);
                string sprJson = CaseInsensitivePaths.Find(sprDir, "sprite.json");
                if (!File.Exists(sprJson)) continue;

                var def = ParseKeep<FnmmSprite>(level, $"sprites/{sprName}/sprite.json", File.ReadAllText(sprJson));

                // Map frames by their numeric filename so missing files leave gaps
                // (e.g. if 0.png is missing, index 0 = empty, 1.png → index 1, etc.)
                var pngFiles = CaseInsensitivePaths.FilesWithExtension(sprDir, ".png")
                    .Select(f => (idx: int.TryParse(Path.GetFileNameWithoutExtension(f), out int i) ? i : -1, path: f))
                    .Where(x => x.idx >= 0)
                    .OrderBy(x => x.idx)
                    .ToList();

                int maxIdx = pngFiles.Count > 0 ? pngFiles.Max(x => x.idx) : -1;
                var frames = new List<byte[]>();
                for (int fi = 0; fi <= maxIdx; fi++)
                {
                    var match = pngFiles.FirstOrDefault(x => x.idx == fi);
                    frames.Add(match.path != null
                        ? File.ReadAllBytes(match.path)
                        : Array.Empty<byte>());  // empty = missing frame → dummy texture
                }

                level.Sprites[sprName] = (def, frames);
            }
        }

        // Save initial state of all scene objects so they can be reset on restart
        foreach (var obj in level.Scene.Objects)
            obj.SaveInitialState();

        return level;
    }

    /// <summary>The .FML sprites manifest of an unpacked level's sprites/ folder, or null (current format).</summary>
    private static FmlSprites? OpenFmlSprites(string spritesDir, bool keepPages = false)
    {
        var files = Directory.EnumerateFiles(spritesDir).Select(Path.GetFileName).OfType<string>().ToList();
        Func<string, byte[]?> read = name =>
        {
            string? f = CaseInsensitivePaths.ResolveFile(spritesDir, name.Split('/', StringSplitOptions.RemoveEmptyEntries));
            return f != null ? File.ReadAllBytes(f) : null;
        };
        return keepPages ? FmlSprites.Load(files, read) : FmlSprites.TryOpen(files, read);
    }

    // ── RAR extraction ──────────────────────────────────────────────────────

    private static void ExtractRar(string rarPath, string outDir)
    {
        // Use SharpCompress — no external tools needed
        string rootFull = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
        using var archive = ArchiveFactory.OpenArchive(rarPath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key)) continue;
            string rel = entry.Key.Replace('\\', '/').TrimStart('/');
            string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine($"[FnmmLoader] Skipping unsafe RAR entry: {entry.Key}");
                continue;
            }
            string? dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            entry.WriteToFile(destPath, new ExtractionOptions { Overwrite = true });
        }
    }

    private static string? FindLevelDir(string root)
    {
        foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            if (string.Equals(Path.GetFileName(f), "data.json", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(f);
        return null;
    }

    // ── ZIP helpers ─────────────────────────────────────────────────────────

    private static ZipArchiveEntry? GetZipEntry(ZipArchive zip, string entryName)
    {
        var entry = zip.GetEntry(entryName);
        if (entry != null) return entry;
        string norm = entryName.Replace('\\', '/');
        return zip.GetEntry(norm)
            ?? zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(norm, StringComparison.OrdinalIgnoreCase));
    }

    private static byte[] ReadZipEntryBytes(ZipArchiveEntry entry)
    {
        using var s = entry.Open();
        if (entry.Length > 0 && entry.Length <= int.MaxValue)
        {
            // Read directly into an exact-sized buffer to avoid 2x LOH peak (MemoryStream + ToArray) on 32-bit Android
            int expected = (int)entry.Length;
            var exact = new byte[expected];
            int total = 0;
            while (total < expected)
            {
                int n = s.Read(exact, total, expected - total);
                if (n <= 0) break;
                total += n;
            }
            if (total == expected)
                return exact;
            var trimmed = new byte[total];
            Buffer.BlockCopy(exact, 0, trimmed, 0, total);
            return trimmed;
        }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    private static string ReadZipText(ZipArchive zip, string entryName)
    {
        var entry = GetZipEntry(zip, entryName)
            ?? throw new Exception($"Entry not found in archive: {entryName}");
        using var sr = new StreamReader(entry.Open());
        return sr.ReadToEnd();
    }

    private static string? TryReadZipText(ZipArchive zip, string entryName)
    {
        var entry = GetZipEntry(zip, entryName);
        if (entry == null) return null;
        using var sr = new StreamReader(entry.Open());
        return sr.ReadToEnd();
    }

    private static byte[] ReadZipBytes(ZipArchive zip, string entryName)
    {
        var entry = GetZipEntry(zip, entryName)
            ?? throw new Exception($"Entry not found: {entryName}");
        return ReadZipEntryBytes(entry);
    }

    private static byte[]? TryReadZipBytes(ZipArchive zip, string entryName)
    {
        var entry = GetZipEntry(zip, entryName);
        if (entry == null) return null;
        return ReadZipEntryBytes(entry);
    }

    // ── JSON helper ─────────────────────────────────────────────────────────

    private static T ParseJson<T>(string json)
        => JsonSerializer.Deserialize<T>(NormalizeJson(json), _json)
           ?? throw new Exception($"Failed to deserialize {typeof(T).Name}");

    /// <summary>ParseJson that also records the file's text in level.SourceJson (see FnmmSaver).</summary>
    private static T ParseKeep<T>(FnmmLevel level, string key, string json)
    {
        string normalized = NormalizeJson(json);
        level.SourceJson[key] = normalized;
        return JsonSerializer.Deserialize<T>(normalized, _json)
               ?? throw new Exception($"Failed to deserialize {typeof(T).Name}");
    }

    /// <summary>
    /// Normalize known key variants before deserialization.
    /// "strumLines" → "strumlines" so the single property picks it up.
    /// </summary>
    private static string NormalizeJson(string json)
        => json
            .Replace("\"strumLines\"", "\"strumlines\"")
            .Replace("\"StrumLines\"", "\"strumlines\"")
            .Replace("\"Strumlines\"", "\"strumlines\"")
            .Replace("\"STRUMLINES\"", "\"strumlines\"");

    /// <summary>
    /// Detects if cameras use nested position format {position: {x, y}, scale}
    /// and marks the UsesNestedPositionFormat flag for each camera.
    /// Also manually extracts position.x and position.y for nested format cameras.
    /// This is needed to distinguish between legacy format {x, y, scale} and new format.
    /// </summary>
    private static void DetectNestedCameraFormat(FnmmScene scene, string sceneJson)
    {
        try
        {
            Console.WriteLine($"[FnmmLoader] ========================================");
            Console.WriteLine($"[FnmmLoader] Detecting camera format for {scene.Cameras.Count} cameras");
            
            // After JSON deserialization, check if cameras have NestedPosition populated
            for (int i = 0; i < scene.Cameras.Count; i++)
            {
                var cam = scene.Cameras[i];
                
                if (cam.NestedPosition != null)
                {
                    // Nested format detected - copy position from NestedPosition
                    cam.X = cam.NestedPosition.X;
                    cam.Y = cam.NestedPosition.Y;
                    cam.UsesNestedPositionFormat = true;
                    
                    Console.WriteLine($"[FnmmLoader] Camera {i}: NESTED format");
                    Console.WriteLine($"              Position: ({cam.X:F1}, {cam.Y:F1})");
                    Console.WriteLine($"              Scale: {cam.Scale:F3}");
                }
                else
                {
                    // Legacy format - X and Y are already set directly
                    cam.UsesNestedPositionFormat = false;
                    Console.WriteLine($"[FnmmLoader] Camera {i}: LEGACY format");
                    Console.WriteLine($"              Position: ({cam.X:F1}, {cam.Y:F1})");
                    Console.WriteLine($"              Scale: {cam.Scale:F3}");
                }
            }
            
            Console.WriteLine($"[FnmmLoader] ========================================");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FnmmLoader] Warning: Could not detect camera format: {ex.Message}");
        }
    }
}
