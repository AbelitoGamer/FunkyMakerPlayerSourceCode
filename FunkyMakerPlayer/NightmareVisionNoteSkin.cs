using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Nightmare Vision note skins (NMVTeam/NightmareVision, branch dev, read 2026-12-21:
/// funkin/data/NoteSkin.hx, funkin/utils/NoteUtil.hx, objects/note/Note.hx + StrumNote.hx,
/// game/shaders/RGBShader.hx). A skin is a JSON (<c>data/noteskins/&lt;name&gt;.json</c> in a mod) that
/// names a Sparrow atlas (<c>noteTexture</c>, a path under <c>images/</c>) and, per lane, the XML
/// prefixes of each animation:
/// <c>noteAnimations</c> (scroll / hold / holdend) and <c>receptorAnimations</c> (static / pressed /
/// confirm). Missing fields take NMV's defaults (NoteSkin.resolveData). Animations are added with
/// <c>addAnimByPrefix(anim, xmlName + "0")</c>. <c>noteScale</c> / <c>receptorScale</c> default to 0.7.
/// <c>inGameColoring</c> (default true) colours the atlas with the RGB shader (Psych 0.7 style:
/// out = min(r·R + g·G + b·B, 1)) using <c>arrowRGB</c> (NoteUtil.defaultColors when absent):
/// notes and holds always, strums only when not static (StrumNote.handleColors). The colours are baked
/// into per-lane copies of the frames here, since the game has no such shader.
/// In a style folder the JSON can sit at the top or in data/noteskins/; the atlas is looked up as
/// &lt;noteTexture&gt;.png, images/&lt;noteTexture&gt;.png or by its file name, at the top or in images/.
/// Not ported: note splashes / sustain splashes, quants, per-animation offsets.
/// </summary>
public static class NightmareVisionNoteSkin
{
    private const string DefaultTexture = "UI/notes/NOTE_assets";
    private static readonly string[] Colors = { "purple", "blue", "green", "red" };
    private static readonly string[] Dirs = { "left", "down", "up", "right" };
    private static readonly string[] DirsUpper = { "LEFT", "DOWN", "UP", "RIGHT" };

    /// <summary>NoteUtil.defaultColors: r / g / b of each lane.</summary>
    private static readonly uint[,] DefaultRgb =
    {
        { 0xC24B99, 0xFFFFFF, 0x3C1F56 },
        { 0x00FFFF, 0xFFFFFF, 0x1542B7 },
        { 0x12FA05, 0xFFFFFF, 0x0A4447 },
        { 0xF9393F, 0xFFFFFF, 0x651038 },
    };

    private static readonly string[] NmvKeys =
        { "noteAnimations", "receptorAnimations", "noteTexture", "arrowRGB", "inGameColoring", "noteSplashAnimations" };

    /// <summary>The skin JSON of a style folder, or null when the folder is not a Nightmare Vision skin.</summary>
    public static string? FindSkinJson(string folderPath)
    {
        var candidates = new List<string>();
        candidates.AddRange(CaseInsensitivePaths.FilesWithExtension(folderPath, ".json"));
        string data = CaseInsensitivePaths.FindDir(folderPath, "data");
        candidates.AddRange(CaseInsensitivePaths.FilesWithExtension(CaseInsensitivePaths.FindDir(data, "noteskins"), ".json"));

        foreach (string path in candidates)
        {
            string name = Path.GetFileName(path);
            if (name.Equals("skin.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("config.json", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("funkin.json", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    NmvKeys.Any(k => doc.RootElement.TryGetProperty(k, out _)))
                    return path;
            }
            catch { /* not JSON we can read: not a skin */ }
        }
        return null;
    }

    public static bool IsNmvFolder(string folderPath) => FindSkinJson(folderPath) != null;

    public static NoteStyle? Load(string folderPath, GraphicsDevice gd)
    {
        string? jsonPath = FindSkinJson(folderPath);
        if (jsonPath == null) return null;

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
            var root = doc.RootElement;

            string texture = root.TryGetProperty("noteTexture", out var nt) && nt.ValueKind == JsonValueKind.String
                             && !string.IsNullOrWhiteSpace(nt.GetString())
                ? nt.GetString()! : DefaultTexture;
            string? png = FindAtlas(folderPath, texture);
            string? xml = CaseInsensitivePaths.Sibling(png, ".xml");
            if (png == null || xml == null)
            {
                Console.WriteLine($"[NMV] {Path.GetFileName(jsonPath)}: atlas '{texture}' (.png + .xml) not found in {folderPath}");
                return null;
            }

            Texture2D tex;
            using (var fs = File.OpenRead(png)) tex = Texture2D.FromStream(gd, fs);
            var atlas = new TextureAtlas(tex, File.ReadAllText(xml));

            var style = Build(root, tex, atlas, gd, null, out bool coloring);

            ApplySkinJson(folderPath, style);
            NoteStyle.LoadVariantAtlases(folderPath, gd, style);
            style.LoadMissSounds(folderPath);

            Console.WriteLine($"[NMV] Loaded {Path.GetFileName(jsonPath)} → {Path.GetFileName(png)} (coloring={coloring}, " +
                              $"noteScale={style.NoteScale}, receptorScale={style.ReceptorScale})");
            return style;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NMV] Failed to load {jsonPath}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Builds a style from files picked one by one (the ADD ARROWS creator's preview): the atlas texture
    /// already decoded, its XML and an optional skin JSON (NMV defaults when null). No skin.json, X/O
    /// atlases or sounds. <paramref name="mainColors"/> replaces the r colour of each lane's arrowRGB.
    /// Frames whose Texture is not <paramref name="tex"/> are baked copies owned by the caller.
    /// </summary>
    public static NoteStyle? BuildPreview(string? jsonPath, Texture2D tex, string xmlPath, Color[]? mainColors,
                                          GraphicsDevice gd, out bool coloring)
    {
        coloring = true;
        try
        {
            using var doc = JsonDocument.Parse(jsonPath != null ? File.ReadAllText(jsonPath) : "{}");
            using var empty = JsonDocument.Parse("{}");
            var root = doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement : empty.RootElement;
            var atlas = new TextureAtlas(tex, File.ReadAllText(xmlPath));
            return Build(root, tex, atlas, gd, mainColors, out coloring);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NMV] Preview failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>arrowRGB of a skin JSON (NoteUtil.defaultColors where missing): [lane, r/g/b].</summary>
    public static Color[,] ReadArrowRgb(string? jsonPath)
    {
        if (jsonPath != null)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Object) return ReadColors(doc.RootElement);
            }
            catch { /* unreadable: defaults */ }
        }
        using var empty = JsonDocument.Parse("{}");
        return ReadColors(empty.RootElement);
    }

    private static NoteStyle Build(JsonElement root, Texture2D tex, TextureAtlas atlas, GraphicsDevice gd,
                                   Color[]? mainColors, out bool coloring)
    {
        {
            var style = new NoteStyle
            {
                IsNightmareVision = true,
                NoteScale = ReadFloat(root, "noteScale", 0.7f),
                ReceptorScale = ReadFloat(root, "receptorScale", 0.7f),
                ColorizeByLane = false,
            };

            coloring = !root.TryGetProperty("inGameColoring", out var igc) || igc.ValueKind != JsonValueKind.False;
            var rgb = ReadColors(root);
            if (mainColors != null)
                for (int lane = 0; lane < 4 && lane < mainColors.Length; lane++)
                    rgb[lane, 0] = mainColors[lane];

            // ── Notes and holds (noteAnimations: scroll / hold / holdend) ──
            for (int lane = 0; lane < 4; lane++)
            {
                string scroll = Colors[lane], hold = Colors[lane] + " hold piece",
                       holdEnd = lane == 0 ? "pruple end hold" : Colors[lane] + " hold end";
                foreach (var anim in LaneAnims(root, "noteAnimations", lane))
                {
                    switch (anim.Anim)
                    {
                        case "scroll": scroll = anim.XmlName; break;
                        case "hold": hold = anim.XmlName; break;
                        case "holdend": holdEnd = anim.XmlName; break;
                    }
                }

                var note = First(atlas, scroll);
                var piece = First(atlas, hold);
                // The vanilla atlas spells it "purple hold end", NMV's default list "pruple end hold"
                var end = First(atlas, holdEnd) ?? (lane == 0 ? First(atlas, "purple hold end") : null);

                style.NoteFrames[lane, 0] = coloring && note != null ? Recolor(gd, note, rgb, lane) : note;
                style.HoldPieceFrames[lane] = coloring && piece != null ? Recolor(gd, piece, rgb, lane) : piece;
                style.HoldEndFrames[lane] = coloring && end != null ? Recolor(gd, end, rgb, lane) : end;
            }

            // ── Strums (receptorAnimations: static / pressed / confirm) ──
            for (int lane = 0; lane < 4; lane++)
            {
                var names = new Dictionary<string, (string Xml, int Fps)>
                {
                    ["static"] = ("arrow" + DirsUpper[lane], 24),
                    ["pressed"] = (Dirs[lane] + " press", 24),
                    ["confirm"] = (Dirs[lane] + " confirm", 24),
                };
                foreach (var anim in LaneAnims(root, "receptorAnimations", lane))
                    names[anim.Anim] = (anim.XmlName, anim.Fps);

                for (int state = 0; state < 3; state++)
                {
                    string key = state switch { 0 => "static", 1 => "pressed", _ => "confirm" };
                    if (!names.TryGetValue(key, out var entry)) continue;
                    var frames = Frames(atlas, entry.Xml);
                    if (frames.Count == 0) continue;
                    // StrumNote.handleColors: the shader is off only on "static"
                    if (coloring && state > 0)
                        frames = frames.Select(f => Recolor(gd, f, rgb, lane)).ToList();
                    style.ReceptorFrames[lane, state] = frames;
                    if (lane == 0) style.StateFps[state] = entry.Fps;
                }
                style.ReceptorFrames[lane, 3] = style.ReceptorFrames[lane, 2];
                style.ReceptorFrames[lane, 0] ??= style.NoteFrames[lane, 0] is { } nf ? new List<AtlasFrame> { nf } : null;
            }
            style.StateFps[3] = style.StateFps[2];

            if (style.HoldPieceFrames.Any(f => f != null)) style.HoldTexture = tex;
            return style;
        }
    }

    // ── JSON ─────────────────────────────────────────────────────────────────

    private readonly record struct SkinAnim(string Anim, string XmlName, int Fps);

    /// <summary>The animations of one lane (arrays shorter than 4 repeat, as noteAnims[noteData % length]).</summary>
    private static IEnumerable<SkinAnim> LaneAnims(JsonElement root, string key, int lane)
    {
        if (!root.TryGetProperty(key, out var lanes) || lanes.ValueKind != JsonValueKind.Array) yield break;
        int count = lanes.GetArrayLength();
        if (count == 0) yield break;
        var list = lanes[lane % count];
        if (list.ValueKind != JsonValueKind.Array) yield break;
        foreach (var a in list.EnumerateArray())
        {
            if (a.ValueKind != JsonValueKind.Object) continue;
            string? anim = a.TryGetProperty("anim", out var an) && an.ValueKind == JsonValueKind.String ? an.GetString() : null;
            string? xmlName = a.TryGetProperty("xmlName", out var xn) && xn.ValueKind == JsonValueKind.String ? xn.GetString() : null;
            if (string.IsNullOrEmpty(anim) || string.IsNullOrEmpty(xmlName)) continue;
            int fps = a.TryGetProperty("fps", out var f) && f.ValueKind == JsonValueKind.Number ? (int)f.GetDouble() : 24;
            yield return new SkinAnim(anim, xmlName, fps);
        }
    }

    private static float ReadFloat(JsonElement root, string key, float fallback)
        => root.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : fallback;

    /// <summary>arrowRGB: [{ r, g, b }] per lane; FlxColor written as a number (ARGB) or a string.</summary>
    private static Color[,] ReadColors(JsonElement root)
    {
        var result = new Color[4, 3];
        for (int lane = 0; lane < 4; lane++)
            for (int c = 0; c < 3; c++)
                result[lane, c] = FromRgb(DefaultRgb[lane, c]);

        if (!root.TryGetProperty("arrowRGB", out var arr) || arr.ValueKind != JsonValueKind.Array) return result;
        int lane2 = 0;
        foreach (var entry in arr.EnumerateArray())
        {
            if (lane2 >= 4) break;
            if (entry.ValueKind == JsonValueKind.Object)
            {
                string[] keys = { "r", "g", "b" };
                for (int c = 0; c < 3; c++)
                    if (entry.TryGetProperty(keys[c], out var v) && TryReadFlxColor(v, out var col))
                        result[lane2, c] = col;
            }
            lane2++;
        }
        return result;
    }

    private static bool TryReadFlxColor(JsonElement v, out Color color)
    {
        color = Color.White;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out long n))
        {
            color = FromRgb((uint)(n & 0xFFFFFF)); // ARGB int (Haxe may write it signed)
            return true;
        }
        if (v.ValueKind == JsonValueKind.String)
        {
            string s = (v.GetString() ?? "").Trim();
            if (s.StartsWith("#")) s = s[1..];
            else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if (s.Length == 8) s = s[2..]; // AARRGGBB
            if (s.Length == 6 && uint.TryParse(s, System.Globalization.NumberStyles.HexNumber, null, out uint rgb))
            {
                color = FromRgb(rgb);
                return true;
            }
        }
        return FmmNoteSystem.TryReadColor(v, out color);
    }

    private static Color FromRgb(uint rgb) => new((int)(rgb >> 16) & 0xFF, (int)(rgb >> 8) & 0xFF, (int)rgb & 0xFF);

    /// <summary>skin.json next to the NMV JSON can still set opacity, scales and X/O tints.</summary>
    private static void ApplySkinJson(string folderPath, NoteStyle style)
    {
        string path = CaseInsensitivePaths.Find(folderPath, "skin.json");
        if (!File.Exists(path)) return;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            style.ReadOpacity(root);
            if (root.TryGetProperty("noteScale", out var ns) && ns.ValueKind == JsonValueKind.Number) style.NoteScale = ns.GetSingle();
            if (root.TryGetProperty("receptorScale", out var rs) && rs.ValueKind == JsonValueKind.Number) style.ReceptorScale = rs.GetSingle();
            if (root.TryGetProperty("tintNegative", out var tn) && FmmNoteSystem.TryReadColor(tn, out var neg)) style.TintNegative = neg;
            if (root.TryGetProperty("tintPositive", out var tp) && FmmNoteSystem.TryReadColor(tp, out var pos)) style.TintPositive = pos;
            if (root.TryGetProperty("strumColor", out var sc) && FmmNoteSystem.TryReadColor(sc, out var strum)) style.CustomStrumColor = strum;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[NMV] skin.json parse error in {folderPath}: {ex.Message}");
        }
    }

    // ── Atlas ────────────────────────────────────────────────────────────────

    private static string? FindAtlas(string folderPath, string texture)
    {
        string rel = texture.Replace('\\', '/').Trim('/');
        string file = rel.Split('/').Last();
        string[] candidates = { rel + ".png", "images/" + rel + ".png", file + ".png", "images/" + file + ".png" };
        foreach (string c in candidates)
        {
            string? p = CaseInsensitivePaths.ResolveRelative(folderPath, c);
            if (p != null && CaseInsensitivePaths.Sibling(p, ".xml") != null) return p;
        }
        return null;
    }

    /// <summary>Flixel addAnimByPrefix(anim, xmlName + "0"); plain prefix as a fallback.</summary>
    private static List<AtlasFrame> Frames(TextureAtlas atlas, string xmlName)
    {
        var frames = atlas.GetFrames(xmlName + "0");
        return frames.Count > 0 ? frames : atlas.GetFrames(xmlName);
    }

    private static AtlasFrame? First(TextureAtlas atlas, string xmlName)
    {
        var frames = Frames(atlas, xmlName);
        return frames.Count > 0 ? frames[0] : null;
    }

    /// <summary>
    /// RGBShader: newColor.rgb = min(c.r·R + c.g·G + c.b·B, 1), alpha kept. Applied to the pixels as
    /// stored; when they are premultiplied, results are kept ≤ alpha so they stay valid.
    /// </summary>
    private static AtlasFrame Recolor(GraphicsDevice gd, AtlasFrame frame, Color[,] rgb, int lane)
    {
        var src = frame.Source;
        var px = new Color[src.Width * src.Height];
        frame.Texture.GetData(0, src, px, 0, px.Length);

        bool premultiplied = true;
        foreach (var c in px)
            if (c.R > c.A || c.G > c.A || c.B > c.A) { premultiplied = false; break; }

        Color R = rgb[lane, 0], G = rgb[lane, 1], B = rgb[lane, 2];
        for (int i = 0; i < px.Length; i++)
        {
            var c = px[i];
            if (c.A == 0) continue;
            int cap = premultiplied ? c.A : 255;
            int r = (c.R * R.R + c.G * G.R + c.B * B.R) / 255;
            int g = (c.R * R.G + c.G * G.G + c.B * B.G) / 255;
            int b = (c.R * R.B + c.G * G.B + c.B * B.B) / 255;
            px[i] = new Color(Math.Min(r, cap), Math.Min(g, cap), Math.Min(b, cap), c.A);
        }

        var baked = new Texture2D(gd, src.Width, src.Height);
        baked.SetData(px);
        return new AtlasFrame
        {
            Texture = baked,
            Source = new Rectangle(0, 0, src.Width, src.Height),
            OffsetX = frame.OffsetX,
            OffsetY = frame.OffsetY,
            FrameW = frame.FrameW,
            FrameH = frame.FrameH,
            Rotated = frame.Rotated, // pixels are copied as stored, so a rotated frame stays rotated
            Name = frame.Name,
        };
    }
}
