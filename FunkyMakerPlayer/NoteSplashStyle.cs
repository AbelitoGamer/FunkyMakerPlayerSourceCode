using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Represents a notesplash animation style.
/// Supports both XML-based texture atlases (custom skins) and programmatic rendering (default fallback).
/// </summary>
public class NoteSplashStyle
{
    /// <summary>
    /// Animation frames for each lane [0-3].
    /// If null, falls back to programmatic rendering (DrawNoteSplashProgrammatic).
    /// </summary>
    public List<AtlasFrame>?[] SplashFrames { get; } = new List<AtlasFrame>?[4];

    /// <summary>
    /// Every animation variant per lane (e.g. Psych "note splash purple 1" / "… 2", base FNF
    /// "note impact 1 purple" / "note impact 2 purple"). One is picked at random per hit.
    /// Variant 0 is the same list as <see cref="SplashFrames"/>.
    /// </summary>
    public List<List<AtlasFrame>>[] Variants { get; } =
        { new(), new(), new(), new() };

    /// <summary>Number of animation variants a lane has (0 when it has no frames).</summary>
    public int VariantCount(int lane) => Variants[lane].Count;

    /// <summary>Random variant index for a new splash on <paramref name="lane"/>.</summary>
    public int PickVariant(int lane) => VariantCount(lane) > 1 ? Random.Shared.Next(VariantCount(lane)) : 0;

    private List<AtlasFrame>? FramesFor(int lane, int variant)
    {
        var v = Variants[lane];
        if (v.Count == 0) return SplashFrames[lane];
        return v[Math.Clamp(variant, 0, v.Count - 1)];
    }

    /// <summary>Animation FPS for splash effect. Default: 24 FPS.</summary>
    public float AnimationFps { get; set; } = 24f;

    /// <summary>How long the splash shows: its longest lane's (variant's) frame count / fps.
    /// (splash.json "duration" is no longer used; the animation plays at "fps".)</summary>
    public float Duration
    {
        get
        {
            float longest = 0f;
            for (int lane = 0; lane < 4; lane++)
                for (int v = 0; v < Math.Max(1, VariantCount(lane)); v++)
                    longest = Math.Max(longest, Length(lane, v));
            return longest > 0f ? longest : 0.3f;
        }
    }

    /// <summary>Length of one lane's animation variant in seconds (0 when it has no frames).</summary>
    public float Length(int lane, int variant = 0) =>
        FramesFor(lane, variant) is { Count: > 0 } f ? f.Count / Math.Max(1f, AnimationFps) : 0f;

    /// <summary>Frame to show <paramref name="elapsed"/> seconds after the hit; null once the animation is over.</summary>
    public AtlasFrame? FrameAt(int lane, float elapsed, int variant = 0)
    {
        if (FramesFor(lane, variant) is not { Count: > 0 } frames || elapsed < 0f) return null;
        int index = (int)(elapsed * AnimationFps);
        return index < frames.Count ? frames[index] : null;
    }

    /// <summary>splash.json "alpha": opacity of the splash. Default 1.</summary>
    public float Alpha { get; set; } = 1f;

    /// <summary>splash.json "fade": fade out over the animation. Default false.</summary>
    public bool Fade { get; set; } = false;

    /// <summary>splash.json "colors": tint per lane (left, down, up, right). Overrides colorizeByLane.</summary>
    public Color[]? LaneColors { get; set; }

    /// <summary>Tint for a lane: "colors" if set, else <paramref name="laneColor"/> when colorizeByLane, else white.</summary>
    public Color TintFor(int lane, Color laneColor) =>
        LaneColors != null ? LaneColors[lane & 3] : ColorizeByLane ? laneColor : Color.White;

    /// <summary>Opacity <paramref name="elapsed"/> seconds in (alpha, faded when "fade" is on).</summary>
    public float AlphaAt(int lane, float elapsed, int variant = 0)
    {
        if (!Fade) return Alpha;
        float len = Length(lane, variant);
        return len > 0f ? Alpha * Math.Clamp(1f - elapsed / len, 0f, 1f) : Alpha;
    }

    /// <summary>Scale multiplier for splash rendering. Default: 1.0.</summary>
    public float Scale { get; set; } = 1.0f;

    /// <summary>Offset X position (optional, per-lane). Default: [0, 0, 0, 0].</summary>
    public int[] OffsetX { get; set; } = { 0, 0, 0, 0 };

