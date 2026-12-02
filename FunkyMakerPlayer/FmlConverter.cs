using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace FunkyMakerPlayer;

/// <summary>
/// Fork: converts a current-format level (.FNMM / .FMP / .zip / .rar / folder) into the new .FML format
/// (atlas sprites, "fml-sprites", see <see cref="FmlSprites"/>), the way FMM packs it: every frame is
/// trimmed to its content, identical frames are stored once, and the regions are MaxRects-packed
/// (best short side fit, biggest first, no rotation) into pages of at most 4096 px with 2 px padding,
/// each page cropped to the area it uses. Everything but sprites/ is saved as it is by
/// <see cref="FnmmSaver"/>. Pages are drawn and written one at a time so a big level doesn't need all
/// of them in RAM at once. PROVISIONAL like the reader: it writes what <see cref="FmlSprites"/> reads.
/// </summary>
public static class FmlConverter
{
    private const int MaxPage = 4096, Pad = 2;
    private const string ManifestName = "sprites.json";

    /// <summary>True when the file or folder looks convertible (a Funky Maker level that isn't .FML yet).</summary>
    public static bool CanConvert(string path)
    {
        if (Osu.OsuLibrary.IsOsuChart(path)) return false;
        if (File.Exists(path)) return !string.Equals(Path.GetExtension(path), ".fml", StringComparison.OrdinalIgnoreCase);
        return Directory.Exists(path) && !IsFmlFolder(path);
    }

    /// <summary>An unpacked level folder whose sprites/ holds an .FML manifest.</summary>
    public static bool IsFmlFolder(string dir)
    {
        try
        {
            string sprites = CaseInsensitivePaths.FindDir(dir, "sprites");
            return Directory.Exists(sprites) && Directory.EnumerateFiles(sprites, "*.json").Any(f =>
            {
                try
                {
                    using var fs = File.OpenRead(f);
                    var buf = new byte[Math.Min(512, (int)fs.Length)];
                    int n = fs.Read(buf, 0, buf.Length);
                    return Encoding.UTF8.GetString(buf, 0, n).Contains(FmlSprites.FormatId, StringComparison.Ordinal);
                }
                catch { return false; }
            });
        }
        catch { return false; }
    }

    /// <summary>Where the converted level goes: next to the source, same name, ".fml" (never over another level).</summary>
    public static string DestinationFor(string source)
    {
        string full = Path.GetFullPath(source).TrimEnd('/', '\\');
        string dir = Path.GetDirectoryName(full) ?? ".";
        string stem = File.Exists(full) ? Path.GetFileNameWithoutExtension(full) : Path.GetFileName(full);
        string dest = Path.Combine(dir, stem + ".fml");
        for (int i = 1; File.Exists(dest) || Directory.Exists(dest); i++)
            dest = Path.Combine(dir, $"{stem} ({i}).fml");
        return dest;
    }

