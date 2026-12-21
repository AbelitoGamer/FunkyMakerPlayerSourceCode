using System;
using System.IO;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Color = Microsoft.Xna.Framework.Color;

namespace FunkyMakerPlayer;

/// <summary>
/// .FML atlas pages: PNG bytes → premultiplied <see cref="Color"/> pixels ready for <c>Texture2D.SetData</c>,
/// optionally scaled down (phones over their VRAM budget or GPU texture limit).
/// <para>
/// The scaling is an integer area average done row by row while the PNG is decoded. It replaced ImageSharp's
/// <c>Resize</c>, which took ~18 s per 4096² page on 32-bit Android (Mono, no SIMD; measured on the x86
/// emulator, far longer on a real ARM phone), so every .FML level sat frozen on the loading screen at 100 %.
/// On 32-bit processes the PNG itself is also streamed (<see cref="AtlasPacker.StreamPngRows"/>) instead of
/// decoding the whole page first (64 MB for a 4096² page).
/// </para>
/// </summary>
internal static class AtlasPageDecoder
{
    /// <summary>
    /// Decodes <paramref name="png"/> at <paramref name="scale"/> (≤ 1). <paramref name="onProgress"/> (0..1)
    /// is called on the calling thread about every 100 ms, so the loading screen can be redrawn meanwhile.
    /// </summary>
    public static (Color[] Pixels, int W, int H) Decode(byte[] png, float scale, Action<float>? onProgress = null)
    {
        if (!Environment.Is64BitProcess && AtlasPacker.TryGetStreamablePngSize(png, out int sw, out int sh))
        {
            try
            {
                return Run(sw, sh, scale, onProgress, sink => AtlasPacker.StreamPngRows(png, sink));
            }
            catch (OutOfMemoryException) { throw; }
            catch (Exception ex)
            {
                Console.WriteLine($"[FmlAtlas] Streaming PNG decode failed ({ex.Message}); using ImageSharp");
            }
        }

        using var ms = new MemoryStream(png, writable: false);
        var options = new SixLabors.ImageSharp.Formats.DecoderOptions { SkipMetadata = true };
        using var img = Image.Load<Rgba32>(options, ms);
        return Run(img.Width, img.Height, scale, onProgress, sink => img.ProcessPixelRows(acc =>
        {
            for (int y = 0; y < acc.Height; y++)
                sink(y, acc.GetRowSpan(y));
        }));
    }

    private static (Color[] Pixels, int W, int H) Run(int srcW, int srcH, float scale, Action<float>? onProgress,
        Action<AtlasPacker.PngRowHandler> readRows)
    {
        int dstW = srcW, dstH = srcH;
        if (scale < 1f)
        {
            dstW = Math.Max(1, (int)MathF.Round(srcW * scale));
            dstH = Math.Max(1, (int)MathF.Round(srcH * scale));
        }

        var pixels = new Color[dstW * dstH];
        var sw = System.Diagnostics.Stopwatch.StartNew();
        AreaDownscaler? down = dstW < srcW || dstH < srcH ? new AreaDownscaler(srcW, srcH, dstW, dstH, pixels) : null;

        readRows((y, row) =>
        {
            if (down != null) down.AddRow(y, row);
            else CopyRow(row, pixels, y * dstW, dstW);
            if (onProgress != null && sw.ElapsedMilliseconds >= 100)
            {
                onProgress((y + 1) / (float)srcH);
                sw.Restart();
            }
        });
        down?.Finish();
        return (pixels, dstW, dstH);
    }

    /// <summary>Same premultiply as <c>Color.FromNonPremultiplied</c> (truncating), so unscaled pages stay pixel-identical.</summary>
    private static void CopyRow(ReadOnlySpan<Rgba32> row, Color[] dst, int offset, int width)
    {
        for (int x = 0; x < width; x++)
        {
            var p = row[x];
            int a = p.A;
            if (a == 0) continue; // the array starts transparent
            dst[offset + x] = a == 255
                ? new Color(p.R, p.G, p.B, (byte)255)
                : new Color(p.R * a / 255, p.G * a / 255, p.B * a / 255, a);
        }
    }

    /// <summary>
    /// Box (area-average) downscale fed one source row at a time, in premultiplied alpha, with 8-bit fixed-point
    /// coverage weights. Every destination pixel's weights add up to exactly 256 per axis (they come from integer
    /// cumulative edges), so nothing gets brighter or darker. Holds only two destination rows of sums.
    /// </summary>
    private sealed class AreaDownscaler
    {
        private readonly int _srcW, _dstW, _dstH;
        private readonly int[] _xDst, _xW0, _xW1, _yDst, _yW0, _yW1;
        private readonly int[] _h;      // horizontal sums of the current source row (dstW × RGBA)
        private int[] _acc0, _acc1;     // weighted sums of destination rows _row and _row + 1
        private bool _used0, _used1;
        private int _row;
        private readonly Color[] _out;