    /// <summary>Offset Y position (optional, per-lane). Default: [0, 0, 0, 0].</summary>
    public int[] OffsetY { get; set; } = { 0, 0, 0, 0 };

    /// <summary>Whether to colorize splash by lane color. Default: false (use texture colors).</summary>
    public bool ColorizeByLane { get; set; } = false;

    /// <summary>Loaded from a Psych Engine (0.7 / 1.0) splash layout, config JSON/TXT, or RGB mask.</summary>
    public bool IsPsychEngine { get; set; } = false;

    /// <summary>Loaded from a V-Slice (FunkinCrew/Funkin) NoteStyle JSON <c>assets.noteSplash</c>.</summary>
    public bool IsVSlice { get; set; } = false;

    /// <summary>Pixel-art splash (e.g. V-Slice <c>pixelNoteSplash</c>); previewed with PointClamp.</summary>
    public bool IsPixel { get; set; } = false;

    /// <summary>
    /// Checks if this style has texture-based splash animations.
    /// Returns false if using programmatic fallback.
    /// </summary>
    public bool HasTextures => SplashFrames[0] != null || SplashFrames[1] != null 
                            || SplashFrames[2] != null || SplashFrames[3] != null;

    private static readonly string[] Directions = { "Left", "Down", "Up", "Right" };
    private static readonly string[] ColorNames = { "purple", "blue", "green", "red" };
    private static readonly string[] SplashSubDirs =
    {
        "", "noteSplashes", "images/noteSplashes", "images",
        "shared/images/noteSplashes", "shared/images"
    };

