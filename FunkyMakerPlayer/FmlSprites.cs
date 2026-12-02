using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Png;
using SixLabors.ImageSharp.PixelFormats;

namespace FunkyMakerPlayer;

/// <summary>
/// PROVISIONAL reader for the sprites of .FML levels (FMM's new format, "fml-sprites"). Written from a
/// single sample of the JSON, without a specification, so parts of it are guesses (marked GUESS).
///
/// What we assume:
///   • sprites/ has no sub-folders: one JSON (format "fml-sprites") plus the atlas pages (0.png, 1.png…).
///   • atlas.pages: shared PNG sheets. regions[]: trimmed rectangles in a page, never rotated.
///   • A frame is a canvas of frameWidth×frameHeight; its region is drawn at (x, y) inside it.
///     Several frames may use the same region; "region": null is an empty frame.
///   • origin = the current sprite.json "offset"; speed.mode "beats" / "fps" = spd_fps false / true;
///     filter "linear" = bilinear.
///   • An .FML level only has this format (never also sprites/&lt;name&gt;/sprite.json).
///
/// How the player uses it:
///   • Playing (<see cref="Load"/> + <see cref="CreateSpriteEntries"/>): the level keeps the atlas
///     (<see cref="FnmmLevel.Fml"/>); its sprites have empty strips and FnmmSceneRenderer uploads each page
///     once and draws every frame straight from it (<see cref="BuildFrameRects"/>, packed-atlas mode of
///     SpriteAnimator). Only .FML levels take this path.
///   • Editing / saving / importing a character (<see cref="FnmmLevel.EnsureSpriteStrips"/>): the strips
///     are built (one horizontal strip PNG per animation, sprite type 0) and the level becomes a
///     current-format one. Freeplay icons read single strips through <see cref="ReadVirtual"/>.
/// </summary>
public sealed class FmlSprites : IDisposable
{
    public const string FormatId = "fml-sprites";

    /// <summary>
    /// GUESS: atlas.quality is a scale factor of the pages (0.5 = pages stored at half size). Regions are
    /// read in page pixels and frames, origins and frame sizes in original pixels, so the strip is built at
    /// the page's resolution and drawn larger (scale / quality). Set to false if quality turns out to be
    /// something else (e.g. compression quality), and it will be ignored.
    /// </summary>
    private const bool QualityIsScale = true;

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    private static readonly PngEncoder _png = new() { CompressionLevel = PngCompressionLevel.BestSpeed };

    private readonly Manifest _m;
    private Func<string, byte[]?> _read;
    private readonly Dictionary<int, Image<Rgba32>?> _pages = new();

    /// <summary>Page PNGs read into memory by <see cref="Load"/> (index = page), so the level owns them.</summary>
    private List<byte[]?>? _pageBytes;
    private bool _released;

    /// <summary>Frame lists handed out by <see cref="CreateSpriteEntries"/>: a level sprite whose list is
    /// still one of these comes from the atlas (an editor that replaced it has its own strips).</summary>
    private readonly Dictionary<string, List<byte[]>> _owned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>File name of the manifest inside sprites/ (e.g. "sprites.json").</summary>
    public string ManifestName { get; }

    public IEnumerable<string> SpriteNames => _m.Sprites.Keys;

    private float Quality => QualityIsScale && _m.Atlas?.Quality is > 0f and < 1f ? _m.Atlas.Quality.Value : 1f;

    private FmlSprites(Manifest m, string manifestName, Func<string, byte[]?> read)
    {
        _m = m;
        ManifestName = manifestName;
        _read = read;
    }

