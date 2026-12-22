using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace FunkyMakerPlayer.Editors;

/// <summary>
/// Tools screen that exports a .fnmm / .fmp / .fml level to a V-Slice mod .zip
/// with a live progress bar and a jumping, spinning, exploding AnkushCat animation.
/// </summary>
public sealed class VSliceExportScreen : IEditor
{
    private readonly GraphicsDevice _gd;
    private readonly Texture2D _pixel;
    private readonly SpriteFont? _font;
    private readonly FontRenderer? _fontRenderer;
    private readonly Texture2D? _catTex;
    private readonly string _levelPath;
    private readonly string _levelName;

    private volatile float _progress;
    private volatile string _step = "Cargando nivel...";
    private volatile bool _done;
    private volatile string? _error;
    private volatile string? _outputPath;

    private readonly CancellationTokenSource _cancel = new();

    private float _time;
    private float _burstTimer;
    private float _inputCooldown = 0.25f;
    private KeyboardState _prevKb;
    private readonly Random _rng = new();

    private struct CatBurst
    {
        public float X, Y, Vx, Vy, Rot, VRot, Scale, Life, MaxLife;
    }

    private readonly List<CatBurst> _bursts = new();

    public bool BackPressed { get; private set; }
    public bool IsModified => false;

    public VSliceExportScreen(
        GraphicsDevice gd,
        Texture2D pixel,
        SpriteFont? font,
        FontRenderer? fontRenderer,
        Texture2D? catTex,
        string levelPath)
    {
        _gd = gd;
        _pixel = pixel;
        _font = font;
        _fontRenderer = fontRenderer;
        _catTex = catTex;
        _levelPath = levelPath;
        _levelName = Path.GetFileNameWithoutExtension(levelPath);
        _prevKb = LayoutKeyboard.GetState();

        StartExport();
    }

    private void StartExport()
    {
        Task.Run(() =>
        {
            try
            {
                _progress = 0.04f;
                _step = "Leyendo archivos del nivel...";
                var level = FnmmLoader.Load(_levelPath, (p, msg) =>
                {
                    _progress = 0.04f + Math.Clamp(p, 0f, 1f) * 0.24f;
                    _step = string.IsNullOrEmpty(msg) ? "Cargando sprites y chart..." : msg;
                }, chartOnly: false);

                string modsDir = PlatformPaths.GetModsBasePath();
                string parentDir = Path.GetDirectoryName(modsDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) ?? modsDir;
                string outDir = Path.Combine(parentDir, "vslice_exports");
                Directory.CreateDirectory(outDir);
                string outPath = Path.Combine(outDir, VSliceExporter.GetModFileName(level, _levelName));
                VSliceExporter.ExportZipToFile(level, outPath, _levelName, (p, msg) =>
                {
                    _progress = 0.28f + Math.Clamp(p, 0f, 1f) * 0.71f;
                    _step = msg;
                }, _cancel.Token);

                _outputPath = outPath;
                _progress = 1f;
                _step = "¡Listo! Copia el .zip a mods/ sin descomprimir";
                _done = true;

#if !ANDROID
                PlatformShare.Reveal(outPath);
#endif
            }
            catch (OperationCanceledException) { } // ESC: the screen is already gone
            catch (Exception ex)
            {
                _error = ex.Message;
                _step = "Error al exportar.";
                _done = true;
            }
        });
    }

