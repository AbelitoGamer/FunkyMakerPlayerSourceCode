#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Official Friday Night Funkin' (V-Slice) note style loader (FunkinCrew/Funkin, branch main, read 2026-12-21:
/// play/notes/notestyle/NoteStyle.hx, data/notestyle/NoteStyleData.hx, play/notes/SustainTrail.hx,
/// play/notes/NoteHoldCover.hx, play/notes/StrumlineNote.hx, play/notes/Strumline.hx).
///
/// Supports both:
/// 1. V-Slice NoteStyle JSON (<c>funkin.json</c>, <c>pixel.json</c>, or any <c>*.json</c> in root,
///    <c>data/notestyles/</c>, or <c>preload/data/notestyles/</c> with <c>assets.note</c> /
///    <c>assets.noteStrumline</c> / <c>assets.holdNote</c>): resolves library-prefixed paths like
///    <c>shared:notes</c> or <c>week6:weeb/pixelUI/arrows-pixels</c> across both full V-Slice folder trees
///    and flat skin folders, loads scales, <c>isPixel</c>, offsets, frame rates, <c>frameIndices</c>,
///    8-column <c>holdNote</c> sheets, and animated <c>holdNoteCover</c> (<c>start</c>/<c>hold</c>/<c>end</c>).
/// 2. Bare V-Slice multi-file folders without a JSON (e.g. <c>notes.png/.xml</c> + <c>noteStrumline.png/.xml</c>
///    + <c>NOTE_hold_assets.png</c> + optional <c>holdCover*.png/.xml</c>, or <c>arrows-pixels.png/.xml</c>
///    + <c>arrowEndsNew.png</c>).
/// </summary>
public static class VSliceNoteSkin
{
    private static readonly string[] DirsLower = { "left", "down", "up", "right" };
    private static readonly string[] DirsCap = { "Left", "Down", "Up", "Right" };
    private static readonly string[] CoverColors = { "Purple", "Blue", "Green", "Red" };

    private static readonly string[] JsonSearchDirs =
    {
        "", "data/notestyles", "preload/data/notestyles", "Assets/data/notestyles"
    };