    /// <summary>
    /// Looks for an fml-sprites manifest among the files directly inside sprites/ (<paramref name="spritesFiles"/>,
    /// names relative to sprites/) and returns it, or null if there is none. <paramref name="read"/> reads a
    /// file by its name relative to sprites/ (null when missing). "sprites.json" is tried first.
    /// </summary>
    public static FmlSprites? TryOpen(IEnumerable<string> spritesFiles, Func<string, byte[]?> read)
    {
        var jsons = spritesFiles
            .Where(f => !f.Contains('/') && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f.Equals("sprites.json", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase);
        foreach (var name in jsons)
        {
            var m = TryParse(read(name));
            if (m != null)
            {
                Console.WriteLine($"[FmlSprites] fml-sprites v{m.Version} found: sprites/{name} " +
                                  $"({m.Sprites.Count} sprites, {m.Atlas?.Pages.Count ?? 0} pages, {m.Regions.Count} regions)");
                return new FmlSprites(m, name, read);
            }
        }
        return null;
    }

    private static Manifest? TryParse(byte[]? utf8)
    {
        if (utf8 == null || utf8.Length == 0) return null;
        try
        {
            using var sr = new StreamReader(new MemoryStream(utf8)); // drops a BOM
            string text = sr.ReadToEnd();
            if (!text.Contains(FormatId, StringComparison.OrdinalIgnoreCase)) return null;
            var m = JsonSerializer.Deserialize<Manifest>(text, _json);
            return m != null && string.Equals(m.Format, FormatId, StringComparison.OrdinalIgnoreCase) ? m : null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FmlSprites] Invalid fml-sprites manifest: {ex.Message}");
            return null;
        }
    }

    // ── Atlas used directly (how a loaded .FML level is drawn) ──────────────

    /// <summary>
    /// <see cref="TryOpen"/> plus reading every page into memory, for a level that keeps the atlas:
    /// the archive can be closed afterwards. Null if sprites/ has no fml-sprites manifest.
    /// </summary>
    public static FmlSprites? Load(IEnumerable<string> spritesFiles, Func<string, byte[]?> read)
    {
        var fml = TryOpen(spritesFiles, read);
        if (fml == null) return null;
        var pages = fml._m.Atlas?.Pages ?? new List<PageDef>();
        var bytes = new List<byte[]?>(pages.Count);
        for (int i = 0; i < pages.Count; i++)
        {
            byte[]? b = read(PageFile(pages[i], i));
            if (b == null || b.Length == 0) Console.WriteLine($"[FmlSprites] Page {PageFile(pages[i], i)} is missing");
            bytes.Add(b is { Length: > 0 } ? b : null);
        }
        fml._pageBytes = bytes;
        fml._read = name =>
        {
            for (int i = 0; i < pages.Count; i++)
                if (string.Equals(PageFile(pages[i], i), name, StringComparison.OrdinalIgnoreCase)) return bytes[i];
            return null;
        };
        return fml;
    }

    public int PageCount => _m.Atlas?.Pages.Count ?? 0;

    /// <summary>Page <paramref name="index"/> as PNG bytes (after <see cref="Load"/>), or null if missing or released.</summary>
    public byte[]? GetPageBytes(int index) =>
        _pageBytes != null && index >= 0 && index < _pageBytes.Count ? _pageBytes[index] : null;

    /// <summary>Drops the page PNGs once they are on the GPU (phones). The strips can't be built afterwards.</summary>
    public void ReleasePageBytes()
    {
        if (_pageBytes == null) return;
        _released = true;
        for (int i = 0; i < _pageBytes.Count; i++) _pageBytes[i] = null;
    }

    /// <summary>
    /// Every sprite as level entries without pixels: the definition plus one empty strip per animation.
    /// The renderer draws them from the pages (<see cref="BuildFrameRects"/>); <see cref="FillStrips"/>
    /// builds the strips when something needs the current format (editors, saving).
    /// </summary>
    public Dictionary<string, (FnmmSprite Def, List<byte[]> Frames)> CreateSpriteEntries()
    {
        var result = new Dictionary<string, (FnmmSprite, List<byte[]>)>(StringComparer.OrdinalIgnoreCase);
        _owned.Clear();
        foreach (var name in _m.Sprites.Keys)
        {
            var def = BuildDef(name);
            var frames = Enumerable.Range(0, def.Data.Count).Select(_ => Array.Empty<byte>()).ToList();
            _owned[name] = frames;
            result[name] = (def, frames);
        }
        return result;
    }