    public void Update(float dt, KeyboardState kb)
    {
        _time += dt;
        if (_inputCooldown > 0f) _inputCooldown -= dt;

        // Spawn mini exploding AnkushCat bursts every ~0.35s while exporting (and a big one on finish)
        _burstTimer += dt;
        if ((!_done && _burstTimer >= 0.35f) || (_done && _bursts.Count == 0 && _time < 10f))
        {
            _burstTimer = 0f;
            int count = _done ? 18 : 6;
            for (int i = 0; i < count; i++)
            {
                float ang = (float)(_rng.NextDouble() * Math.PI * 2.0);
                float spd = 140f + (float)_rng.NextDouble() * 240f;
                _bursts.Add(new CatBurst
                {
                    X = 0f,
                    Y = 0f,
                    Vx = MathF.Cos(ang) * spd,
                    Vy = MathF.Sin(ang) * spd - 90f,
                    Rot = (float)(_rng.NextDouble() * Math.PI * 2.0),
                    VRot = ((float)_rng.NextDouble() - 0.5f) * 18f,
                    Scale = 0.0001f,
                    Life = 0f,
                    MaxLife = 0.75f + (float)_rng.NextDouble() * 0.45f
                });
            }
        }

        for (int i = _bursts.Count - 1; i >= 0; i--)
        {
            var b = _bursts[i];
            b.Life += dt;
            if (b.Life >= b.MaxLife)
            {
                _bursts.RemoveAt(i);
                continue;
            }
            float k = b.Life / b.MaxLife;
            b.X += b.Vx * dt;
            b.Y += b.Vy * dt;
            b.Vy += 320f * dt;
            b.Rot += b.VRot * dt;
            // Burst from 0.0001 up and explode down back to 0.0001
            b.Scale = k < 0.25f
                ? MathHelper.Lerp(0.0001f, 0.36f, k / 0.25f)
                : MathHelper.Lerp(0.36f, 0.0001f, (k - 0.25f) / 0.75f);
            _bursts[i] = b;
        }

        if (_inputCooldown <= 0f)
        {
            bool esc = kb.IsKeyDown(Keys.Escape) && !_prevKb.IsKeyDown(Keys.Escape);
            bool enter = kb.IsKeyDown(Keys.Enter) && !_prevKb.IsKeyDown(Keys.Enter);
            var mouse = Mouse.GetState();
            bool click = mouse.LeftButton == ButtonState.Pressed;

            if (esc || (_done && (enter || click)))
            {
                _cancel.Cancel();
                BackPressed = true;
            }
        }

        _prevKb = kb;
    }