    /// <summary>
    /// Converts <paramref name="source"/> into a new .fml file next to it and returns its path. The
    /// source is left alone (the caller decides whether to delete it). Throws on failure, leaving no
    /// partial file behind.
    /// </summary>
    public static string Convert(string source, Action<float, string>? progress = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        progress?.Invoke(0f, "Leyendo el nivel...");
        var level = FnmmLoader.Load(source, (p, _) => progress?.Invoke(p * 0.15f, "Leyendo el nivel..."));
        if (level.Fml != null) throw new InvalidOperationException("El nivel ya esta en el formato nuevo.");

        // ── Pass 1: trim + hash every frame (in parallel, one strip decoded per worker) ──
        var jobs = new List<(string Sprite, int Anim)>();
        foreach (var (name, (def, _)) in level.Sprites)
            for (int a = 0; a < def.Data.Count; a++) jobs.Add((name, a));
        var results = new AnimScan?[jobs.Count];
        int done = 0;
        int workers = Environment.Is64BitProcess ? Math.Clamp(Environment.ProcessorCount / 2, 1, 4) : 1;
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = workers }, j =>
        {
            var (name, a) = jobs[j];
            var (def, frames) = level.Sprites[name];
            results[j] = ScanAnim(def.Data[a], frames, a);
            int d = System.Threading.Interlocked.Increment(ref done);
            if (d % 8 == 0 || d == jobs.Count)
                progress?.Invoke(0.15f + 0.40f * d / Math.Max(1, jobs.Count), $"Recortando sprites... {d}/{jobs.Count}");
        });

        // ── Merge: identical frames share one region ──
        var uniq = new List<(string Sprite, int Strip, int X, int Y, int W, int H)>();
        var dedup = new Dictionary<string, int>();
        var spritesJson = new Dictionary<string, object>();
        int totalFrames = 0;
        for (int j = 0; j < jobs.Count; j++)
        {
            var (name, a) = jobs[j];
            var d = level.Sprites[name].Def.Data[a];
            var scan = results[j]!;
            var frameList = new List<object>();
            foreach (var f in scan.Frames)
            {
                totalFrames++;
                if (f == null) { frameList.Add(new { region = (int?)null }); continue; }
                var fr = f.Value;
                if (!dedup.TryGetValue(fr.Key, out int ri))
                {
                    ri = uniq.Count;
                    uniq.Add((name, scan.Strip, fr.SrcX, fr.SrcY, fr.W, fr.H));
                    dedup[fr.Key] = ri;
                }
                frameList.Add(new { region = (int?)ri, x = fr.TrimX, y = fr.TrimY });
            }
            if (!spritesJson.TryGetValue(name, out var obj))
                spritesJson[name] = obj = new SpriteOut();
            ((SpriteOut)obj).animations.Add(new Dictionary<string, object?>
            {
                ["name"] = AnimName(d),
                ["frameWidth"] = scan.FrameW,
                ["frameHeight"] = scan.FrameH,
                ["origin"] = new { x = d.Offset.X, y = d.Offset.Y },
                ["scale"] = d.Scale,
                ["speed"] = new { mode = d.SpdFps ? "fps" : "beats", value = d.Spd },
                ["loop"] = d.Loop,
                ["filter"] = d.Bilinear ? "linear" : "nearest",
                ["frames"] = frameList,
            });
        }
        // Sprites without animations still exist in the level.
        foreach (var name in level.Sprites.Keys)
            if (!spritesJson.ContainsKey(name)) spritesJson[name] = new SpriteOut();
        progress?.Invoke(0.57f, "Empaquetando el atlas...");

        // ── Pass 2: MaxRects packing ──
        var bins = new List<MaxRectsBin>();
        var place = new (int Page, int X, int Y)[uniq.Count];
        foreach (int i in Enumerable.Range(0, uniq.Count)
                     .OrderByDescending(i => Math.Max(uniq[i].W, uniq[i].H)).ThenByDescending(i => uniq[i].W * uniq[i].H))
        {
            int w = uniq[i].W + Pad, h = uniq[i].H + Pad;
            if (w > MaxPage - Pad || h > MaxPage - Pad)
            {   // bigger than a page: a page of its own
                var big = new MaxRectsBin(w, h);
                big.Place(0, 0, w, h);
                bins.Add(big);
                place[i] = (bins.Count - 1, Pad, Pad);
                continue;
            }
            int best = -1, bx = 0, by = 0;
            long bestScore = long.MaxValue;
            for (int b = 0; b < bins.Count; b++)
                if (bins[b].Score(w, h, out int x, out int y, out long sc) && sc < bestScore) { best = b; bx = x; by = y; bestScore = sc; }
            if (best < 0)
            {
                bins.Add(new MaxRectsBin(MaxPage - Pad, MaxPage - Pad));
                best = bins.Count - 1;
                bins[best].Score(w, h, out bx, out by, out _);
            }
            bins[best].Place(bx, by, w, h);
            place[i] = (best, Pad + bx, Pad + by);
        }
        var pageSizes = bins.Select(b => (W: Math.Max(1, Pad + b.UsedW), H: Math.Max(1, Pad + b.UsedH))).ToList();

        var manifest = new
        {
            format = FmlSprites.FormatId,
            version = 1,
            atlas = new
            {
                maxPageSize = MaxPage,
                padding = Pad,
                quality = 1.0,
                pages = pageSizes.Select((p, i) => new { file = $"{i}.png", width = p.W, height = p.H }),
            },
            regions = uniq.Select((u, i) => new { page = place[i].Page, x = place[i].X, y = place[i].Y, width = u.W, height = u.H }),
            sprites = spritesJson,
        };
        string manifestJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true });

        // ── Pass 3: save; each page is drawn, written and freed in turn ──
        string dest = DestinationFor(source);
        try
        {
            FnmmSaver.Save(level, dest, zip =>
            {
                var entry = zip.CreateEntry($"sprites/{ManifestName}", CompressionLevel.Optimal);
                using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false))) w.Write(manifestJson);
                var byPage = Enumerable.Range(0, uniq.Count).GroupBy(i => place[i].Page).ToDictionary(g => g.Key, g => g.ToList());
                for (int pg = 0; pg < pageSizes.Count; pg++)
                {
                    progress?.Invoke(0.60f + 0.35f * pg / Math.Max(1, pageSizes.Count), $"Dibujando paginas del atlas... {pg + 1}/{pageSizes.Count}");
                    using var page = new Image<Rgba32>(pageSizes[pg].W, pageSizes[pg].H);
                    if (byPage.TryGetValue(pg, out var members))
                    {
                        foreach (var grp in members.GroupBy(i => (uniq[i].Sprite, uniq[i].Strip)))
                        {
                            using var strip = Image.Load<Rgba32>(level.Sprites[grp.Key.Sprite].Frames[grp.Key.Strip]);
                            foreach (int i in grp)
                            {
                                var u = uniq[i];
                                var (_, px, py) = place[i];
                                strip.ProcessPixelRows(page, (s, d) =>
                                {
                                    for (int y = 0; y < u.H; y++)
                                        s.GetRowSpan(u.Y + y).Slice(u.X, u.W).CopyTo(d.GetRowSpan(py + y).Slice(px, u.W));
                                });
                            }
                        }
                    }
                    // PNGs are already compressed: store them.
                    using var es = zip.CreateEntry($"sprites/{pg}.png", CompressionLevel.NoCompression).Open();
                    page.SaveAsPng(es);
                }
            });

            // Check it reads back as an .FML level with every sprite before the caller drops the original.
            progress?.Invoke(0.96f, "Comprobando el nivel convertido...");
            var back = FnmmLoader.Load(dest);
            try
            {
                if (back.Fml == null) throw new InvalidDataException("el nivel convertido no se lee como .FML");
                foreach (var name in level.Sprites.Keys)
                    if (!back.Sprites.TryGetValue(name, out var s) || !back.Fml.Owns(name, s.Frames))
                        throw new InvalidDataException($"falta el sprite {name} en el nivel convertido");
            }
            finally { back.Fml?.Dispose(); }
        }
        catch
        {
            try { if (File.Exists(dest)) File.Delete(dest); } catch { }
            throw;
        }

        long srcSize = SizeOf(source), dstSize = SizeOf(dest);
        Console.WriteLine($"[FmlConverter] {Path.GetFileName(source)} -> {Path.GetFileName(dest)}: {totalFrames} frames, " +
                          $"{uniq.Count} unique regions, {pageSizes.Count} pages ({string.Join(", ", pageSizes.Select(p => $"{p.W}x{p.H}"))}), " +
                          $"{srcSize / 1024} KB -> {dstSize / 1024} KB in {sw.ElapsedMilliseconds} ms");
        progress?.Invoke(1f, "Listo");
        return dest;
    }

    private static string? AnimName(SpriteAnimData d) =>
        d.Extra != null && d.Extra.TryGetValue("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;

    private static long SizeOf(string path)
    {
        try
        {
            if (File.Exists(path)) return new FileInfo(path).Length;
            if (Directory.Exists(path)) return new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        }
        catch { }
        return 0;
    }

    private sealed class SpriteOut
    {
        public List<Dictionary<string, object?>> animations { get; } = new();
    }

    private sealed record AnimScan(int Strip, int FrameW, int FrameH, List<FrameScan?> Frames);

    private readonly record struct FrameScan(int SrcX, int SrcY, int W, int H, int TrimX, int TrimY, string Key);

    /// <summary>The frames of one animation: trimmed rectangles in its strip plus a content key (null = empty frame).</summary>
    private static AnimScan ScanAnim(SpriteAnimData d, List<byte[]> frames, int anim)
    {
        int pi = Math.Min(anim, frames.Count - 1);
        int n = Math.Max(1, d.FrameCount);
        if (pi < 0 || frames[pi].Length == 0)
            return new AnimScan(-1, 1, 1, Enumerable.Repeat<FrameScan?>(null, n).ToList());

        using var strip = Image.Load<Rgba32>(frames[pi]);
        int fw = Math.Max(1, strip.Width / n), fh = strip.Height;
        var list = new List<FrameScan?>(n);
        var buf = new Rgba32[fw];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        for (int f = 0; f < n; f++)
        {
            int ox = f * fw;
            if (ox + fw > strip.Width) { list.Add(null); continue; }
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            strip.ProcessPixelRows(acc =>
            {
                for (int y = 0; y < fh; y++)
                {
                    var row = acc.GetRowSpan(y).Slice(ox, fw);
                    for (int x = 0; x < fw; x++)
                        if (row[x].A != 0)
                        {
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            maxY = y;
                        }
                }
            });
            if (maxX < 0) { list.Add(null); continue; }
            int w = maxX - minX + 1, h = maxY - minY + 1, sx = ox + minX, sy = minY;
            strip.ProcessPixelRows(acc =>
            {
                for (int y = 0; y < h; y++)
                {
                    var row = buf.AsSpan(0, w);
                    acc.GetRowSpan(sy + y).Slice(sx, w).CopyTo(row);
                    // fully transparent pixels compare equal whatever their RGB
                    for (int i = 0; i < w; i++) if (row[i].A == 0) row[i] = default;
                    hash.AppendData(MemoryMarshal.AsBytes(row));
                }
            });
            string key = $"{w}x{h}:" + System.Convert.ToHexString(hash.GetHashAndReset());
            list.Add(new FrameScan(sx, sy, w, h, minX, minY, key));
        }
        return new AnimScan(pi, fw, fh, list);
    }

    /// <summary>MaxRects bin (Jukka Jylanki), best short side fit, no rotation.</summary>
    private sealed class MaxRectsBin
    {
        private readonly List<(int X, int Y, int W, int H)> _free = new();
        public int UsedW, UsedH;

        public MaxRectsBin(int w, int h) => _free.Add((0, 0, w, h));

        public bool Score(int w, int h, out int bx, out int by, out long score)
        {
            bx = by = 0;
            score = long.MaxValue;
            bool ok = false;
            foreach (var r in _free)
            {
                if (r.W < w || r.H < h) continue;
                long shortSide = Math.Min(r.W - w, r.H - h), longSide = Math.Max(r.W - w, r.H - h);
                long sc = shortSide * 100000 + longSide;
                if (sc < score) { score = sc; bx = r.X; by = r.Y; ok = true; }
            }
            return ok;
        }

        public void Place(int x, int y, int w, int h)
        {
            UsedW = Math.Max(UsedW, x + w);
            UsedH = Math.Max(UsedH, y + h);
            var add = new List<(int X, int Y, int W, int H)>();
            for (int i = _free.Count - 1; i >= 0; i--)
            {
                var f = _free[i];
                if (x >= f.X + f.W || x + w <= f.X || y >= f.Y + f.H || y + h <= f.Y) continue;
                _free.RemoveAt(i);
                if (x > f.X) add.Add((f.X, f.Y, x - f.X, f.H));
                if (x + w < f.X + f.W) add.Add((x + w, f.Y, f.X + f.W - (x + w), f.H));
                if (y > f.Y) add.Add((f.X, f.Y, f.W, y - f.Y));
                if (y + h < f.Y + f.H) add.Add((f.X, y + h, f.W, f.Y + f.H - (y + h)));
            }
            // keep only maximal free rectangles
            foreach (var r in add)
                if (!_free.Any(o => Contains(o, r)))
                {
                    _free.RemoveAll(o => Contains(r, o));
                    _free.Add(r);
                }
        }

        private static bool Contains((int X, int Y, int W, int H) a, (int X, int Y, int W, int H) b) =>
            b.X >= a.X && b.Y >= a.Y && b.X + b.W <= a.X + a.W && b.Y + b.H <= a.Y + a.H;
    }
}