    /// <summary>True when the level sprite (<paramref name="name"/>, <paramref name="frames"/>) is still the one from the atlas.</summary>
    public bool Owns(string name, List<byte[]> frames) =>
        _owned.TryGetValue(name, out var mine) && ReferenceEquals(mine, frames);

    /// <summary>
    /// Frames of an animation as rectangles in the pages (AtlasIndex = page), in page pixels like the
    /// definition from <see cref="BuildDef"/> (origin × quality). An empty frame has width 0.
    /// </summary>
    public List<AtlasPacker.FrameRect> BuildFrameRects(string sprite, int anim)
    {
        var rects = new List<AtlasPacker.FrameRect>();
        var s = FindSprite(sprite);
        if (s == null || anim < 0 || anim >= s.Animations.Count) return rects;
        var a = s.Animations[anim];
        float q = Quality;
        int fw = Math.Max(1, (int)Math.Ceiling(a.FrameWidth * q));
        int fh = Math.Max(1, (int)Math.Ceiling(a.FrameHeight * q));
        foreach (var fr in a.Frames)
        {
            if (fr?.Region is int ri && ri >= 0 && ri < _m.Regions.Count)
            {
                var r = _m.Regions[ri];
                rects.Add(new AtlasPacker.FrameRect(r.X, r.Y, r.Width, r.Height, r.Page,
                    (int)Math.Round(fr.X * q), (int)Math.Round(fr.Y * q), fw, fh));
            }
            else rects.Add(new AtlasPacker.FrameRect(0, 0, 0, 0, 0, 0, 0, fw, fh));
        }
        if (rects.Count == 0) rects.Add(new AtlasPacker.FrameRect(0, 0, 0, 0, 0, 0, 0, fw, fh));
        return rects;
    }

    /// <summary>
    /// Builds the strips of every sprite of <paramref name="sprites"/> that still comes from the atlas,
    /// in place (same lists), so the level becomes a current-format level. False if the pages were released.
    /// </summary>
    public bool FillStrips(Dictionary<string, (FnmmSprite Def, List<byte[]> Frames)> sprites)
    {
        if (_released) return false;
        try
        {
            foreach (var (name, (_, frames)) in sprites)
            {
                if (!Owns(name, frames)) continue;
                for (int a = 0; a < frames.Count; a++)
                    frames[a] = BuildStripPng(name, a) ?? Array.Empty<byte>();
            }
            _owned.Clear();
            return true;
        }
        finally { Dispose(); }
    }

    private static string PageFile(PageDef page, int index)
    {
        string file = (page.File ?? $"{index}.png").Replace('\\', '/');
        return file.StartsWith("sprites/", StringComparison.OrdinalIgnoreCase) ? file["sprites/".Length..] : file;
    }

    // ── Conversion to the current format ────────────────────────────────────

    /// <summary>Every sprite as (sprite.json definition, one strip PNG per animation).</summary>
    public Dictionary<string, (FnmmSprite Def, List<byte[]> Frames)> BuildAll(Action<float>? progress = null)
    {
        var result = new Dictionary<string, (FnmmSprite, List<byte[]>)>(StringComparer.OrdinalIgnoreCase);
        int i = 0, total = Math.Max(1, _m.Sprites.Count);
        foreach (var name in _m.Sprites.Keys)
        {
            progress?.Invoke(i++ / (float)total);
            var def = BuildDef(name);
            var strips = new List<byte[]>();
            for (int a = 0; a < def.Data.Count; a++)
                strips.Add(BuildStripPng(name, a) ?? Array.Empty<byte>());
            result[name] = (def, strips);
        }
        return result;
    }