    public void Draw(SpriteBatch sb, int sw, int sh)
    {
        float s = UiScale.FromScreen(sw, sh);
        sb.Draw(_pixel, new Rectangle(0, 0, sw, sh), new Color(10, 10, 18));

        int cardW = Math.Clamp((int)(sw * 0.54f), UiScale.Px(460, s), UiScale.Px(760, s));
        int cardH = UiScale.Px(340, s);
        int cx = (sw - cardW) / 2;
        int cy = (sh - cardH) / 2;

        Color accent = _error != null ? new Color(255, 80, 100) : (_done ? new Color(60, 235, 145) : new Color(0, 225, 255));
        sb.Draw(_pixel, new Rectangle(cx - 2, cy - 2, cardW + 4, cardH + 4), accent * 0.35f);
        sb.Draw(_pixel, new Rectangle(cx, cy, cardW, cardH), new Color(20, 19, 34));
        sb.Draw(_pixel, new Rectangle(cx, cy, cardW, UiScale.Px(4, s, 2)), accent);

        // Jumping, spinning & exploding AnkushCat!
        float catCenterX = sw / 2f;
        float jumpOffset = MathF.Abs(MathF.Sin(_time * 6.5f)) * UiScale.Px(26, s);
        float catCenterY = cy + UiScale.Px(88, s) - jumpOffset;

        if (_catTex != null)
        {
            var catOrigin = new Vector2(_catTex.Width / 2f, _catTex.Height / 2f);
            // Burst particles (0.0001 -> burst -> 0.0001)
            foreach (var b in _bursts)
            {
                float alpha = 1f - (b.Life / b.MaxLife);
                sb.Draw(_catTex, new Vector2(catCenterX + b.X, catCenterY + b.Y), null,
                    Color.White * alpha, b.Rot, catOrigin, b.Scale * s, SpriteEffects.None, 0f);
            }

            // Main jumping & spinning AnkushCat
            float mainScale = (90f / Math.Max(1, _catTex.Width)) * s * (1f + 0.08f * MathF.Sin(_time * 14f));
            float mainRot = _time * 6.2f;
            sb.Draw(_catTex, new Vector2(catCenterX, catCenterY), null,
                Color.White, mainRot, catOrigin, mainScale, SpriteEffects.None, 0f);
        }

        int titleFont = UiScale.FontPx(22, s);
        string title = "EXPORTAR A FNF V-SLICE (.ZIP)";
        var ts = Measure(title, titleFont);
        DrawStr(sb, title, new Vector2(cx + (cardW - ts.X) / 2f, cy + UiScale.Px(150, s)), new Color(255, 215, 0), titleFont);

        int nameFont = UiScale.FontPx(17, s);
        string nm = _levelName;
        var ns = Measure(nm, nameFont);
        DrawStr(sb, nm, new Vector2(cx + (cardW - ns.X) / 2f, cy + UiScale.Px(184, s)), Color.White, nameFont);

        int barW = cardW - UiScale.Px(72, s);
        int barH = UiScale.Px(14, s, 8);
        int barX = cx + UiScale.Px(36, s);
        int barY = cy + UiScale.Px(220, s);
        float p = Math.Clamp(_progress, 0f, 1f);
        sb.Draw(_pixel, new Rectangle(barX, barY, barW, barH), new Color(36, 35, 56));
        sb.Draw(_pixel, new Rectangle(barX, barY, (int)(barW * p), barH), accent);

        int stepFont = UiScale.FontPx(15, s);
        string stepText = _error != null ? $"Error: {_error}" : $"{_step} ({p * 100f:0}%)";
        float stepY = barY + barH + UiScale.Px(12, s);
        string line = "";
        foreach (var word in (stepText + " \n").Split(' '))
        {
            string longer = line.Length == 0 ? word : line + " " + word;
            if (word != "\n" && (line.Length == 0 || Measure(longer, stepFont).X <= cardW - UiScale.Px(40, s))) { line = longer; continue; }
            var ls = Measure(line, stepFont);
            DrawStr(sb, line, new Vector2(cx + (cardW - ls.X) / 2f, stepY), Color.White * 0.85f, stepFont);
            stepY += UiScale.Px(18, s);
            line = word;
        }

        string hint = _done
            ? (_outputPath != null ? $"Guardado en vslice_exports/{Path.GetFileName(_outputPath)}   |   ENTER / Click para volver" : "ENTER / Click para volver")
            : "ESC para cancelar y volver a Tools";
        int hintFont = UiScale.FontPx(13, s);
        var hs = Measure(hint, hintFont);
        DrawStr(sb, hint, new Vector2(cx + (cardW - hs.X) / 2f, cy + cardH - UiScale.Px(34, s)), Color.White * 0.55f, hintFont);
    }

    /// <summary>The game font has no accented letters: "música" was drawn as "m sica".</summary>
    private static string Plain(string text)
    {
        const string from = "áéíóúüñÁÉÍÓÚÜÑ", to = "aeiouunAEIOUUN";
        var chars = text.Replace("¡", "").Replace("¿", "").ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (from.IndexOf(chars[i]) is >= 0 and var k) chars[i] = to[k];
        return new string(chars);
    }

    private Vector2 Measure(string text, int px)
    {
        text = Plain(text);
        if (_fontRenderer != null) return _fontRenderer.MeasureString(text, px);
        if (_font != null) return _font.MeasureString(text) * (px / 20f);
        return new Vector2(text.Length * px * 0.5f, px);
    }

    private void DrawStr(SpriteBatch sb, string text, Vector2 pos, Color col, int px)
    {
        text = Plain(text);
        if (_fontRenderer != null) _fontRenderer.DrawString(sb, text, pos, col, px);
        else if (_font != null) sb.DrawString(_font, text, pos, col, 0f, Vector2.Zero, px / 20f, SpriteEffects.None, 0f);
    }
}
