using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Psych Engine (0.7 / 1.0) note skin loader (ShadowMario/FNF-PsychEngine, branch main, read 2026-12-21:
/// objects/Note.hx, objects/StrumNote.hx, shaders/RGBPalette.hx, states/PlayState.hx, backend/ClientPrefs.hx).
///
/// Supports both Psych Engine skin layouts:
/// 1. Sparrow atlas (<c>NOTE_assets*.png</c> + <c>.xml</c>, in root, <c>images/</c>, <c>noteSkins/</c>,
///    <c>images/noteSkins/</c>, or <c>shared/images/noteSkins/</c>) — scale 0.7, RGBPalette shader baked per lane
///    on notes, holds, pressed and confirm strums (static strums stay unshaded, per StrumNote.playAnim).
/// 2. Pixel grid (no XML; 4x5 main sheet + 4x2 ENDS sheet: <c>NOTE_assets*.png</c> + <c>NOTE_assets*ENDS*.png</c>,
///    or 0.6.x <c>arrows-pixels.png</c> + <c>arrowEnds.png</c>, in root or <c>pixelUI/</c> / <c>pixelUI/noteSkins/</c>) —
///    daPixelZoom = 6 (normalized for 17 px tiles), PointClamp rendering, 12 fps pressed / 24 fps confirm,
///    and arrowRGBPixel palette when RGB-masked.
///
/// Auto-detects RGB-masked Psych 0.7/1.0 atlases from pixel channels (red/green/blue mask on non-red lanes)
/// so pre-colored Codename skins with the same <c>NOTE_assets.png/.xml</c> names keep using the Codename path.
/// Optional <c>skin.json</c> (or <c>psych.json</c>) overrides: <c>noteSystem</c>/<c>engine</c>="psych",
/// <c>useRGBShader</c>, <c>disableNoteRGB</c>, <c>arrowRGB</c>, <c>arrowRGBPixel</c>, <c>rgbMult</c>,
/// <c>noteScale</c>, <c>receptorScale</c>, opacity, and X/O tints.
/// Also loads Psych <c>HURTNOTE_assets</c> (0.6.x) or bakes Psych's Hurt Note RGB (0x101010 / 0xFF0000 / 0x990022)
/// for negative notes when RGB shading is enabled and no explicit negative atlas / tintNegative override exists.
/// </summary>
public static class PsychNoteSkin
{
    private static readonly string[] Colors = { "purple", "blue", "green", "red" };
    private static readonly string[] Dirs = { "left", "down", "up", "right" };
    private static readonly string[] DirsUpper = { "LEFT", "DOWN", "UP", "RIGHT" };

    /// <summary>ClientPrefs.data.arrowRGB: [lane, r/g/b].</summary>
    public static readonly uint[,] DefaultRgb =
    {
        { 0xC24B99, 0xFFFFFF, 0x3C1F56 },
        { 0x00FFFF, 0xFFFFFF, 0x1542B7 },
        { 0x12FA05, 0xFFFFFF, 0x0A4447 },
        { 0xF9393F, 0xFFFFFF, 0x651038 },
    };

    /// <summary>ClientPrefs.data.arrowRGBPixel: [lane, r/g/b].</summary>
    public static readonly uint[,] DefaultRgbPixel =
    {
        { 0xE276FF, 0xFFF9FF, 0x60008D },
        { 0x3DCAFF, 0xF4FFFF, 0x003060 },
        { 0x71E300, 0xF6FFE6, 0x003100 },
        { 0xFF884E, 0xFFFAF5, 0x6C0000 },
    };

    /// <summary>Note.hx set_noteType('Hurt Note'): r / g / b.</summary>
    private static readonly uint[] HurtRgb = { 0x101010, 0xFF0000, 0x990022 };

    private static readonly string[] SparrowSubDirs =
    {
        "", "noteSkins", "images", "images/noteSkins", "shared/images/noteSkins", "shared/images"
    };

    private static readonly string[] PixelSubDirs =
    {
        "", "pixelUI", "pixelUI/noteSkins", "images/pixelUI", "images/pixelUI/noteSkins",
        "shared/images/pixelUI", "shared/images/pixelUI/noteSkins"
    };

    private sealed class PsychConfig
    {
        public bool ExplicitPsych;
        public bool? UseRgbShader;
        public bool? IsPixelOverride;
        public float RgbMult = 1f;
        public Color[,]? CustomRgb;
        public Color[,]? CustomRgbPixel;
        public bool HasTintNegativeOverride;
        public float? NoteScale;
        public float? ReceptorScale;
        public Color? TintNegative;
        public Color? TintPositive;
        public Color? StrumColor;
        public float? StrumAlpha;
        public float? NoteAlpha;
        public float? HoldAlpha;
        public float[]? Fps;
    }

    /// <summary>
    /// Fast filesystem-only check (no PNG decoding) used by <see cref="NoteStyle.GetAvailableStyles"/>
    /// and <see cref="NoteStyleImporter"/>. Root <c>NOTE_assets.png/.xml</c> folders are already listed
    /// by the standard PNG+XML check; this catches Psych subfolder layouts (<c>noteSkins/</c>, <c>pixelUI/</c>),
    /// no-XML pixel sheets (<c>NOTE_assetsENDS</c> / <c>arrows-pixels</c>), and explicit Psych JSON markers.
    /// </summary>
    public static bool IsPsychFolder(string folderPath)
    {
        if (!Directory.Exists(folderPath)) return false;
        var cfg = ReadConfig(folderPath);
        if (cfg.ExplicitPsych) return true;
        if (FindPixelPair(folderPath) != null) return true;
        if (FindSparrowPairInPsychSubdirs(folderPath) != null) return true;
        return false;
    }

    /// <summary>
    /// Attempts to load a Psych Engine note skin from <paramref name="folderPath"/>.
    /// Returns null if the folder is a regular non-RGB Codename/FNF atlas without Psych markers,
    /// allowing <see cref="NoteStyle.LoadFromFolder"/> to fall through cleanly.
    /// </summary>
    public static NoteStyle? TryLoad(string folderPath, GraphicsDevice gd)
    {
        if (!Directory.Exists(folderPath)) return null;

        var cfg = ReadConfig(folderPath);

        // 1. Pixel grid layout (no XML, 4x5 + 4x2 sheets)
        if (cfg.IsPixelOverride != false)
        {
            var pixel = FindPixelPair(folderPath);
            if (pixel != null)
            {
                var loadedPixel = LoadPixelSkin(folderPath, pixel.Value.MainPng, pixel.Value.EndsPng, cfg, gd);
                if (loadedPixel != null) return loadedPixel;
            }
        }

        // 2. Sparrow atlas layout (Psych subdirs first, then root/images)
        var sparrow = FindSparrowPair(folderPath);
        if (sparrow == null) return null;

        bool fromPsychSubdir = sparrow.Value.FromPsychSubdir;
        bool hasPsychVariantName = IsPsychVariantFileName(Path.GetFileNameWithoutExtension(sparrow.Value.Png));

        Texture2D? tex = null;
        try
        {
            using (var fs = File.OpenRead(sparrow.Value.Png))
                tex = Texture2D.FromStream(gd, fs);

            string xmlText = File.ReadAllText(sparrow.Value.Xml);
            var atlas = new TextureAtlas(tex, xmlText);

            // Extract the 4 scroll note frames to check if this is a Psych RGB-masked atlas
            var noteFrames = new AtlasFrame?[4];
            for (int lane = 0; lane < 4; lane++)
                noteFrames[lane] = FindNoteFrame(atlas, Colors[lane]);

            if (!noteFrames.Any(f => f != null))
            {
                tex.Dispose();
                return null;
            }

            bool detectedRgb = IsRgbMaskNotes(noteFrames);
            bool isPsych = cfg.ExplicitPsych || fromPsychSubdir || hasPsychVariantName || detectedRgb;
            if (!isPsych)
            {
                tex.Dispose();
                return null;
            }

            bool useRgb = cfg.UseRgbShader ?? detectedRgb;
            var style = BuildSparrowStyle(folderPath, sparrow.Value.Png, tex, atlas, noteFrames, cfg, useRgb, gd);
            if (style == null) tex.Dispose();
            return style;
        }
        catch (Exception ex)
        {
            tex?.Dispose();
            Console.Error.WriteLine($"[Psych] Failed to load {folderPath}: {ex.Message}");
            return null;
        }
    }

    // ── Sparrow skin loader ──────────────────────────────────────────────────

    /// <summary>Widest note frame of an XML sheet still read as pixel art (Psych's are 17 px).</summary>
    private const float PixelNoteMaxWidth = 40f;

    private static NoteStyle? BuildSparrowStyle(
        string folderPath,
        string pngPath,
        Texture2D tex,
        TextureAtlas atlas,
        AtlasFrame?[] rawNotes,
        PsychConfig cfg,
        bool useRgb,
        GraphicsDevice gd)
    {
        // Pixel sheet with an XML (17 px frames): daPixelZoom instead of 0.7, like the no-XML grid. Normal notes
        // are ~150 px, so the frame size tells them apart; skin.json "isPixel" forces either.
        float noteW = rawNotes.Where(f => f != null).Max(f => f!.FrameW);
        bool isPixel = cfg.IsPixelOverride ?? noteW <= PixelNoteMaxWidth;
        float defaultScale = isPixel ? 6f * (17f / Math.Max(1f, noteW)) : 0.7f;

        // Note.initializeGlobalRGBShader: non-pixel stages read arrowRGB only (arrowRGBPixel is for pixel stages)
        var palette = isPixel ? BuildPalette(DefaultRgbPixel, cfg.CustomRgbPixel ?? cfg.CustomRgb) : BuildPalette(DefaultRgb, cfg.CustomRgb);
        var bakeCache = new Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D>();

        var style = new NoteStyle
        {
            IsPsychEngine = true,
            IsPixel = isPixel,
            NoteScale = cfg.NoteScale ?? defaultScale,
            ReceptorScale = cfg.ReceptorScale ?? defaultScale,
            ColorizeByLane = false,
            StateFps = { [0] = 24f, [1] = isPixel ? 12f : 24f, [2] = 24f, [3] = 24f }, // StrumNote.hx pixel press = 12
        };

        for (int lane = 0; lane < 4; lane++)
        {
            var note = rawNotes[lane];
            var piece = First(atlas, Colors[lane] + " hold piece");
            // Psych Note.hx L367-368: tries "pruple end hold" first then "<color> hold end" (which overwrites if present)
            var end = First(atlas, Colors[lane] + " hold end")
                   ?? (lane == 0 ? First(atlas, "pruple end hold") : null)
                   ?? First(atlas, Colors[lane] + " end hold");

            style.NoteFrames[lane, 0] = useRgb && note != null ? BakeCached(gd, note, palette, lane, cfg.RgbMult, bakeCache) : note;
            style.HoldPieceFrames[lane] = useRgb && piece != null ? BakeCached(gd, piece, palette, lane, cfg.RgbMult, bakeCache) : piece;
            style.HoldEndFrames[lane] = useRgb && end != null ? BakeCached(gd, end, palette, lane, cfg.RgbMult, bakeCache) : end;
        }

        // Strums (StrumNote.hx L104-131): static is NEVER RGB-shaded; pressed and confirm ARE RGB-shaded
        for (int lane = 0; lane < 4; lane++)
        {
            var stat = Frames(atlas, "arrow" + DirsUpper[lane]);
            var press = Frames(atlas, Dirs[lane] + " press");
            var conf = Frames(atlas, Dirs[lane] + " confirm");

            if (stat.Count > 0) style.ReceptorFrames[lane, 0] = stat;
            if (press.Count > 0)
                style.ReceptorFrames[lane, 1] = useRgb
                    ? press.Select(f => BakeCached(gd, f, palette, lane, cfg.RgbMult, bakeCache)).ToList()
                    : press;
            if (conf.Count > 0)
                style.ReceptorFrames[lane, 2] = useRgb
                    ? conf.Select(f => BakeCached(gd, f, palette, lane, cfg.RgbMult, bakeCache)).ToList()
                    : conf;

            style.ReceptorFrames[lane, 3] = style.ReceptorFrames[lane, 2];
            style.ReceptorFrames[lane, 0] ??= style.NoteFrames[lane, 0] is { } nf ? new List<AtlasFrame> { nf } : null;
        }

        if (style.HoldPieceFrames.Any(f => f != null)) style.HoldTexture = tex;

        ApplyConfigToStyle(cfg, style);
        LoadPsychVariantsAndSounds(folderPath, gd, style, rawNotes, useRgb, cfg);

        Console.WriteLine($"[Psych] Loaded Sparrow {Path.GetFileName(pngPath)} (pixel={isPixel}, rgb={useRgb}, " +
                          $"noteScale={style.NoteScale:0.##}, receptorScale={style.ReceptorScale:0.##})");
        return style;
    }

    // ── Pixel grid skin loader (Note.hx L297-323, StrumNote.hx L74-100) ──────

    private static NoteStyle? LoadPixelSkin(
        string folderPath,
        string mainPng,
        string? endsPng,
        PsychConfig cfg,
        GraphicsDevice gd)
    {
        Texture2D? mainTex = null;
        Texture2D? endsTex = null;
        try
        {
            using (var fs = File.OpenRead(mainPng))
                mainTex = Texture2D.FromStream(gd, fs);

            int tileW = mainTex.Width / 4;
            int tileH = mainTex.Height / 5;
            if (tileW < 2 || tileH < 2)
            {
                mainTex.Dispose();
                return null;
            }

            if (endsPng != null && File.Exists(endsPng))
            {
                using var efs = File.OpenRead(endsPng);
                endsTex = Texture2D.FromStream(gd, efs);
            }

            // Build raw grid frames: 4 cols x 5 rows
            AtlasFrame GridCell(Texture2D t, int col, int row, int cw, int ch, string name) => new()
            {
                Texture = t,
                Source = new Rectangle(col * cw, row * ch, cw, ch),
                OffsetX = 0,
                OffsetY = 0,
                FrameW = cw,
                FrameH = ch,
                Name = name,
            };

            var rawNotes = new AtlasFrame?[4];
            for (int lane = 0; lane < 4; lane++)
                rawNotes[lane] = GridCell(mainTex, lane, 1, tileW, tileH, $"{Colors[lane]}0000");

            bool detectedRgb = IsRgbMaskNotes(rawNotes);
            bool useRgb = cfg.UseRgbShader ?? detectedRgb;
            var palette = BuildPalette(DefaultRgbPixel, cfg.CustomRgbPixel ?? cfg.CustomRgb);
            var bakeCache = new Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D>();

            // PlayState.daPixelZoom = 6 for classic 17x17 pixel notes (102 px); normalize if custom resolution
            float defaultZoom = 6f * (17f / Math.Max(1f, tileW));
            var style = new NoteStyle
            {
                IsPsychEngine = true,
                IsPixel = true,
                NoteScale = cfg.NoteScale ?? defaultZoom,
                ReceptorScale = cfg.ReceptorScale ?? defaultZoom,
                ColorizeByLane = false,
                // StrumNote.hx L87-98: pressed = 12 fps, confirm = 24 fps
                StateFps = { [0] = 24f, [1] = 12f, [2] = 24f, [3] = 24f },
            };

            for (int lane = 0; lane < 4; lane++)
            {
                var staticFrame = GridCell(mainTex, lane, 0, tileW, tileH, $"arrow{DirsUpper[lane]}0000");
                var press0 = GridCell(mainTex, lane, 1, tileW, tileH, $"{Dirs[lane]} press0000");
                var press1 = GridCell(mainTex, lane, 2, tileW, tileH, $"{Dirs[lane]} press0001");
                var conf0 = GridCell(mainTex, lane, 3, tileW, tileH, $"{Dirs[lane]} confirm0000");
                var conf1 = GridCell(mainTex, lane, 4, tileW, tileH, $"{Dirs[lane]} confirm0001");

                style.NoteFrames[lane, 0] = useRgb ? BakeCached(gd, rawNotes[lane]!, palette, lane, cfg.RgbMult, bakeCache) : rawNotes[lane];
                style.ReceptorFrames[lane, 0] = new List<AtlasFrame> { staticFrame };
                style.ReceptorFrames[lane, 1] = useRgb
                    ? new List<AtlasFrame> { BakeCached(gd, press0, palette, lane, cfg.RgbMult, bakeCache), BakeCached(gd, press1, palette, lane, cfg.RgbMult, bakeCache) }
                    : new List<AtlasFrame> { press0, press1 };
                style.ReceptorFrames[lane, 2] = useRgb
                    ? new List<AtlasFrame> { BakeCached(gd, conf0, palette, lane, cfg.RgbMult, bakeCache), BakeCached(gd, conf1, palette, lane, cfg.RgbMult, bakeCache) }
                    : new List<AtlasFrame> { conf0, conf1 };
                style.ReceptorFrames[lane, 3] = style.ReceptorFrames[lane, 2];
            }

            if (endsTex != null)
            {
                int endW = endsTex.Width / 4;
                int endH = endsTex.Height / 2;
                if (endW >= 1 && endH >= 1)
                {
                    var endCache = new Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D>();
                    for (int lane = 0; lane < 4; lane++)
                    {
                        var piece = GridCell(endsTex, lane, 0, endW, endH, $"{Colors[lane]} hold piece0000");
                        var end = GridCell(endsTex, lane, 1, endW, endH, $"{Colors[lane]} hold end0000");
                        style.HoldPieceFrames[lane] = useRgb ? BakeCached(gd, piece, palette, lane, cfg.RgbMult, endCache) : piece;
                        style.HoldEndFrames[lane] = useRgb ? BakeCached(gd, end, palette, lane, cfg.RgbMult, endCache) : end;
                    }
                    style.HoldTexture = endsTex;
                }
            }

            ApplyConfigToStyle(cfg, style);
            LoadPsychVariantsAndSounds(folderPath, gd, style, rawNotes, useRgb, cfg);

            Console.WriteLine($"[Psych] Loaded Pixel {Path.GetFileName(mainPng)} ({tileW}x{tileH}, " +
                              $"ends={endsTex != null}, rgb={useRgb}, zoom={style.NoteScale:0.##})");
            return style;
        }
        catch (Exception ex)
        {
            mainTex?.Dispose();
            endsTex?.Dispose();
            Console.Error.WriteLine($"[Psych] Failed to load pixel skin {mainPng}: {ex.Message}");
            return null;
        }
    }

    // ── Hurt Notes, X/O variants & miss sounds ───────────────────────────────

    private static void LoadPsychVariantsAndSounds(
        string folderPath,
        GraphicsDevice gd,
        NoteStyle style,
        AtlasFrame?[] rawNotes,
        bool useRgb,
        PsychConfig cfg)
    {
        NoteStyle.LoadVariantAtlases(folderPath, gd, style);

        // Psych 0.6.x HURTNOTE_assets.png/.xml (check root, images/, noteSkins/, images/noteSkins/)
        bool hasNeg = style.NoteFrames[0, NoteSkins.Negative] != null;
        if (!hasNeg)
        {
            var hurtAtlas = FindNamedSparrow(folderPath, "HURTNOTE_assets");
            if (hurtAtlas != null)
            {
                try
                {
                    using var fs = File.OpenRead(hurtAtlas.Value.Png);
                    var hTex = Texture2D.FromStream(gd, fs);
                    var atlas = new TextureAtlas(hTex, File.ReadAllText(hurtAtlas.Value.Xml));
                    for (int lane = 0; lane < 4; lane++)
                    {
                        style.NoteFrames[lane, NoteSkins.Negative] = FindNoteFrame(atlas, Colors[lane]);
                    }
                    hasNeg = style.NoteFrames[0, NoteSkins.Negative] != null;
                }
                catch { /* fall back */ }
            }
        }

        // Psych 0.7 / 1.0 Hurt Note RGB shader (Note.hx L184-186: 0x101010 / 0xFF0000 / 0x990022)
        if (!hasNeg && useRgb && !cfg.HasTintNegativeOverride)
        {
            var hurtPalette = new Color[4, 3];
            for (int lane = 0; lane < 4; lane++)
                for (int c = 0; c < 3; c++)
                    hurtPalette[lane, c] = FromRgb(HurtRgb[c]);
            var hurtCache = new Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D>();
            for (int lane = 0; lane < 4; lane++)
            {
                if (rawNotes[lane] is { } rn)
                    style.NoteFrames[lane, NoteSkins.Negative] = BakeCached(gd, rn, hurtPalette, lane, cfg.RgbMult, hurtCache);
            }
        }

        style.LoadMissSounds(folderPath);
    }

    // ── Config parsing (skin.json / psych.json) ──────────────────────────────

    private static PsychConfig ReadConfig(string folderPath)
    {
        var cfg = new PsychConfig();
        foreach (string fileName in new[] { "psych.json", "skin.json" })
        {
            string path = CaseInsensitivePaths.Find(folderPath, fileName);
            if (!File.Exists(path)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) continue;

                if (fileName.Equals("psych.json", StringComparison.OrdinalIgnoreCase))
                    cfg.ExplicitPsych = true;

                if (root.TryGetProperty("noteSystem", out var ns) && ns.ValueKind == JsonValueKind.String &&
                    ns.GetString()!.Equals("psych", StringComparison.OrdinalIgnoreCase))
                    cfg.ExplicitPsych = true;

                if (root.TryGetProperty("engine", out var eng) && eng.ValueKind == JsonValueKind.String &&
                    eng.GetString()!.Contains("psych", StringComparison.OrdinalIgnoreCase))
                    cfg.ExplicitPsych = true;

                if (root.TryGetProperty("psych", out var pf) && pf.ValueKind == JsonValueKind.True)
                    cfg.ExplicitPsych = true;

                if (root.TryGetProperty("useRGBShader", out var ur))
                {
                    if (ur.ValueKind == JsonValueKind.True) { cfg.UseRgbShader = true; cfg.ExplicitPsych = true; }
                    else if (ur.ValueKind == JsonValueKind.False) { cfg.UseRgbShader = false; }
                }
                if (root.TryGetProperty("disableNoteRGB", out var dnr))
                {
                    if (dnr.ValueKind == JsonValueKind.True) { cfg.UseRgbShader = false; cfg.ExplicitPsych = true; }
                    else if (dnr.ValueKind == JsonValueKind.False) { cfg.UseRgbShader = true; cfg.ExplicitPsych = true; }
                }
                if (root.TryGetProperty("isPixel", out var ip))
                {
                    if (ip.ValueKind == JsonValueKind.True) cfg.IsPixelOverride = true;
                    else if (ip.ValueKind == JsonValueKind.False) cfg.IsPixelOverride = false;
                }
                if (root.TryGetProperty("rgbMult", out var rm) && rm.ValueKind == JsonValueKind.Number)
                    cfg.RgbMult = Math.Clamp(rm.GetSingle(), 0f, 1f);

                if (TryReadArrowRgb(root, "arrowRGBPixel", DefaultRgbPixel, out var customPix))
                {
                    cfg.CustomRgbPixel = customPix;
                    cfg.ExplicitPsych = true;
                }
                if (TryReadArrowRgb(root, "arrowRGB", DefaultRgb, out var customStd))
                {
                    cfg.CustomRgb = customStd;
                    cfg.ExplicitPsych = true;
                }

                if (root.TryGetProperty("noteScale", out var nsc) && nsc.ValueKind == JsonValueKind.Number)
                    cfg.NoteScale = nsc.GetSingle();
                if (root.TryGetProperty("receptorScale", out var rsc) && rsc.ValueKind == JsonValueKind.Number)
                    cfg.ReceptorScale = rsc.GetSingle();
                if (root.TryGetProperty("strumAlpha", out var sa) && sa.ValueKind == JsonValueKind.Number)
                    cfg.StrumAlpha = Math.Clamp(sa.GetSingle(), 0f, 1f);
                if (root.TryGetProperty("noteAlpha", out var na) && na.ValueKind == JsonValueKind.Number)
                    cfg.NoteAlpha = Math.Clamp(na.GetSingle(), 0f, 1f);
                if (root.TryGetProperty("holdAlpha", out var ha) && ha.ValueKind == JsonValueKind.Number)
                    cfg.HoldAlpha = Math.Clamp(ha.GetSingle(), 0f, 1f);
                if (root.TryGetProperty("tintNegative", out var tn) && FmmNoteSystem.TryReadColor(tn, out var neg))
                {
                    cfg.TintNegative = neg;
                    cfg.HasTintNegativeOverride = true;
                }
                if (root.TryGetProperty("tintPositive", out var tp) && FmmNoteSystem.TryReadColor(tp, out var pos))
                    cfg.TintPositive = pos;
                if (root.TryGetProperty("strumColor", out var sc) && FmmNoteSystem.TryReadColor(sc, out var strum))
                    cfg.StrumColor = strum;
                if (root.TryGetProperty("fps", out var fpsEl) && fpsEl.ValueKind == JsonValueKind.Array)
                {
                    var fps = new float[4];
                    int i = 0;
                    foreach (var v in fpsEl.EnumerateArray())
                    {
                        if (i >= 4) break;
                        fps[i++] = v.ValueKind == JsonValueKind.Number ? Math.Max(1f, v.GetSingle()) : 24f;
                    }
                    if (i > 0)
                    {
                        while (i < 4) { fps[i] = fps[i - 1]; i++; }
                        cfg.Fps = fps;
                    }
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[Psych] {fileName} parse error in {folderPath}: {ex.Message}");
            }
        }
        return cfg;
    }

    private static void ApplyConfigToStyle(PsychConfig cfg, NoteStyle style)
    {
        if (cfg.StrumAlpha.HasValue) style.StrumAlpha = cfg.StrumAlpha.Value;
        if (cfg.NoteAlpha.HasValue) style.NoteAlpha = cfg.NoteAlpha.Value;
        if (cfg.HoldAlpha.HasValue) style.HoldAlpha = cfg.HoldAlpha.Value;
        if (cfg.TintNegative.HasValue) style.TintNegative = cfg.TintNegative.Value;
        if (cfg.TintPositive.HasValue) style.TintPositive = cfg.TintPositive.Value;
        if (cfg.StrumColor.HasValue) style.CustomStrumColor = cfg.StrumColor.Value;
        if (cfg.Fps != null)
            for (int i = 0; i < 4; i++) style.StateFps[i] = cfg.Fps[i];
    }

    /// <summary>Reads Psych-style arrowRGB: [[r, g, b], ...] or [{r, g, b}, ...] (hex strings or ARGB ints).</summary>
    private static bool TryReadArrowRgb(JsonElement root, string key, uint[,] defaults, out Color[,] palette)
    {
        palette = new Color[4, 3];
        if (!root.TryGetProperty(key, out var arr) || arr.ValueKind != JsonValueKind.Array || arr.GetArrayLength() == 0)
            return false;

        // Lanes / channels the JSON leaves out keep the defaults of the same list (arrowRGB or arrowRGBPixel)
        for (int l = 0; l < 4; l++)
            for (int c = 0; c < 3; c++)
                palette[l, c] = FromRgb(defaults[l, c]);

        int lane = 0;
        bool parsedAny = false;
        foreach (var entry in arr.EnumerateArray())
        {
            if (lane >= 4) break;
            if (entry.ValueKind == JsonValueKind.Array)
            {
                int c = 0;
                foreach (var v in entry.EnumerateArray())
                {
                    if (c >= 3) break;
                    if (TryReadFlxColor(v, out var col)) { palette[lane, c] = col; parsedAny = true; }
                    c++;
                }
            }
            else if (entry.ValueKind == JsonValueKind.Object)
            {
                string[] names = { "r", "g", "b" };
                for (int c = 0; c < 3; c++)
                    if (entry.TryGetProperty(names[c], out var v) && TryReadFlxColor(v, out var col))
                    { palette[lane, c] = col; parsedAny = true; }
            }
            lane++;
        }
        return parsedAny;
    }

    private static bool TryReadFlxColor(JsonElement v, out Color color)
    {
        color = Color.White;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n))
        {
            color = FromRgb((uint)(n & 0xFFFFFF));
            return true;
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            string s = (v.GetString() ?? "").Trim();
            if (s.StartsWith("#")) s = s[1..];
            else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if (s.Length == 8) s = s[2..];
            if (s.Length == 6 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            {
                color = FromRgb(rgb);
                return true;
            }
        }
        return FmmNoteSystem.TryReadColor(v, out color);
    }

    private static Color[,] BuildPalette(uint[,] defaults, Color[,]? custom)
    {
        if (custom != null) return custom;
        var res = new Color[4, 3];
        for (int l = 0; l < 4; l++)
            for (int c = 0; c < 3; c++)
                res[l, c] = FromRgb(defaults[l, c]);
        return res;
    }

    public static Color FromRgb(uint rgb) => new((int)(rgb >> 16) & 0xFF, (int)(rgb >> 8) & 0xFF, (int)rgb & 0xFF);

    // ── File discovery ───────────────────────────────────────────────────────

    private static (string MainPng, string? EndsPng)? FindPixelPair(string folderPath)
    {
        foreach (string sub in PixelSubDirs)
        {
            string? dir = string.IsNullOrEmpty(sub) ? folderPath : ResolveDir(folderPath, sub);
            if (dir == null) continue;

            bool inPixelSubdir = !string.IsNullOrEmpty(sub);
            var pngs = CaseInsensitivePaths.FilesWithExtension(dir, ".png")
                .Where(p => CaseInsensitivePaths.Sibling(p, ".xml") == null)
                .ToList();
            if (pngs.Count == 0) continue;

            // 1. Psych 1.0/0.7: NOTE_assets*.png + NOTE_assets*ENDS*.png (e.g. NOTE_assets-chip + NOTE_assetsENDS-chip)
            string? ends = pngs.FirstOrDefault(p =>
            {
                string stem = Path.GetFileNameWithoutExtension(p);
                return stem.Contains("ENDS", StringComparison.OrdinalIgnoreCase) &&
                       (stem.StartsWith("NOTE_assets", StringComparison.OrdinalIgnoreCase) ||
                        stem.Equals("arrowEnds", StringComparison.OrdinalIgnoreCase));
            });

            string? main = pngs.FirstOrDefault(p =>
            {
                if (string.Equals(p, ends, StringComparison.OrdinalIgnoreCase)) return false;
                string stem = Path.GetFileNameWithoutExtension(p);
                return stem.StartsWith("NOTE_assets", StringComparison.OrdinalIgnoreCase) &&
                       !stem.Contains("ENDS", StringComparison.OrdinalIgnoreCase);
            });

            // 2. Psych 0.6.x / classic pixel: arrows-pixels.png + arrowEnds.png
            main ??= pngs.FirstOrDefault(p =>
                Path.GetFileNameWithoutExtension(p).Equals("arrows-pixels", StringComparison.OrdinalIgnoreCase));
            ends ??= pngs.FirstOrDefault(p =>
                Path.GetFileNameWithoutExtension(p).Equals("arrowEnds", StringComparison.OrdinalIgnoreCase));

            if (main != null && (ends != null || inPixelSubdir ||
                Path.GetFileNameWithoutExtension(main).Equals("arrows-pixels", StringComparison.OrdinalIgnoreCase)))
                return (main, ends);
        }
        return null;
    }

    private static (string Png, string Xml, bool FromPsychSubdir)? FindSparrowPairInPsychSubdirs(string folderPath)
    {
        foreach (string sub in new[] { "noteSkins", "images/noteSkins", "shared/images/noteSkins" })
        {
            string? dir = ResolveDir(folderPath, sub);
            if (dir == null) continue;
            var found = FindSparrowInDir(dir);
            if (found != null) return (found.Value.Png, found.Value.Xml, true);
        }
        return null;
    }

    private static (string Png, string Xml, bool FromPsychSubdir)? FindSparrowPair(string folderPath)
    {
        var inSub = FindSparrowPairInPsychSubdirs(folderPath);
        if (inSub != null) return inSub;

        foreach (string sub in SparrowSubDirs)
        {
            if (sub.Contains("noteSkins", StringComparison.OrdinalIgnoreCase)) continue;
            string? dir = string.IsNullOrEmpty(sub) ? folderPath : ResolveDir(folderPath, sub);
            if (dir == null) continue;
            var found = FindSparrowInDir(dir);
            if (found != null) return (found.Value.Png, found.Value.Xml, false);
        }
        return null;
    }

    private static (string Png, string Xml)? FindSparrowInDir(string dir)
    {
        var pngs = CaseInsensitivePaths.FilesWithExtension(dir, ".png");
        // Prefer NOTE_assets*.png (e.g. NOTE_assets.png, NOTE_assets-future.png, NOTE_assets-chip.png)
        foreach (string png in pngs)
        {
            string stem = Path.GetFileNameWithoutExtension(png);
            if (!stem.StartsWith("NOTE_assets", StringComparison.OrdinalIgnoreCase)) continue;
            string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
            if (xml != null) return (png, xml);
        }
        foreach (string png in pngs)
        {
            string stem = Path.GetFileNameWithoutExtension(png);
            if (stem.Equals("negative", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("positive", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("badnote", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("goodnote", StringComparison.OrdinalIgnoreCase) ||
                stem.Equals("HURTNOTE_assets", StringComparison.OrdinalIgnoreCase))
                continue;
            string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
            if (xml != null) return (png, xml);
        }
        return null;
    }

    private static (string Png, string Xml)? FindNamedSparrow(string folderPath, string stem)
    {
        foreach (string sub in SparrowSubDirs)
        {
            string? dir = string.IsNullOrEmpty(sub) ? folderPath : ResolveDir(folderPath, sub);
            if (dir == null) continue;
            string p = CaseInsensitivePaths.Find(dir, stem + ".png");
            string? x = File.Exists(p) ? CaseInsensitivePaths.Sibling(p, ".xml") : null;
            if (x != null) return (p, x);
        }
        return null;
    }

    private static bool IsPsychVariantFileName(string stem)
        => stem.StartsWith("NOTE_assets-", StringComparison.OrdinalIgnoreCase) && stem.Length > "NOTE_assets-".Length;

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

    // ── Atlas helpers & RGB mask detection / baking ──────────────────────────

    private static List<AtlasFrame> Frames(TextureAtlas atlas, string prefix)
    {
        var list = atlas.GetFrames(prefix);
        return list.Count > 0 ? list : atlas.GetFrames(prefix + "0");
    }

    private static AtlasFrame? FindNoteFrame(TextureAtlas atlas, string color)
    {
        var exact = First(atlas, color + "0");
        if (exact != null) return exact;
        foreach (var f in atlas.GetFrames(color))
        {
            if (!f.Name.Contains("hold", StringComparison.OrdinalIgnoreCase) &&
                !f.Name.Contains("end", StringComparison.OrdinalIgnoreCase))
                return f;
        }
        return null;
    }

    private static AtlasFrame? First(TextureAtlas atlas, string prefix)
    {
        var list = Frames(atlas, prefix);
        return list.Count > 0 ? list[0] : null;
    }

    /// <summary>
    /// Detects Psych 0.7 / 1.0 RGB-masked note sheets: non-red lanes (purple, blue, green) have red-dominant
    /// fill pixels plus blue/green mask channels instead of pre-colored purple/cyan/green art.
    /// Zero false positives on pre-colored Codename / FNF / Psych 0.6 skins.
    /// </summary>
    public static bool IsRgbMaskNotes(AtlasFrame?[] laneNotes)
    {
        int matchedNonRed = 0;
        for (int lane = 0; lane < 3; lane++) // purple, blue, green
        {
            if (laneNotes[lane] is { } f && IsRgbMaskFrame(f))
                matchedNonRed++;
        }
        return matchedNonRed >= 2;
    }

    /// <summary>Checks whether a single frame uses Psych Engine's R/G/B shader mask encoding.</summary>
    public static bool IsRgbMaskFrame(AtlasFrame frame)
    {
        var src = frame.Source;
        if (src.Width <= 0 || src.Height <= 0) return false;
        var px = new Color[src.Width * src.Height];
        frame.Texture.GetData(0, src, px, 0, px.Length);

        int step = Math.Max(1, Math.Min(src.Width, src.Height) / 48);
        int tot = 0, rDom = 0, gDom = 0, bDom = 0;
        for (int y = 0; y < src.Height; y += step)
        {
            int row = y * src.Width;
            for (int x = 0; x < src.Width; x += step)
            {
                var c = px[row + x];
                if (c.A < 128) continue;
                tot++;
                if (c.R >= 160 && c.R > c.G + 70 && c.R > c.B + 70) rDom++;
                else if (c.G >= 160 && c.G > c.R + 70 && c.G > c.B + 70) gDom++;
                else if (c.B >= 160 && c.B > c.R + 70 && c.B > c.G + 70) bDom++;
            }
        }
        if (tot < 16) return false;
        float rRatio = (float)rDom / tot;
        float gbRatio = (float)(gDom + bDom) / tot;
        float maskRatio = (float)(rDom + gDom + bDom) / tot;
        return rRatio >= 0.12f && gbRatio >= 0.05f && maskRatio >= 0.65f;
    }

    /// <summary>
    /// Bakes Psych Engine's <c>RGBPaletteShader</c> (RGBPalette.hx L147) into a per-lane Texture2D,
    /// caching by (lane, source rect) so repeated animation frames share one texture (Android 32-bit VRAM friendly).
    /// </summary>
    private static AtlasFrame BakeCached(
        GraphicsDevice gd,
        AtlasFrame frame,
        Color[,] palette,
        int lane,
        float mult,
        Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D> cache)
    {
        var key = (lane, frame.Texture, frame.Source);
        if (!cache.TryGetValue(key, out var baked))
        {
            baked = BakeRgbTexture(gd, frame.Texture, frame.Source,
                palette[lane, 0], palette[lane, 1], palette[lane, 2], mult);
            cache[key] = baked;
        }
        return new AtlasFrame
        {
            Texture = baked,
            Source = new Rectangle(0, 0, frame.Source.Width, frame.Source.Height),
            OffsetX = frame.OffsetX,
            OffsetY = frame.OffsetY,
            FrameW = frame.FrameW,
            FrameH = frame.FrameH,
            Rotated = frame.Rotated,
            Name = frame.Name,
        };
    }

    /// <summary>
    /// Exact port of Psych Engine's <c>RGBPaletteShader</c>:
    /// <c>newColor.rgb = min(c.r * R + c.g * G + c.b * B, 1.0)</c>, blended with original by <paramref name="mult"/>.
    /// Plain integer arithmetic (no ImageSharp Resize) for fast 32-bit Android Mono loading.
    /// </summary>
    public static Texture2D BakeRgbTexture(
        GraphicsDevice gd,
        Texture2D sourceTex,
        Rectangle src,
        Color rCol,
        Color gCol,
        Color bCol,
        float mult = 1f)
    {
        var px = new Color[src.Width * src.Height];
        sourceTex.GetData(0, src, px, 0, px.Length);

        int m256 = Math.Clamp((int)MathF.Round(mult * 256f), 0, 256);
        int invM = 256 - m256;

        for (int i = 0; i < px.Length; i++)
        {
            var c = px[i];
            if (c.A == 0) continue;

            int nr = Math.Min(255, (c.R * rCol.R + c.G * gCol.R + c.B * bCol.R) / 255);
            int ng = Math.Min(255, (c.R * rCol.G + c.G * gCol.G + c.B * bCol.G) / 255);
            int nb = Math.Min(255, (c.R * rCol.B + c.G * gCol.B + c.B * bCol.B) / 255);

            if (m256 < 256)
            {
                nr = (c.R * invM + nr * m256) >> 8;
                ng = (c.G * invM + ng * m256) >> 8;
                nb = (c.B * invM + nb * m256) >> 8;
            }
            px[i] = new Color(nr, ng, nb, c.A);
        }

        var baked = new Texture2D(gd, src.Width, src.Height);
        baked.SetData(px);
        return baked;
    }
}