    /// <summary>
    /// Loads a notesplash style from a specific folder.
    /// Searches for: noteSplashes*.png/xml, splash.png/xml, or any PNG+XML pair (including Psych
    /// <c>noteSplashes/</c>, <c>images/noteSplashes/</c>, and V-Slice <c>shared/images/</c> subfolders).
    /// Supports Psych Engine 1.0 companion <c>&lt;stem&gt;.json</c>, 0.7 <c>&lt;stem&gt;.txt</c>, and RGB-masked sheets.
    /// Returns null if no valid files found (will use programmatic fallback).
    /// </summary>
    public static NoteSplashStyle? LoadFromFolder(string folderPath, GraphicsDevice gd)
    {
        try
        {
            var style = new NoteSplashStyle();

            // ── Check V-Slice NoteStyle JSON (assets.noteSplash) first ───────
            if (TryLoadVSliceSplash(folderPath, style, gd))
            {
                ApplySplashJsonOverrides(folderPath, style);
                return style;
            }

            // ── Find notesplash PNG+XML ───────────────────────────────────────
            var pair = FindSplashPair(folderPath);
            if (pair == null) return null;

            string splashPng = pair.Value.Png;
            string splashXml = pair.Value.Xml;

            Texture2D splashTex;
            using (var fs = File.OpenRead(splashPng))
                splashTex = Texture2D.FromStream(gd, fs);
            var atlas = new TextureAtlas(splashTex, File.ReadAllText(splashXml));

            // ── Load splash frames (Psych 1.0 JSON -> Psych 0.7 TXT -> standard prefixes) ──
            bool? psychAllowRgb = null;
            Color[,]? psychPalette = null;
            bool loadedFromPsychConfig = TryLoadPsychSplashJson(splashPng, atlas, style, out psychAllowRgb, out psychPalette)
                                      || TryLoadPsychSplashTxt(splashPng, atlas, style);

            if (!loadedFromPsychConfig)
            {
                // Standard naming: "noteX splash" where X = Left/Down/Up/Right
                // Alternative: "X splash" or color-based "purple splash", "blue splash", etc.
                for (int lane = 0; lane < 4; lane++)
                {
                    var variants = LoadLaneVariants(atlas, Directions[lane], ColorNames[lane]);
                    style.Variants[lane].AddRange(variants);
                    style.SplashFrames[lane] = variants.Count > 0 ? variants[0] : null;
                }
            }

            if (pair.Value.FromPsychSubdir && !style.IsPsychEngine)
            {
                style.IsPsychEngine = true;
                style.Alpha = 0.6f;
            }

            // ── Psych Engine RGB shader baking (RGBPalette / PixelSplashShader) ──
            var firstLaneFrames = new AtlasFrame?[4];
            for (int lane = 0; lane < 4; lane++)
                firstLaneFrames[lane] = style.SplashFrames[lane] is { Count: > 0 } lf ? lf[0] : null;

            bool detectedRgb = PsychNoteSkin.IsRgbMaskNotes(firstLaneFrames);
            bool shouldBakeRgb = psychAllowRgb switch
            {
                true => detectedRgb || psychPalette != null,
                false => false,
                null => detectedRgb,
            };

            if (shouldBakeRgb)
            {
                if (!style.IsPsychEngine)
                {
                    style.IsPsychEngine = true;
                    style.Alpha = 0.6f;
                }
                BakePsychSplashRgb(gd, style, psychPalette);
            }

            // ── Optional splash.json — per-splash configuration ───────────────
            ApplySplashJsonOverrides(folderPath, style);

            return style;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NoteSplashStyle] Failed to load from {folderPath}: {ex.Message}");
            return null;
        }
    }

    private static void ApplySplashJsonOverrides(string folderPath, NoteSplashStyle style)
    {
        string splashJson = CaseInsensitivePaths.Find(folderPath, "splash.json");
        if (!File.Exists(splashJson)) return;

        try
        {
            var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(splashJson));
            var root = doc.RootElement;

            if (root.TryGetProperty("fps", out var fps))
                style.AnimationFps = Math.Max(1f, fps.GetSingle());
            if (root.TryGetProperty("alpha", out var al) && al.ValueKind == System.Text.Json.JsonValueKind.Number)
                style.Alpha = Math.Clamp(al.GetSingle(), 0f, 1f);
            if (root.TryGetProperty("fade", out var fd) &&
                (fd.ValueKind == System.Text.Json.JsonValueKind.True || fd.ValueKind == System.Text.Json.JsonValueKind.False))
                style.Fade = fd.GetBoolean();
            if (root.TryGetProperty("colors", out var cols) && cols.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var lc = new[] { Color.White, Color.White, Color.White, Color.White };
                int ci = 0;
                foreach (var c in cols.EnumerateArray())
                {
                    if (ci >= 4) break;
                    if (FmmNoteSystem.TryReadColor(c, out var parsed)) lc[ci] = parsed;
                    ci++;
                }
                style.LaneColors = lc;
            }
            if (root.TryGetProperty("scale", out var sc))
                style.Scale = sc.GetSingle();
            if (root.TryGetProperty("colorizeByLane", out var cbl))
                style.ColorizeByLane = cbl.GetBoolean();

            // Offset arrays: { "offsetX": [0, 0, 0, 0], "offsetY": [0, 0, 0, 0] }
            if (root.TryGetProperty("offsetX", out var ox) && ox.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var v in ox.EnumerateArray())
                {
                    if (idx >= 4) break;
                    style.OffsetX[idx++] = v.GetInt32();
                }
            }
            if (root.TryGetProperty("offsetY", out var oy) && oy.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                int idx = 0;
                foreach (var v in oy.EnumerateArray())
                {
                    if (idx >= 4) break;
                    style.OffsetY[idx++] = v.GetInt32();
                }
            }
        }
        catch (Exception exJson)
        {
            Console.Error.WriteLine($"[NoteSplashStyle] splash.json parse error in {folderPath}: {exJson.Message}");
        }
    }

    /// <summary>
    /// Loads V-Slice <c>assets.noteSplash</c> from a NoteStyle JSON (<c>funkin.json</c>, <c>pixel.json</c>, etc.):
    /// supports library-prefixed <c>assetPath</c>, <c>scale</c>, <c>alpha</c>, <c>isPixel</c>,
    /// <c>framerateDefault</c>, and <c>leftSplashes</c>/<c>downSplashes</c>/<c>upSplashes</c>/<c>rightSplashes</c>.
    /// </summary>
    private static bool TryLoadVSliceSplash(string folderPath, NoteSplashStyle style, GraphicsDevice gd)
    {
        string? jsonPath = VSliceNoteSkin.FindVSliceJson(folderPath);
        if (jsonPath == null) return false;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;
            if (!assets.TryGetProperty("noteSplash", out var spEl) || spEl.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;

            if (spEl.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == System.Text.Json.JsonValueKind.Object &&
                dataEl.TryGetProperty("enabled", out var enEl) && enEl.ValueKind == System.Text.Json.JsonValueKind.False)
                return false;

            string? rawPath = spEl.TryGetProperty("assetPath", out var apEl) && apEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? apEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(rawPath)) return false;

            string? png = VSliceNoteSkin.ResolveAsset(folderPath, rawPath, ".png");
            string? xml = png != null ? CaseInsensitivePaths.Sibling(png, ".xml") : null;
            if (png == null || xml == null || !File.Exists(xml)) return false;

            Texture2D tex;
            using (var fs = File.OpenRead(png))
                tex = Texture2D.FromStream(gd, fs);
            var atlas = new TextureAtlas(tex, File.ReadAllText(xml));

            string[] laneKeys = { "leftSplashes", "downSplashes", "upSplashes", "rightSplashes" };
            int loadedLanes = 0;
            for (int lane = 0; lane < 4; lane++)
            {
                if (spEl.TryGetProperty("data", out var dEl) && dEl.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    dEl.TryGetProperty(laneKeys[lane], out var arr) && arr.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var entry in arr.EnumerateArray())
                    {
                        if (entry.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                        string? prefix = entry.TryGetProperty("prefix", out var pEl) && pEl.ValueKind == System.Text.Json.JsonValueKind.String
                            ? pEl.GetString() : null;
                        if (string.IsNullOrEmpty(prefix)) continue;

                        var raw = atlas.GetFrames(prefix);
                        if (raw.Count == 0 && prefix.EndsWith("0", StringComparison.Ordinal) && prefix.Length > 1)
                            raw = atlas.GetFrames(prefix[..^1]);
                        if (raw.Count == 0) continue;

                        List<AtlasFrame> frames = raw;
                        if (entry.TryGetProperty("frameIndices", out var fi) && fi.ValueKind == System.Text.Json.JsonValueKind.Array &&
                            fi.GetArrayLength() > 0)
                        {
                            var picked = new List<AtlasFrame>();
                            foreach (var v in fi.EnumerateArray())
                                if (v.ValueKind == System.Text.Json.JsonValueKind.Number)
                                {
                                    int idx = v.GetInt32();
                                    if (idx >= 0 && idx < raw.Count) picked.Add(raw[idx]);
                                }
                            if (picked.Count > 0) frames = picked;
                        }
                        style.Variants[lane].Add(frames);
                    }
                }
                if (style.Variants[lane].Count == 0)
                    style.Variants[lane].AddRange(LoadLaneVariants(atlas, Directions[lane], ColorNames[lane]));
                if (style.Variants[lane].Count > 0)
                {
                    style.SplashFrames[lane] = style.Variants[lane][0];
                    loadedLanes++;
                }
            }

            if (loadedLanes == 0)
            {
                tex.Dispose();
                return false;
            }

            style.IsVSlice = true;
            if (spEl.TryGetProperty("scale", out var scEl) && scEl.ValueKind == System.Text.Json.JsonValueKind.Number && scEl.GetSingle() > 0f)
                style.Scale = scEl.GetSingle();
            if (spEl.TryGetProperty("alpha", out var alEl) && alEl.ValueKind == System.Text.Json.JsonValueKind.Number)
                style.Alpha = Math.Clamp(alEl.GetSingle(), 0f, 1f);
            if (spEl.TryGetProperty("isPixel", out var pxEl) && pxEl.ValueKind == System.Text.Json.JsonValueKind.True)
                style.IsPixel = true;
            if (spEl.TryGetProperty("data", out var dEl2) && dEl2.ValueKind == System.Text.Json.JsonValueKind.Object &&
                dEl2.TryGetProperty("framerateDefault", out var fpsEl) && fpsEl.ValueKind == System.Text.Json.JsonValueKind.Number &&
                fpsEl.GetSingle() > 0f)
                style.AnimationFps = fpsEl.GetSingle();

            Console.WriteLine($"[NoteSplash] Loaded V-Slice splash from {Path.GetFileName(jsonPath)} " +
                              $"(pixel={style.IsPixel}, fps={style.AnimationFps:0.##}, scale={style.Scale:0.##}, alpha={style.Alpha:0.##})");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NoteSplash] V-Slice JSON parse error ({jsonPath}): {ex.Message}");
            return false;
        }
    }

    internal static bool HasVSliceSplash(string folderPath)
    {
        string? jsonPath = VSliceNoteSkin.FindVSliceJson(folderPath);
        if (jsonPath == null) return false;
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;
            if (!assets.TryGetProperty("noteSplash", out var spEl) || spEl.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;
            string? rawPath = spEl.TryGetProperty("assetPath", out var apEl) && apEl.ValueKind == System.Text.Json.JsonValueKind.String
                ? apEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(rawPath)) return false;
            string? png = VSliceNoteSkin.ResolveAsset(folderPath, rawPath, ".png");
            return png != null && CaseInsensitivePaths.Sibling(png, ".xml") != null;
        }
        catch { return false; }
    }

    /// <summary>
    /// Finds a lane's splash animations. Naming conventions are tried in order; the first that has
    /// frames wins, and every variant of it is returned (one is picked at random per hit).
    /// Within a convention, numbered variants ("&lt;name&gt; 1", "&lt;name&gt; 2", …) are split apart
    /// instead of being played back to back.
    /// </summary>
    private static List<List<AtlasFrame>> LoadLaneVariants(TextureAtlas atlas, string dir, string color)
    {
        string[][] conventions =
        {
            new[] { "note" + dir + " splash" },          // Standard FNF
            new[] { "note" + dir + "Splash" },
            new[] { dir + " splash" },                   // Compact
            new[] { dir + "Splash" },
            new[] { color + " splash" },                 // Color-based
            new[] { color + "Splash" },
            // FNF base: "note impact 1 purple" / "note impact 2 purple" (+ double-space spellings)
            new[] { "note impact 1 " + color, "note impact 2 " + color,
                    "note impact 1  " + color, "note impact 2  " + color },
            new[] { "note splash " + color },            // Psych: "note splash purple 1" / "… 2" or unnumbered
            new[] { "note splash " + dir },
            new[] { "splash" },                          // Generic, shared by all lanes
        };

        foreach (var prefixes in conventions)
        {
            var variants = new List<List<AtlasFrame>>();
            foreach (var prefix in prefixes)
                AddVariants(atlas, prefix, variants);
            if (variants.Count > 0) return variants;
        }

        // Fallback for custom mod splash XMLs (e.g. "mad_note_blast0000..0006"):
        // 1) try any prefix containing the lane's direction or color,
        // 2) otherwise use all animation prefixes in the XML as shared variants for every lane.
        var allNames = atlas.GetAllFrameNames();
        if (allNames.Count > 0)
        {
            var prefixes = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in allNames)
            {
                string p = StripFrameDigits(raw);
                if (!string.IsNullOrEmpty(p) && seen.Add(p))
                    prefixes.Add(p);
            }

            var laneMatched = new List<List<AtlasFrame>>();
            foreach (string p in prefixes)
            {
                if (p.Contains(dir, StringComparison.OrdinalIgnoreCase) ||
                    p.Contains(color, StringComparison.OrdinalIgnoreCase))
                {
                    var frames = atlas.GetFrames(p);
                    if (frames.Count > 0) laneMatched.Add(frames);
                }
            }
            if (laneMatched.Count > 0) return laneMatched;

            var shared = new List<List<AtlasFrame>>();
            foreach (string p in prefixes)
            {
                var frames = atlas.GetFrames(p);
                if (frames.Count > 0) shared.Add(frames);
            }
            if (shared.Count > 0) return shared;
        }

        return new List<List<AtlasFrame>>();
    }

    private static string StripFrameDigits(string frameName)
    {
        int end = frameName.Length;
        while (end > 0 && char.IsDigit(frameName[end - 1]))
            end--;
        // Only strip trailing digits when they look like a frame counter (e.g. 0000..9999) or if the whole name has a stem
        return end > 0 ? frameName[..end] : frameName;
    }

    /// <summary>
    /// Adds the animations under <paramref name="prefix"/>: "&lt;prefix&gt; 1", "&lt;prefix&gt; 2", … as
    /// separate variants when the atlas numbers them, else the whole prefix as one.
    /// </summary>
    private static void AddVariants(TextureAtlas atlas, string prefix, List<List<AtlasFrame>> into)
    {
        bool numbered = false;
        for (int n = 1; n <= 9; n++)
        {
            var frames = atlas.GetFrames(prefix + " " + n);
            if (frames.Count == 0) continue;
            into.Add(frames);
            numbered = true;
        }
        if (numbered) return;

        var all = atlas.GetFrames(prefix);
        if (all.Count > 0) into.Add(all);
    }

    /// <summary>
    /// All splash style names: the default ("FMM (Default)"), other folders in notesplashes/
    /// (PNG + XML), then the built-in code-drawn ones ("Simple", "Particles: …").
    /// </summary>
    public static List<string> GetAvailableStyles()
    {
        var styles = new List<string> { DefaultMods.SplashName };

        string splashesDir = PlatformPaths.GetNoteSplashesPath();
        if (Directory.Exists(splashesDir))
        {
            foreach (var dir in Directory.GetDirectories(splashesDir))
            {
                string name = Path.GetFileName(dir);
                if (string.IsNullOrEmpty(name) || DefaultMods.IsDefaultSplash(name)) continue;

                // Accept any folder that has a V-Slice noteSplash JSON or PNG+XML (root or Psych/V-Slice subdirs)
                if (HasVSliceSplash(dir) || FindSplashPair(dir) != null)
                    styles.Add(name);
            }
        }

        styles.Add(DefaultMods.SimpleSplashName);
        styles.AddRange(new[]
        {
            "Particles: CircleExpand",
            "Particles: SplashDrops",
            "Particles: StarBurst",
            "Particles: Explosion",
            "Particles: RingPulse",
            "Particles: Randomizer",  // Random style on each hit
        });
        return styles;
    }

    /// <summary>True for the built-in code-drawn splashes ("Simple" and "Particles: …").</summary>
    public static bool IsBuiltIn(string? name) =>
        name != null && (name.Equals(DefaultMods.SimpleSplashName, StringComparison.OrdinalIgnoreCase) ||
                         name.StartsWith("Particles:", StringComparison.Ordinal));

    // ── Psych Engine (0.7 / 1.0) splash discovery, JSON/TXT parsing & RGB baking ──

    private static (string Png, string Xml, bool FromPsychSubdir)? FindSplashPair(string folderPath)
    {
        string[] preferredNames = { "noteSplashes.png", "splash.png", "notesplash.png" };

        foreach (string sub in SplashSubDirs)
        {
            string? dir = string.IsNullOrEmpty(sub) ? folderPath : ResolveDir(folderPath, sub);
            if (dir == null) continue;
            bool fromPsychSub = sub.Contains("noteSplashes", StringComparison.OrdinalIgnoreCase);

            foreach (string name in preferredNames)
            {
                string p = CaseInsensitivePaths.Find(dir, name);
                string? x = File.Exists(p) ? CaseInsensitivePaths.Sibling(p, ".xml") : null;
                if (x != null) return (p, x, fromPsychSub);
            }

            var pngs = CaseInsensitivePaths.FilesWithExtension(dir, ".png");
            // Prefer Psych splash variants like noteSplashes-diamond.png / noteSplashes-electric.png
            foreach (string png in pngs)
            {
                string stem = Path.GetFileNameWithoutExtension(png);
                if (!stem.StartsWith("noteSplashes", StringComparison.OrdinalIgnoreCase)) continue;
                string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
                if (xml != null) return (png, xml, true);
            }

            foreach (string png in pngs)
            {
                string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
                if (xml != null) return (png, xml, fromPsychSub);
            }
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

    /// <summary>
    /// Parses Psych Engine 1.0 <c>&lt;stem&gt;.json</c> (NoteSplash.hx: animations, scale, allowRGB, rgb).
    /// Returns false if no Psych splash JSON exists next to <paramref name="splashPng"/>.
    /// </summary>
    private static bool TryLoadPsychSplashJson(
        string splashPng,
        TextureAtlas atlas,
        NoteSplashStyle style,
        out bool? allowRgb,
        out Color[,]? customPalette)
    {
        allowRgb = null;
        customPalette = null;

        string? jsonPath = CaseInsensitivePaths.Sibling(splashPng, ".json");
        if (jsonPath == null || !File.Exists(jsonPath)) return false;

        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return false;
            if (!root.TryGetProperty("animations", out var animsEl) ||
                animsEl.ValueKind != System.Text.Json.JsonValueKind.Object)
                return false;

            var entries = new List<(int NoteData, string Prefix, int[]? Indices, float Fps)>();
            foreach (var prop in animsEl.EnumerateObject())
            {
                var a = prop.Value;
                if (a.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                string prefix = a.TryGetProperty("prefix", out var pEl) && pEl.ValueKind == System.Text.Json.JsonValueKind.String
                    ? (pEl.GetString() ?? "") : "";
                if (string.IsNullOrEmpty(prefix)) continue;

                int noteData = a.TryGetProperty("noteData", out var ndEl) && ndEl.ValueKind == System.Text.Json.JsonValueKind.Number
                    ? ndEl.GetInt32() : 0;

                float fps = 24f;
                if (a.TryGetProperty("fps", out var fpsEl) && fpsEl.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    float sum = 0f;
                    int count = 0;
                    foreach (var v in fpsEl.EnumerateArray())
                    {
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Number)
                        {
                            sum += Math.Max(1f, v.GetSingle());
                            count++;
                        }
                    }
                    if (count > 0) fps = sum / count;
                }

                int[]? indices = null;
                if (a.TryGetProperty("indices", out var idxEl) && idxEl.ValueKind == System.Text.Json.JsonValueKind.Array &&
                    idxEl.GetArrayLength() > 0)
                {
                    var list = new List<int>();
                    foreach (var v in idxEl.EnumerateArray())
                        if (v.ValueKind == System.Text.Json.JsonValueKind.Number) list.Add(v.GetInt32());
                    if (list.Count > 0) indices = list.ToArray();
                }

                entries.Add((noteData, prefix, indices, fps));
            }

            if (entries.Count == 0) return false;

            entries.Sort((x, y) => x.NoteData.CompareTo(y.NoteData));
            bool setFps = false;
            int loadedCount = 0;
            foreach (var e in entries)
            {
                var rawFrames = atlas.GetFrames(e.Prefix);
                if (rawFrames.Count == 0) continue;

                List<AtlasFrame> frames;
                if (e.Indices != null)
                {
                    frames = new List<AtlasFrame>(e.Indices.Length);
                    foreach (int idx in e.Indices)
                        if (idx >= 0 && idx < rawFrames.Count) frames.Add(rawFrames[idx]);
                    if (frames.Count == 0) continue;
                }
                else
                {
                    frames = rawFrames;
                }

                int lane = ((e.NoteData % 4) + 4) % 4;
                style.Variants[lane].Add(frames);
                style.SplashFrames[lane] ??= frames;
                if (!setFps) { style.AnimationFps = Math.Max(1f, e.Fps); setFps = true; }
                loadedCount++;
            }

            if (loadedCount == 0) return false;

            style.IsPsychEngine = true;
            style.Alpha = 0.6f; // Psych ClientPrefs.data.splashAlpha default

            if (root.TryGetProperty("scale", out var scEl) && scEl.ValueKind == System.Text.Json.JsonValueKind.Number)
            {
                float sc = scEl.GetSingle();
                if (sc > 0f) style.Scale = sc;
            }

            allowRgb = true;
            if (root.TryGetProperty("allowRGB", out var arEl))
            {
                if (arEl.ValueKind == System.Text.Json.JsonValueKind.False) allowRgb = false;
                else if (arEl.ValueKind == System.Text.Json.JsonValueKind.True) allowRgb = true;
            }

            // NoteSplash.hx L204-237: config.rgb is an array of up to 3 { r, g, b } overrides
            if (root.TryGetProperty("rgb", out var rgbEl) && rgbEl.ValueKind == System.Text.Json.JsonValueKind.Array &&
                rgbEl.GetArrayLength() > 0)
            {
                var pal = new Color[4, 3];
                for (int l = 0; l < 4; l++)
                    for (int c = 0; c < 3; c++)
                        pal[l, c] = PsychNoteSkin.FromRgb(PsychNoteSkin.DefaultRgb[l, c]);

                bool anyOverride = false;
                int channel = 0;
                foreach (var entry in rgbEl.EnumerateArray())
                {
                    if (channel >= 3) break;
                    if (entry.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        int? r = TryGetNonNegInt(entry, "r");
                        int? g = TryGetNonNegInt(entry, "g");
                        int? b = TryGetNonNegInt(entry, "b");
                        for (int l = 0; l < 4; l++)
                        {
                            var fallback = pal[l, channel];
                            pal[l, channel] = new Color(
                                Math.Clamp(r ?? fallback.R, 0, 255),
                                Math.Clamp(g ?? fallback.G, 0, 255),
                                Math.Clamp(b ?? fallback.B, 0, 255));
                        }
                        anyOverride = true;
                    }
                    channel++;
                }
                if (anyOverride) customPalette = pal;
            }

            Console.WriteLine($"[NoteSplash] Loaded Psych JSON {Path.GetFileName(jsonPath)} (anims={loadedCount}, allowRGB={allowRgb}, scale={style.Scale:0.##})");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NoteSplash] Psych JSON parse error ({jsonPath}): {ex.Message}");
            return false;
        }
    }

    private static int? TryGetNonNegInt(System.Text.Json.JsonElement obj, string prop)
    {
        if (obj.TryGetProperty(prop, out var el) && el.ValueKind == System.Text.Json.JsonValueKind.Number)
        {
            int v = el.GetInt32();
            if (v >= 0) return v;
        }
        return null;
    }

    /// <summary>
    /// Parses Psych Engine 0.7 <c>&lt;stem&gt;.txt</c> splash config (line 0: prefix, line 1: "minFps maxFps").
    /// </summary>
    private static bool TryLoadPsychSplashTxt(string splashPng, TextureAtlas atlas, NoteSplashStyle style)
    {
        string? txtPath = CaseInsensitivePaths.Sibling(splashPng, ".txt");
        if (txtPath == null || !File.Exists(txtPath)) return false;

        try
        {
            var lines = File.ReadAllLines(txtPath)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToArray();
            if (lines.Length == 0) return false;

            string animPrefix = lines[0];
            float fps = 24f;
            if (lines.Length > 1)
            {
                var parts = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length >= 2 &&
                    float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float minF) &&
                    float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float maxF))
                {
                    fps = Math.Max(1f, (minF + maxF) * 0.5f);
                }
            }

            int loaded = 0;
            for (int lane = 0; lane < 4; lane++)
            {
                AddVariants(atlas, $"{animPrefix} {ColorNames[lane]}", style.Variants[lane]);
                if (style.Variants[lane].Count > 0)
                {
                    style.SplashFrames[lane] = style.Variants[lane][0];
                    loaded++;
                }
            }
            if (loaded == 0) return false;

            style.IsPsychEngine = true;
            style.AnimationFps = fps;
            style.Alpha = 0.6f;
            Console.WriteLine($"[NoteSplash] Loaded Psych 0.7 TXT {Path.GetFileName(txtPath)} (prefix='{animPrefix}', fps={fps:0.##})");
            return true;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NoteSplash] Psych TXT parse error ({txtPath}): {ex.Message}");
            return false;
        }
    }

    private static void BakePsychSplashRgb(GraphicsDevice gd, NoteSplashStyle style, Color[,]? customPalette)
    {
        var palette = customPalette ?? new Color[4, 3];
        if (customPalette == null)
        {
            for (int l = 0; l < 4; l++)
                for (int c = 0; c < 3; c++)
                    palette[l, c] = PsychNoteSkin.FromRgb(PsychNoteSkin.DefaultRgb[l, c]);
        }

        var cache = new Dictionary<(int Lane, Texture2D Tex, Rectangle Src), Texture2D>();
        for (int lane = 0; lane < 4; lane++)
        {
            var variants = style.Variants[lane];
            for (int v = 0; v < variants.Count; v++)
            {
                var srcList = variants[v];
                var bakedList = new List<AtlasFrame>(srcList.Count);
                foreach (var f in srcList)
                {
                    var key = (lane, f.Texture, f.Source);
                    if (!cache.TryGetValue(key, out var bakedTex))
                    {
                        bakedTex = PsychNoteSkin.BakeRgbTexture(gd, f.Texture, f.Source,
                            palette[lane, 0], palette[lane, 1], palette[lane, 2], 1f);
                        cache[key] = bakedTex;
                    }
                    bakedList.Add(new AtlasFrame
                    {
                        Texture = bakedTex,
                        Source = new Rectangle(0, 0, f.Source.Width, f.Source.Height),
                        OffsetX = f.OffsetX,
                        OffsetY = f.OffsetY,
                        FrameW = f.FrameW,
                        FrameH = f.FrameH,
                        Rotated = f.Rotated,
                        Name = f.Name,
                    });
                }
                variants[v] = bakedList;
            }
            if (variants.Count > 0)
                style.SplashFrames[lane] = variants[0];
        }
    }

    /// <summary>
    /// Loads a splash style by name. The default loads mods/notesplashes/FMM (Default)/ (shipped
    /// copy as fallback). Built-in names return null: "Simple" is drawn by NoteRenderer, particles
    /// by ParticleNoteSplash. Other names load notesplashes/&lt;name&gt;/.
    /// </summary>
    public static NoteSplashStyle? LoadByName(string name, GraphicsDevice gd)
    {
        if (IsBuiltIn(name))
            return null;

        if (DefaultMods.IsDefaultSplash(name))
        {
            DefaultMods.EnsureInstalled();
            var style = Directory.Exists(DefaultMods.SplashDir) ? LoadFromFolder(DefaultMods.SplashDir, gd) : null;
            if (style != null) return style;
            string? bundled = DefaultMods.Bundled("notesplashes", DefaultMods.SplashName);
            return bundled != null && Directory.Exists(bundled) ? LoadFromFolder(bundled, gd) : null;
        }

        string styleDir = Path.Combine(PlatformPaths.GetNoteSplashesPath(), name);
        if (!Directory.Exists(styleDir))
            return null;  // Fallback to the code-drawn splash

        return LoadFromFolder(styleDir, gd);
    }
}