    /// <summary>The sprite as a current sprite.json (type 0: one strip per animation), or null if unknown.</summary>
    public FnmmSprite? TryBuildDef(string sprite) => FindSprite(sprite) != null ? BuildDef(sprite) : null;

    private FnmmSprite BuildDef(string sprite)
    {
        var s = FindSprite(sprite)!;
        float q = Quality;
        var def = new FnmmSprite { Type = 0 };
        foreach (var a in s.Animations)
        {
            var origin = a.Origin ?? new Point2();
            var data = new SpriteAnimData
            {
                Bilinear = !IsNearest(a.Filter),
                Loop = a.Loop ?? true,
                Num = Math.Max(1, a.Frames.Count),
                Spd = a.Speed?.Value ?? 1f,
                SpdFps = string.Equals(a.Speed?.Mode, "fps", StringComparison.OrdinalIgnoreCase),
                // Strip pixels are page pixels: the origin moves with them, the scale makes up for it.
                Offset = new Vec2 { X = origin.X * q, Y = origin.Y * q },
                Scale = (a.Scale ?? 1f) / q,
            };
            if (!string.IsNullOrEmpty(a.Name))
            {
                data.Extra ??= new Dictionary<string, JsonElement>();
                data.Extra["name"] = JsonSerializer.SerializeToElement(a.Name);
            }
            def.Data.Add(data);
        }
        return def;
    }

    /// <summary>
    /// Animation <paramref name="anim"/> of <paramref name="sprite"/> as a horizontal strip PNG
    /// (frames side by side, each frameWidth×frameHeight scaled by quality), or null if unknown.
    /// </summary>
    public byte[]? BuildStripPng(string sprite, int anim)
    {
        var s = FindSprite(sprite);
        if (s == null || anim < 0 || anim >= s.Animations.Count) return null;
        var a = s.Animations[anim];
        float q = Quality;
        int frameCount = Math.Max(1, a.Frames.Count);
        int fw = Math.Max(1, (int)Math.Ceiling(a.FrameWidth * q));
        int fh = Math.Max(1, (int)Math.Ceiling(a.FrameHeight * q));

        using var strip = new Image<Rgba32>(fw * frameCount, fh);
        for (int f = 0; f < a.Frames.Count; f++)
        {
            var fr = a.Frames[f];
            if (fr?.Region is not int ri || ri < 0 || ri >= _m.Regions.Count) continue; // empty frame
            var r = _m.Regions[ri];
            var page = GetPage(r.Page);
            if (page == null) continue;
            int dx = f * fw + (int)Math.Round(fr.X * q);
            int dy = (int)Math.Round(fr.Y * q);
            CopyRect(page, r.X, r.Y, r.Width, r.Height, strip, dx, dy, f * fw, fw);
        }

        using var ms = new MemoryStream();
        strip.Save(ms, _png);
        return ms.ToArray();
    }

    /// <summary>Copies a page rectangle into the strip, clipped to the page and to frame column [colX, colX+colW).</summary>
    private static void CopyRect(Image<Rgba32> page, int sx, int sy, int w, int h,
                                 Image<Rgba32> strip, int dx, int dy, int colX, int colW)
    {
        // Clip against the source page
        if (sx < 0) { w += sx; dx -= sx; sx = 0; }
        if (sy < 0) { h += sy; dy -= sy; sy = 0; }
        w = Math.Min(w, page.Width - sx);
        h = Math.Min(h, page.Height - sy);
        // Clip against this frame's column of the strip (a region never bleeds into the next frame)
        if (dx < colX) { int c = colX - dx; w -= c; sx += c; dx = colX; }
        if (dy < 0) { h += dy; sy -= dy; dy = 0; }
        w = Math.Min(w, colX + colW - dx);
        h = Math.Min(h, strip.Height - dy);
        if (w <= 0 || h <= 0) return;

        page.ProcessPixelRows(strip, (src, dst) =>
        {
            for (int y = 0; y < h; y++)
                src.GetRowSpan(sy + y).Slice(sx, w).CopyTo(dst.GetRowSpan(dy + y).Slice(dx, w));
        });
    }