        public AreaDownscaler(int srcW, int srcH, int dstW, int dstH, Color[] output)
        {
            _srcW = srcW; _dstW = dstW; _dstH = dstH; _out = output;
            _xDst = new int[srcW]; _xW0 = new int[srcW]; _xW1 = new int[srcW];
            _yDst = new int[srcH]; _yW0 = new int[srcH]; _yW1 = new int[srcH];
            BuildAxis(srcW, dstW, _xDst, _xW0, _xW1);
            BuildAxis(srcH, dstH, _yDst, _yW0, _yW1);
            _h = new int[dstW * 4];
            _acc0 = new int[dstW * 4];
            _acc1 = new int[dstW * 4];
        }

        /// <summary>
        /// Source pixel i covers [e(i), e(i+1)) in destination units × 256, e(i) = i·dst·256/src (integer). With
        /// dst ≤ src that is at most 256 wide, so it touches one destination pixel or two neighbours.
        /// </summary>
        private static void BuildAxis(int src, int dst, int[] d, int[] w0, int[] w1)
        {
            for (int i = 0; i < src; i++)
            {
                long e0 = (long)i * dst * 256 / src;
                long e1 = (long)(i + 1) * dst * 256 / src;
                int j = (int)(e0 >> 8);
                long edge = (long)(j + 1) << 8;
                d[i] = j;
                if (e1 <= edge) { w0[i] = (int)(e1 - e0); w1[i] = 0; }
                else { w0[i] = (int)(edge - e0); w1[i] = (int)(e1 - edge); }
            }
        }

        public void AddRow(int y, ReadOnlySpan<Rgba32> row)
        {
            int dy = _yDst[y];
            while (_row < dy) FlushRow();

            var h = _h;
            int minD = -1, maxD = -1;
            int n = Math.Min(_srcW, row.Length);
            for (int x = 0; x < n; x++)
            {
                var p = row[x];
                int a = p.A;
                if (a == 0) continue; // premultiplied: contributes nothing
                int r = p.R, g = p.G, b = p.B;
                if (a != 255) { r = r * a / 255; g = g * a / 255; b = b * a / 255; }

                int d = _xDst[x];
                int o = d << 2;
                int w = _xW0[x];
                h[o] += r * w; h[o + 1] += g * w; h[o + 2] += b * w; h[o + 3] += a * w;
                int w1 = _xW1[x];
                if (w1 != 0)
                {
                    h[o + 4] += r * w1; h[o + 5] += g * w1; h[o + 6] += b * w1; h[o + 7] += a * w1;
                    maxD = d + 1;
                }
                else maxD = d;
                if (minD < 0) minD = d;
            }
            if (minD < 0) return; // fully transparent row

            int wy0 = _yW0[y], wy1 = _yW1[y];
            var acc0 = _acc0;
            var acc1 = _acc1;
            int to = (maxD + 1) << 2;
            for (int i = minD << 2; i < to; i++)
            {
                int v = h[i];
                if (v == 0) continue;
                h[i] = 0;
                acc0[i] += v * wy0;
                if (wy1 != 0) acc1[i] += v * wy1;
            }
            _used0 = true;
            if (wy1 != 0) _used1 = true;
        }

        /// <summary>Writes destination row <see cref="_row"/> (sums are value × 65536) and moves on to the next.</summary>
        private void FlushRow()
        {
            if (_row >= _dstH) return;
            if (_used0)
            {
                var acc = _acc0;
                int baseIdx = _row * _dstW;
                for (int x = 0, o = 0; x < _dstW; x++, o += 4)
                {
                    int a = (acc[o + 3] + 32768) >> 16;
                    if (a == 0) { acc[o] = acc[o + 1] = acc[o + 2] = acc[o + 3] = 0; continue; }
                    int r = (acc[o] + 32768) >> 16;
                    int g = (acc[o + 1] + 32768) >> 16;
                    int b = (acc[o + 2] + 32768) >> 16;
                    _out[baseIdx + x] = new Color((uint)(r | (g << 8) | (b << 16) | (a << 24)));
                    acc[o] = acc[o + 1] = acc[o + 2] = acc[o + 3] = 0;
                }
            }
            (_acc0, _acc1) = (_acc1, _acc0);
            _used0 = _used1;
            _used1 = false;
            _row++;
        }

        public void Finish()
        {
            while (_row < _dstH) FlushRow();
        }
    }
}