    private static readonly HashSet<string> NonVSliceJsonNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "skin.json", "config.json", "psych.json", "splash.json", "meta.json", "data.json", "scene.json"
    };

    /// <summary>
    /// Fast check used by <see cref="NoteStyle.GetAvailableStyles"/> and <see cref="NoteStyleImporter"/>.
    /// True when the folder contains a V-Slice NoteStyle JSON or the bare V-Slice multi-atlas layout
    /// (<c>notes.png/.xml</c> + <c>noteStrumline.png/.xml</c>, or <c>arrows-pixels.png/.xml</c>).
    /// </summary>
    public static bool IsVSliceFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return false;
        if (FindVSliceJson(folderPath) != null) return true;
        if (HasBareVSliceLayout(folderPath)) return true;
        return false;
    }

    /// <summary>
    /// Attempts to load a V-Slice note style from <paramref name="folderPath"/>.
    /// Returns null if the folder is not a V-Slice skin.
    /// </summary>
    public static NoteStyle? TryLoad(string folderPath, GraphicsDevice gd)
    {
        if (!Directory.Exists(folderPath)) return null;

        string? jsonPath = FindVSliceJson(folderPath);
        bool bareVSlice = jsonPath == null && HasBareVSliceLayout(folderPath);
        if (jsonPath == null && !bareVSlice) return null;

        var atlasCache = new Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)>(StringComparer.OrdinalIgnoreCase);

        try
        {
            return jsonPath != null
                ? LoadFromVSliceJson(folderPath, jsonPath, atlasCache, gd)
                : LoadBareVSlice(folderPath, atlasCache, gd);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[VSlice] Failed to load {folderPath}: {ex.Message}");
            return null;
        }
    }

    // ── JSON-driven V-Slice loader (NoteStyle.hx) ────────────────────────────

    private static NoteStyle? LoadFromVSliceJson(
        string folderPath,
        string jsonPath,
        Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)> atlasCache,
        GraphicsDevice gd)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("assets", out var assets) ||
            assets.ValueKind != JsonValueKind.Object)
            return null;

        var style = new NoteStyle
        {
            IsVSlice = true,
            NoteScale = 0.7f,
            ReceptorScale = 0.7f,
            ColorizeByLane = false,
            StateFps = { [0] = 24f, [1] = 24f, [2] = 24f, [3] = 24f },
        };

        // 1. Notes (assets.note)
        TextureAtlas? noteAtlas = null;
        if (assets.TryGetProperty("note", out var noteEl) && noteEl.ValueKind == JsonValueKind.Object)
        {
            if (TryGetFloat(noteEl, "scale", out float ns) && ns > 0f)
                style.NoteScale = ns;
            if (TryGetBool(noteEl, "isPixel", out bool np) && np)
                style.IsPixel = true;
            if (TryGetFloat(noteEl, "alpha", out float na))
                style.NoteAlpha = Math.Clamp(na, 0f, 1f);

            string? rawPath = TryGetString(noteEl, "assetPath");
            noteAtlas = LoadSparrowAsset(folderPath, rawPath, new[] { "notes", "arrows-pixels", "fmm" }, atlasCache, gd);
            if (noteAtlas != null)
            {
                noteEl.TryGetProperty("data", out var noteData);
                for (int lane = 0; lane < 4; lane++)
                {
                    JsonElement? dirAnim = TryGetObject(noteData, DirsLower[lane]);
                    var frames = LoadAnimFrames(noteAtlas, dirAnim, out _,
                        $"note{DirsCap[lane]}0", $"note{DirsCap[lane]}");
                    if (frames.Count > 0)
                        style.NoteFrames[lane, 0] = frames[0];
                }
            }
        }
        else
        {
            // Fallback when JSON only overrides a subset (e.g. holdNote or strumline)
            noteAtlas = LoadSparrowAsset(folderPath, null, new[] { "notes", "arrows-pixels", "fmm" }, atlasCache, gd);
            if (noteAtlas != null)
            {
                for (int lane = 0; lane < 4; lane++)
                {
                    var frames = LoadAnimFrames(noteAtlas, null, out _,
                        $"note{DirsCap[lane]}0", $"note{DirsCap[lane]}");
                    if (frames.Count > 0) style.NoteFrames[lane, 0] = frames[0];
                }
            }
        }

        // 2. Strumline receptors (assets.noteStrumline)
        TextureAtlas? strumAtlas = null;
        if (assets.TryGetProperty("noteStrumline", out var strumEl) && strumEl.ValueKind == JsonValueKind.Object)
        {
            if (TryGetFloat(strumEl, "scale", out float rs) && rs > 0f)
                style.ReceptorScale = rs;
            else
                style.ReceptorScale = style.NoteScale;

            if (TryGetBool(strumEl, "isPixel", out bool sp) && sp)
                style.IsPixel = true;
            if (TryGetFloat(strumEl, "alpha", out float sa))
                style.StrumAlpha = Math.Clamp(sa, 0f, 1f);

            string? rawPath = TryGetString(strumEl, "assetPath");
            strumAtlas = LoadSparrowAsset(folderPath, rawPath, new[] { "noteStrumline", "arrows-pixels", "notefmm" }, atlasCache, gd)
                         ?? noteAtlas;
            if (strumAtlas != null)
            {
                strumEl.TryGetProperty("data", out var strumData);
                string[] stateSuffixes = { "Static", "Press", "Confirm", "ConfirmHold" };
                for (int lane = 0; lane < 4; lane++)
                {
                    string d = DirsLower[lane];
                    string dc = DirsCap[lane];
                    for (int state = 0; state < 4; state++)
                    {
                        JsonElement? animEl = TryGetObject(strumData, d + stateSuffixes[state]);
                        string[] fallbacks = state switch
                        {
                            0 => new[] { $"static{dc}0", $"static{dc}" },
                            1 => new[] { $"press{dc}0", $"pressed{dc}0", $"press{dc}", $"pressed{dc}" },
                            2 => new[] { $"confirm{dc}0", $"confirm{dc}" },
                            _ => new[] { $"confirmHold{dc}0", $"confirmHold{dc}", $"confirm{dc}0", $"confirm{dc}" },
                        };
                        var frames = LoadAnimFrames(strumAtlas, animEl, out float? fps, fallbacks);
                        if (frames.Count > 0)
                            style.ReceptorFrames[lane, state] = frames;
                        if (fps.HasValue && fps.Value > 0f)
                            style.StateFps[state] = fps.Value;
                    }
                }
            }
        }
        else
        {
            style.ReceptorScale = style.NoteScale;
            strumAtlas = LoadSparrowAsset(folderPath, null, new[] { "noteStrumline", "arrows-pixels", "notefmm" }, atlasCache, gd)
                         ?? noteAtlas;
            if (strumAtlas != null)
                LoadDefaultVSliceReceptors(strumAtlas, style);
        }

        FillReceptorFallbacks(style);

        // Must have at least one note frame loaded to be usable
        if (!Enumerable.Range(0, 4).Any(l => style.NoteFrames[l, 0] != null))
            return null;

        // 3. Hold notes 8-column sheet (assets.holdNote)
        if (assets.TryGetProperty("holdNote", out var holdEl) && holdEl.ValueKind == JsonValueKind.Object)
        {
            if (TryGetFloat(holdEl, "scale", out float hs) && hs > 0f)
                style.HoldScale = hs;
            if (TryGetBool(holdEl, "isPixel", out bool hp))
                style.IsHoldPixel = hp;
            if (TryReadOffset(holdEl, "offsets", out var hoff))
                style.HoldOffset = hoff;

            string? rawHold = TryGetString(holdEl, "assetPath");
            style.HoldTexture = LoadHoldTexture(folderPath, rawHold, gd);
        }
        else
        {
            style.HoldTexture = LoadHoldTexture(folderPath, null, gd);
        }
        style.HoldScale ??= style.NoteScale;
        style.IsHoldPixel ??= style.IsPixel;

        // 4. Animated Hold Note Covers (assets.holdNoteCover)
        if (assets.TryGetProperty("holdNoteCover", out var coverEl) && coverEl.ValueKind == JsonValueKind.Object)
            LoadHoldNoteCoversFromJson(folderPath, coverEl, atlasCache, style, gd);
        else
            LoadDefaultHoldNoteCovers(folderPath, atlasCache, style, gd);

        // 5. Optional skin.json overrides, X/O variants, and miss sounds
        ApplySkinJsonOverrides(folderPath, style);
        NoteStyle.LoadVariantAtlases(folderPath, gd, style);
        style.LoadMissSounds(folderPath);

        string styleTitle = TryGetString(root, "name") ?? Path.GetFileNameWithoutExtension(jsonPath);
        Console.WriteLine($"[VSlice] Loaded '{styleTitle}' from {Path.GetFileName(jsonPath)} " +
                          $"(pixel={style.IsPixel}, noteScale={style.NoteScale:0.##}, holdScale={style.HoldScale:0.##}, " +
                          $"holdTex={style.HoldTexture != null}, holdCovers={style.HasHoldCovers})");
        return style;
    }

    // ── Bare V-Slice folder loader (no JSON, e.g. notes.png + noteStrumline.png + NOTE_hold_assets.png) ──

    private static NoteStyle? LoadBareVSlice(
        string folderPath,
        Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)> atlasCache,
        GraphicsDevice gd)
    {
        bool isPixelSheet = ResolveAsset(folderPath, "arrows-pixels", ".png") is { } ap &&
                            CaseInsensitivePaths.Sibling(ap, ".xml") != null &&
                            ResolveAsset(folderPath, "notes", ".png") == null;

        var style = new NoteStyle
        {
            IsVSlice = true,
            IsPixel = isPixelSheet,
            NoteScale = isPixelSheet ? 6f : 0.7f,
            ReceptorScale = isPixelSheet ? 6f : 0.7f,
            HoldScale = isPixelSheet ? 6f : 0.7f,
            IsHoldPixel = isPixelSheet,
            ColorizeByLane = false,
            StateFps = { [0] = 24f, [1] = 24f, [2] = 24f, [3] = 24f },
        };

        var noteAtlas = LoadSparrowAsset(folderPath, null,
            isPixelSheet ? new[] { "arrows-pixels" } : new[] { "notes", "fmm" }, atlasCache, gd);
        if (noteAtlas == null) return null;

        for (int lane = 0; lane < 4; lane++)
        {
            var frames = LoadAnimFrames(noteAtlas, null, out _,
                $"note{DirsCap[lane]}0", $"note{DirsCap[lane]}");
            if (frames.Count > 0) style.NoteFrames[lane, 0] = frames[0];
        }
        if (!Enumerable.Range(0, 4).Any(l => style.NoteFrames[l, 0] != null))
            return null;

        var strumAtlas = isPixelSheet
            ? noteAtlas
            : (LoadSparrowAsset(folderPath, null, new[] { "noteStrumline", "notefmm" }, atlasCache, gd) ?? noteAtlas);
        LoadDefaultVSliceReceptors(strumAtlas, style);
        FillReceptorFallbacks(style);

        style.HoldTexture = LoadHoldTexture(folderPath, isPixelSheet ? "arrowEndsNew" : "NOTE_hold_assets", gd);
        LoadDefaultHoldNoteCovers(folderPath, atlasCache, style, gd);

        ApplySkinJsonOverrides(folderPath, style);
        NoteStyle.LoadVariantAtlases(folderPath, gd, style);
        style.LoadMissSounds(folderPath);

        Console.WriteLine($"[VSlice] Loaded bare layout from {Path.GetFileName(folderPath)} " +
                          $"(pixel={style.IsPixel}, holdTex={style.HoldTexture != null}, holdCovers={style.HasHoldCovers})");
        return style;
    }

    // ── Hold Note Covers (NoteHoldCover.hx + NoteStyle.hx L975-1155) ─────────

    private static void LoadHoldNoteCoversFromJson(
        string folderPath,
        JsonElement coverEl,
        Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)> atlasCache,
        NoteStyle style,
        GraphicsDevice gd)
    {
        if (!coverEl.TryGetProperty("data", out var coverData) || coverData.ValueKind != JsonValueKind.Object)
            return;

        if (TryGetBool(coverData, "enabled", out bool enabled) && !enabled)
            return;

        style.HoldCoverScale = TryGetFloat(coverEl, "scale", out float cs) && cs > 0f ? cs : 1f;
        style.HoldCoverIsPixel = TryGetBool(coverEl, "isPixel", out bool cp) ? cp : style.IsPixel;
        string? rootAssetPath = TryGetString(coverEl, "assetPath");

        for (int lane = 0; lane < 4; lane++)
        {
            if (!coverData.TryGetProperty(DirsLower[lane], out var dirEl) || dirEl.ValueKind != JsonValueKind.Object)
                continue;

            string? dirAssetPath = TryGetString(dirEl, "assetPath");
            string? effectivePath = !string.IsNullOrWhiteSpace(dirAssetPath) ? dirAssetPath : rootAssetPath;
            if (string.IsNullOrWhiteSpace(effectivePath)) continue;

            var atlas = LoadSparrowAsset(folderPath, effectivePath, Array.Empty<string>(), atlasCache, gd);
            if (atlas == null) continue;

            string col = CoverColors[lane];
            var start = LoadAnimFrames(atlas, TryGetObject(dirEl, "start"), out float? startFps, $"holdCoverStart{col}");
            var loop = LoadAnimFrames(atlas, TryGetObject(dirEl, "hold"), out float? loopFps, $"holdCover{col}");
            var end = LoadAnimFrames(atlas, TryGetObject(dirEl, "end"), out float? endFps, $"holdCoverEnd{col}");

            AssignHoldCoverLane(style, lane, start, loop, end, loopFps ?? startFps ?? endFps);
        }
    }

    private static void LoadDefaultHoldNoteCovers(
        string folderPath,
        Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)> atlasCache,
        NoteStyle style,
        GraphicsDevice gd)
    {
        if (style.IsPixel)
        {
            var pixCover = LoadSparrowAsset(folderPath, "pixelNoteHoldCover", Array.Empty<string>(), atlasCache, gd);
            if (pixCover != null)
            {
                style.HoldCoverScale = style.NoteScale;
                style.HoldCoverIsPixel = true;
                var start = LoadAnimFrames(pixCover, null, out _, "loop0000");
                var loop = LoadAnimFrames(pixCover, null, out _, "loop");
                var end = LoadAnimFrames(pixCover, null, out _, "explode");
                for (int lane = 0; lane < 4; lane++)
                    AssignHoldCoverLane(style, lane, start, loop, end, null);
                return;
            }
        }

        style.HoldCoverScale = 1f;
        style.HoldCoverIsPixel = style.IsPixel;
        for (int lane = 0; lane < 4; lane++)
        {
            string col = CoverColors[lane];
            var atlas = LoadSparrowAsset(folderPath, $"holdCover{col}", Array.Empty<string>(), atlasCache, gd);
            if (atlas == null) continue;
            var start = LoadAnimFrames(atlas, null, out _, $"holdCoverStart{col}");
            var loop = LoadAnimFrames(atlas, null, out _, $"holdCover{col}");
            var end = LoadAnimFrames(atlas, null, out _, $"holdCoverEnd{col}");
            AssignHoldCoverLane(style, lane, start, loop, end, null);
        }
    }

    private static void AssignHoldCoverLane(
        NoteStyle style,
        int lane,
        List<AtlasFrame> start,
        List<AtlasFrame> loop,
        List<AtlasFrame> end,
        float? fps)
    {
        if (start.Count > 0)
        {
            style.HoldCoverStartFrames[lane] = start;
            style.HoldCoverStart[lane] = start[0];
        }
        if (loop.Count > 0)
        {
            style.HoldCoverLoopFrames[lane] = loop;
            style.HoldCoverHold[lane] = loop[0];
        }
        if (end.Count > 0)
        {
            style.HoldCoverEndFrames[lane] = end;
            style.HoldCoverEnd[lane] = end[0];
        }
        if (fps.HasValue && fps.Value > 0f)
            style.HoldCoverFps = fps.Value;

        // Compute visual center pivot in Sparrow frame-space from the hold loop (falling back to start/end)
        // so both normal (300x400) and pixel (200x59) hold covers center cleanly on the receptor while
        // preserving exact relative frame offsets across start -> hold -> end animations.
        var pivotSource = loop.Count > 0 ? loop : (start.Count > 0 ? start : end);
        if (pivotSource.Count > 0)
        {
            float sumX = 0f, sumY = 0f;
            foreach (var f in pivotSource)
            {
                sumX += -f.OffsetX + f.Source.Width * 0.5f;
                sumY += -f.OffsetY + f.Source.Height * 0.5f;
            }
            style.HoldCoverPivot[lane] = new Vector2(sumX / pivotSource.Count, sumY / pivotSource.Count);
        }
    }

    // ── Receptor & hold helpers ──────────────────────────────────────────────

    private static void LoadDefaultVSliceReceptors(TextureAtlas strumAtlas, NoteStyle style)
    {
        for (int lane = 0; lane < 4; lane++)
        {
            string dc = DirsCap[lane];
            var stat = LoadAnimFrames(strumAtlas, null, out _, $"static{dc}0", $"static{dc}");
            var press = LoadAnimFrames(strumAtlas, null, out _, $"press{dc}0", $"pressed{dc}0", $"press{dc}", $"pressed{dc}");
            var conf = LoadAnimFrames(strumAtlas, null, out _, $"confirm{dc}0", $"confirm{dc}");
            var hold = LoadAnimFrames(strumAtlas, null, out _, $"confirmHold{dc}0", $"confirmHold{dc}");

            if (stat.Count > 0) style.ReceptorFrames[lane, 0] = stat;
            if (press.Count > 0) style.ReceptorFrames[lane, 1] = press;
            if (conf.Count > 0) style.ReceptorFrames[lane, 2] = conf;
            style.ReceptorFrames[lane, 3] = hold.Count > 0 ? hold : style.ReceptorFrames[lane, 2];
        }
    }

    private static void FillReceptorFallbacks(NoteStyle style)
    {
        for (int lane = 0; lane < 4; lane++)
        {
            style.ReceptorFrames[lane, 3] ??= style.ReceptorFrames[lane, 2];
            if (style.ReceptorFrames[lane, 0] == null && style.NoteFrames[lane, 0] is { } nf)
                style.ReceptorFrames[lane, 0] = new List<AtlasFrame> { nf };
        }
    }

    private static Texture2D? LoadHoldTexture(string folderPath, string? rawAssetPath, GraphicsDevice gd)
    {
        string? png = !string.IsNullOrWhiteSpace(rawAssetPath)
            ? ResolveAsset(folderPath, rawAssetPath, ".png")
            : null;

        if (png == null)
        {
            foreach (string cand in new[] { "NOTE_hold_assets", "arrowEndsNew", "NOTE_hold_FMM", "hold" })
            {
                png = ResolveAsset(folderPath, cand, ".png");
                if (png != null) break;
            }
        }

        // Engine fallback (Assets/images/NOTE_hold_FMM.png)
        if (png == null)
        {
#if ANDROID
            string? filesDir = global::Android.App.Application.Context.FilesDir?.AbsolutePath;
            if (!string.IsNullOrEmpty(filesDir))
                png = CaseInsensitivePaths.ResolveFile(Path.Combine(filesDir, "Assets"), "images", "NOTE_hold_FMM.png");
#else
            png = CaseInsensitivePaths.ResolveFile(PlatformPaths.GetAssetsPath(), "images", "NOTE_hold_FMM.png");
#endif
        }

        if (png != null && File.Exists(png))
        {
            using var fs = File.OpenRead(png);
            return Texture2D.FromStream(gd, fs);
        }

#if ANDROID
        try
        {
            using var apkStream = TitleContainer.OpenStream("images/NOTE_hold_FMM.png");
            return Texture2D.FromStream(gd, apkStream);
        }
        catch { }
#endif
        return null;
    }

    private static TextureAtlas? LoadSparrowAsset(
        string folderPath,
        string? rawAssetPath,
        string[] fallbackNames,
        Dictionary<string, (Texture2D Tex, TextureAtlas Atlas)> cache,
        GraphicsDevice gd)
    {
        string? png = !string.IsNullOrWhiteSpace(rawAssetPath)
            ? ResolveAsset(folderPath, rawAssetPath, ".png")
            : null;

        if (png == null)
        {
            foreach (string fb in fallbackNames)
            {
                png = ResolveAsset(folderPath, fb, ".png");
                if (png != null) break;
            }
        }
        if (png == null) return null;

        string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
        if (xml == null || !File.Exists(xml)) return null;

        if (cache.TryGetValue(png, out var existing))
            return existing.Atlas;

        using var fs = File.OpenRead(png);
        var tex = Texture2D.FromStream(gd, fs);
        var atlas = new TextureAtlas(tex, File.ReadAllText(xml));
        cache[png] = (tex, atlas);
        return atlas;
    }

    // ── Animation frame extraction ───────────────────────────────────────────

    private static List<AtlasFrame> LoadAnimFrames(
        TextureAtlas atlas,
        JsonElement? animEl,
        out float? frameRate,
        params string[] fallbackPrefixes)
    {
        frameRate = null;
        string? prefix = null;
        int[]? indices = null;

        if (animEl is { ValueKind: JsonValueKind.Object } obj)
        {
            prefix = TryGetString(obj, "prefix");
            if (TryGetFloat(obj, "frameRate", out float fr) && fr > 0f)
                frameRate = fr;
            if (obj.TryGetProperty("frameIndices", out var fi) && fi.ValueKind == JsonValueKind.Array && fi.GetArrayLength() > 0)
            {
                var list = new List<int>();
                foreach (var v in fi.EnumerateArray())
                    if (v.ValueKind == JsonValueKind.Number) list.Add(v.GetInt32());
                if (list.Count > 0) indices = list.ToArray();
            }
        }

        List<AtlasFrame> raw = new();
        if (!string.IsNullOrEmpty(prefix))
        {
            raw = atlas.GetFrames(prefix);
            if (raw.Count == 0 && prefix.EndsWith("0", StringComparison.Ordinal) && prefix.Length > 1)
                raw = atlas.GetFrames(prefix[..^1]);
        }

        if (raw.Count == 0)
        {
            foreach (string fb in fallbackPrefixes)
            {
                raw = atlas.GetFrames(fb);
                if (raw.Count > 0) break;
            }
        }

        if (raw.Count == 0 || indices == null)
            return raw;

        var selected = new List<AtlasFrame>(indices.Length);
        foreach (int idx in indices)
            if (idx >= 0 && idx < raw.Count) selected.Add(raw[idx]);
        return selected.Count > 0 ? selected : raw;
    }

    // ── Discovery & V-Slice library:path resolution ──────────────────────────

    /// <summary>Finds a V-Slice NoteStyle JSON inside <paramref name="folderPath"/> (root or data/notestyles/).</summary>
    public static string? FindVSliceJson(string folderPath)
    {
        foreach (string sub in JsonSearchDirs)
        {
            string? dir = string.IsNullOrEmpty(sub) ? folderPath : ResolveDir(folderPath, sub);
            if (dir == null) continue;

            var jsons = CaseInsensitivePaths.FilesWithExtension(dir, ".json").ToArray();
            // Prefer funkin.json / pixel.json first if multiple exist
            Array.Sort(jsons, (a, b) =>
            {
                int pa = JsonPriority(Path.GetFileName(a));
                int pb = JsonPriority(Path.GetFileName(b));
                return pa != pb ? pa.CompareTo(pb) : StringComparer.OrdinalIgnoreCase.Compare(a, b);
            });

            foreach (string file in jsons)
            {
                if (NonVSliceJsonNames.Contains(Path.GetFileName(file))) continue;
                if (LooksLikeVSliceNoteStyleJson(file)) return file;
            }
        }
        return null;
    }

    private static int JsonPriority(string fileName)
        => fileName.Equals("funkin.json", StringComparison.OrdinalIgnoreCase) ? 0
         : fileName.Equals("pixel.json", StringComparison.OrdinalIgnoreCase) ? 1 : 2;

    private static bool LooksLikeVSliceNoteStyleJson(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Object)
                return false;
            return assets.TryGetProperty("note", out _)
                || assets.TryGetProperty("noteStrumline", out _)
                || assets.TryGetProperty("holdNote", out _)
                || assets.TryGetProperty("noteSplash", out _);
        }
        catch { return false; }
    }

    private static bool HasBareVSliceLayout(string folderPath)
    {
        string? notesPng = ResolveAsset(folderPath, "notes", ".png");
        string? strumPng = ResolveAsset(folderPath, "noteStrumline", ".png");
        if (notesPng != null && strumPng != null &&
            CaseInsensitivePaths.Sibling(notesPng, ".xml") != null &&
            CaseInsensitivePaths.Sibling(strumPng, ".xml") != null)
            return true;

        string? pixPng = ResolveAsset(folderPath, "arrows-pixels", ".png");
        if (pixPng != null && CaseInsensitivePaths.Sibling(pixPng, ".xml") != null)
            return true;

        return false;
    }

    /// <summary>
    /// Resolves a V-Slice <c>library:subpath</c> or bare asset name (without extension) to a file on disk,
    /// searching both full V-Slice mod layouts (<c>&lt;lib&gt;/images/...</c>) and flat skin folders.
    /// </summary>
    public static string? ResolveAsset(string folderPath, string rawAssetPath, string ext)
    {
        if (string.IsNullOrWhiteSpace(rawAssetPath)) return null;

        string? lib = null;
        string rel = rawAssetPath.Trim().Replace('\\', '/');
        int colon = rel.IndexOf(':');
        if (colon >= 0)
        {
            lib = rel[..colon].Trim();
            rel = rel[(colon + 1)..].TrimStart('/');
        }

        if (rel.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
            rel = rel[..^ext.Length];
        if (string.IsNullOrWhiteSpace(rel)) return null;

        string relFile = rel + ext;
        string stemFile = Path.GetFileName(rel) + ext;

        var candidates = new List<string>(10);
        if (!string.IsNullOrEmpty(lib))
        {
            candidates.Add($"{lib}/images/{relFile}");
            candidates.Add($"{lib}/{relFile}");
            candidates.Add($"{lib}/images/{stemFile}");
        }
        candidates.Add($"images/{relFile}");
        candidates.Add($"shared/images/{relFile}");
        candidates.Add(relFile);
        candidates.Add($"shared/images/{stemFile}");
        candidates.Add($"images/{stemFile}");
        candidates.Add(stemFile);

        foreach (string cand in candidates)
        {
            string? resolved = CaseInsensitivePaths.ResolveRelative(folderPath, cand);
            if (resolved != null && File.Exists(resolved))
                return resolved;
        }
        return null;
    }

    private static string? ResolveDir(string root, string rel)
    {
        string cur = root;
        foreach (string part in rel.Split('/'))
        {
            if (string.IsNullOrEmpty(part)) continue;
            cur = CaseInsensitivePaths.FindDir(cur, part);
            if (!Directory.Exists(cur)) return null;
        }
        return cur;
    }

    // ── Optional skin.json overrides ─────────────────────────────────────────

    private static void ApplySkinJsonOverrides(string folderPath, NoteStyle style)
    {
        string skinJson = CaseInsensitivePaths.Find(folderPath, "skin.json");
        if (!File.Exists(skinJson)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(skinJson));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;

            style.ReadOpacity(root);
            if (TryGetFloat(root, "noteScale", out float ns) && ns > 0f) style.NoteScale = ns;
            if (TryGetFloat(root, "receptorScale", out float rs) && rs > 0f) style.ReceptorScale = rs;
            if (TryGetFloat(root, "holdScale", out float hs) && hs > 0f) style.HoldScale = hs;
            if (TryGetBool(root, "isPixel", out bool ip))
            {
                style.IsPixel = ip;
                style.IsHoldPixel = ip;
            }
            if (root.TryGetProperty("fps", out var fpsArr) && fpsArr.ValueKind == JsonValueKind.Array)
            {
                int i = 0;
                foreach (var v in fpsArr.EnumerateArray())
                {
                    if (i >= 4) break;
                    if (v.ValueKind == JsonValueKind.Number) style.StateFps[i] = Math.Max(1f, v.GetSingle());
                    i++;
                }
            }
            if ((root.TryGetProperty("tintNegative", out var tn) || root.TryGetProperty("tintDamage", out tn)) &&
                FmmNoteSystem.TryReadColor(tn, out var neg))
                style.TintNegative = neg;
            if ((root.TryGetProperty("tintPositive", out var tp) || root.TryGetProperty("tintInstakill", out tp)) &&
                FmmNoteSystem.TryReadColor(tp, out var pos))
                style.TintPositive = pos;
            if (root.TryGetProperty("noteColors", out var nc) && nc.ValueKind == JsonValueKind.Array)
            {
                int ci = 0;
                foreach (var cel in nc.EnumerateArray())
                {
                    if (ci >= 4) break;
                    if (FmmNoteSystem.TryReadColor(cel, out var parsed)) style.CustomNoteColors[ci] = parsed;
                    ci++;
                }
            }
            if (root.TryGetProperty("strumColor", out var sc) && FmmNoteSystem.TryReadColor(sc, out var strumC))
                style.CustomStrumColor = strumC;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[VSlice] skin.json parse error in {folderPath}: {ex.Message}");
        }
    }

    // ── Small JSON helpers ───────────────────────────────────────────────────

    private static JsonElement? TryGetObject(JsonElement parent, string name)
    {
        if (parent.ValueKind == JsonValueKind.Object &&
            parent.TryGetProperty(name, out var child) &&
            child.ValueKind == JsonValueKind.Object)
            return child;
        return null;
    }

    private static string? TryGetString(JsonElement obj, string name)
        => obj.ValueKind == JsonValueKind.Object &&
           obj.TryGetProperty(name, out var v) &&
           v.ValueKind == JsonValueKind.String
            ? v.GetString()
            : null;

    private static bool TryGetFloat(JsonElement obj, string name, out float val)
    {
        val = 0f;
        if (obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(name, out var v) &&
            v.ValueKind == JsonValueKind.Number)
        {
            val = v.GetSingle();
            return true;
        }
        return false;
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool val)
    {
        val = false;
        if (obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var v))
        {
            if (v.ValueKind == JsonValueKind.True) { val = true; return true; }
            if (v.ValueKind == JsonValueKind.False) { val = false; return true; }
        }
        return false;
    }

    private static bool TryReadOffset(JsonElement obj, string name, out Vector2 offset)
    {
        offset = Vector2.Zero;
        if (obj.ValueKind != JsonValueKind.Object ||
            !obj.TryGetProperty(name, out var arr) ||
            arr.ValueKind != JsonValueKind.Array)
            return false;

        float x = 0f, y = 0f;
        int idx = 0;
        foreach (var v in arr.EnumerateArray())
        {
            if (v.ValueKind == JsonValueKind.Number)
            {
                if (idx == 0) x = v.GetSingle();
                else if (idx == 1) y = v.GetSingle();
            }
            idx++;
            if (idx >= 2) break;
        }
        offset = new Vector2(x, y);
        return idx > 0;
    }
}