    private Image<Rgba32>? GetPage(int index)
    {
        if (_pages.TryGetValue(index, out var img)) return img;
        img = null;
        var pages = _m.Atlas?.Pages;
        if (pages != null && index >= 0 && index < pages.Count)
        {
            string file = PageFile(pages[index], index);
            byte[]? bytes = _read(file);
            if (bytes != null && bytes.Length > 0)
            {
                try { img = Image.Load<Rgba32>(bytes); }
                catch (Exception ex) { Console.WriteLine($"[FmlSprites] Page {file} could not be read: {ex.Message}"); }
            }
            else Console.WriteLine($"[FmlSprites] Page {file} is missing");
        }
        _pages[index] = img;
        return img;
    }

    private SpriteDef? FindSprite(string name)
    {
        if (_m.Sprites.TryGetValue(name, out var s)) return s;
        foreach (var (k, v) in _m.Sprites)
            if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    private static bool IsNearest(string? filter) =>
        filter != null && (filter.Equals("nearest", StringComparison.OrdinalIgnoreCase) ||
                           filter.Equals("point", StringComparison.OrdinalIgnoreCase) ||
                           filter.Equals("none", StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        foreach (var img in _pages.Values) img?.Dispose();
        _pages.Clear();
    }

    /// <summary>
    /// For <see cref="FnmmLoader.WithLevelFiles"/>: serves "sprites/&lt;name&gt;/sprite.json" and
    /// "sprites/&lt;name&gt;/&lt;n&gt;.png" of an .FML level as if it were in the current format. Null if
    /// <paramref name="rel"/> is not one of those paths.
    /// </summary>
    public byte[]? ReadVirtual(string rel)
    {
        var parts = rel.Replace('\\', '/').Split('/');
        if (parts.Length != 3 || !parts[0].Equals("sprites", StringComparison.OrdinalIgnoreCase)) return null;
        if (parts[2].Equals("sprite.json", StringComparison.OrdinalIgnoreCase))
        {
            var def = TryBuildDef(parts[1]);
            return def == null ? null : JsonSerializer.SerializeToUtf8Bytes(def);
        }
        if (parts[2].EndsWith(".png", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(Path.GetFileNameWithoutExtension(parts[2]), out int anim))
            return BuildStripPng(parts[1], anim);
        return null;
    }

    // ── JSON model ──────────────────────────────────────────────────────────

    private sealed class Manifest
    {
        public string? Format { get; set; }
        public int Version { get; set; }
        public AtlasDef? Atlas { get; set; }
        public List<RegionDef> Regions { get; set; } = new();
        public Dictionary<string, SpriteDef> Sprites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class AtlasDef
    {
        public int MaxPageSize { get; set; }
        public int Padding { get; set; }
        public float? Quality { get; set; }
        public List<PageDef> Pages { get; set; } = new();
    }

    private sealed class PageDef
    {
        public string? File { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class RegionDef
    {
        public int Page { get; set; }
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
    }

    private sealed class SpriteDef
    {
        public List<AnimDef> Animations { get; set; } = new();
    }

    private sealed class AnimDef
    {
        public string? Name { get; set; }
        public int FrameWidth { get; set; }
        public int FrameHeight { get; set; }
        public Point2? Origin { get; set; }
        public float? Scale { get; set; }
        public SpeedDef? Speed { get; set; }
        public bool? Loop { get; set; }
        public string? Filter { get; set; }
        public List<FrameDef?> Frames { get; set; } = new();
    }

    private sealed class Point2
    {
        public float X { get; set; }
        public float Y { get; set; }
    }

    private sealed class SpeedDef
    {
        public string? Mode { get; set; }
        public float Value { get; set; } = 1f;
    }

    private sealed class FrameDef
    {
        public int? Region { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
    }
}
