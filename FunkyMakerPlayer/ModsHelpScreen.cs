using System;
using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace FunkyMakerPlayer
{
    /// <summary>
    /// Android "FOLDER ACCESS" guide (title screen secondary button). Rewritten 2026-11-28 (fork):
    /// it was seven swipe pages of tiny centred text with no way back except the system gesture.
    /// Now one screen sized with <see cref="UiScale.FromScreen"/>: a Back button, three short steps
    /// and a big CHOOSE FOLDER button that opens the Android folder picker
    /// (<see cref="LaunchFolderPicker"/>, handled by Game1). Works by tap (UI/PointerInput) and keys
    /// (Escape / back gesture closes, Enter picks the folder).
    /// </summary>
    public class ModsHelpScreen
    {
        private readonly UiDraw _ui;
        private Rectangle _backBounds, _pickBounds, _doneBounds;
        private bool _backHover, _pickHover, _doneHover;
        private MouseState _prevMouse;
        private KeyboardState _prevKb;
        private float _openTime;

        public bool IsVisible { get; set; } = false;
        public bool LaunchFolderPicker { get; private set; } = false;

        private static readonly (string Title, string Body)[] Steps =
        {
            ("Put your mods in a folder",
             "Copy your mods to the phone, inside a folder that has a \"mods\" folder in it.\nExample: Documents/MyMods/mods"),
            ("Choose that folder",
             "Tap CHOOSE FOLDER and pick the folder that has \"mods\" inside (MyMods in the example)."),
            ("Allow access",
             "Tap \"Use this folder\" and then \"Allow\". The game copies everything into its own mods folder."),
        };

        public ModsHelpScreen(FontRenderer fontRenderer, Texture2D pixel)
        {
            _ui = new UiDraw(pixel, null, fontRenderer);
        }

        public void Show()
        {
            IsVisible = true;
            LaunchFolderPicker = false;
            _openTime = 0f;
            _prevMouse = PointerInput.GetState();
            _prevKb = LayoutKeyboard.GetState();
        }

        public void Hide() => IsVisible = false;

        public void Update(GameTime gameTime)
        {
            LaunchFolderPicker = false;
            if (!IsVisible) return;
            _openTime += (float)gameTime.ElapsedGameTime.TotalSeconds;

            var ms = PointerInput.GetState();
            var kb = LayoutKeyboard.GetState();
            if (!Game1.CanAcceptInput)
            {
                _prevMouse = Game1.NeutralMouseState(ms);
                _prevKb = kb;
                return;
            }

            _backHover = _backBounds.Contains(ms.Position);
            _pickHover = _pickBounds.Contains(ms.Position);
            bool clicked = _openTime > 0.15f &&
                           ms.LeftButton == ButtonState.Pressed && _prevMouse.LeftButton == ButtonState.Released;
            bool Pressed(Keys k) => kb.IsKeyDown(k) && !_prevKb.IsKeyDown(k);
            _prevMouse = ms;
            _prevKb = kb;

            // Import in progress / its summary (ModsImport): nothing to do while copying (leaving
            // the game would stop it), DONE / back closes the summary.
            if (ModsImport.NeedsScreen)
            {
                _doneHover = _doneBounds.Contains(ms.Position);
                if (!ModsImport.Running &&
                    (Pressed(Keys.Escape) || Pressed(Keys.Back) || Pressed(Keys.Enter) || (clicked && _doneHover)))
                {
                    UiSfx.Play(UiSound.Confirm);
                    ModsImport.Dismiss();
                    IsVisible = false;
                }
                return;
            }

            if (Pressed(Keys.Escape) || Pressed(Keys.Back) || (clicked && _backHover))
            {
                UiSfx.Play(UiSound.Back);
                IsVisible = false;
            }
            else if (Pressed(Keys.Enter) || (clicked && _pickHover))
            {
                UiSfx.Play(UiSound.Confirm);
                LaunchFolderPicker = true;
                IsVisible = false;
            }
        }

        public void Draw(SpriteBatch sb, int sw, int sh)
        {
            if (!IsVisible) return;
            float s = UiScale.FromScreen(sw, sh);
            Color accent = new Color(255, 68, 136);
            Color gold = new Color(255, 215, 0);
            Color green = new Color(70, 220, 140);

            _ui.Rect(sb, 0, 0, sw, sh, new Color(20, 18, 28));

            if (ModsImport.NeedsScreen)
            {
                DrawImport(sb, sw, sh, s, ModsImport.Get());
                return;
            }

            int margin = UiScale.Px(28, s);
            int top = UiScale.Px(20, s);

            // Back button (top left)
            int backH = UiScale.Px(44, s, 40);
            int backFont = UiScale.FontPx(17, s);
            string backLabel = PointerInput.BackLabel;
            int backW = (int)_ui.Measure(backLabel, backFont).X + UiScale.Px(36, s);
            _backBounds = new Rectangle(margin, top, backW, backH);
            _ui.Rect(sb, _backBounds, _backHover ? new Color(56, 48, 76) : new Color(34, 30, 48));
            Border(sb, _backBounds, _backHover ? accent : Color.White * 0.18f);
            _ui.CenterText(sb, backLabel, _backBounds, Color.White * (_backHover ? 1f : 0.88f), backFont);

            // Title, centred on the Back button's row
            int titleFont = UiScale.FontPx(34, s);
            const string title = "FOLDER ACCESS";
            var tsz = _ui.Measure(title, titleFont);
            float titleY = top + (backH - tsz.Y) / 2f;
            _ui.Text(sb, title, new Vector2((sw - tsz.X) / 2f, titleY), gold, titleFont);

            int subFont = UiScale.FontPx(17, s);
            const string sub = "Import a whole folder of mods at once";
            var subSz = _ui.Measure(sub, subFont);
            float subY = top + backH + UiScale.Px(10, s);
            _ui.Text(sb, sub, new Vector2((sw - subSz.X) / 2f, subY), Color.White * 0.6f, subFont);

            // Bottom: CHOOSE FOLDER button and the IMPORT FILE tip
            int tipFont = UiScale.FontPx(15, s);
            const string tip = "Only one level file? Use IMPORT FILE on the title screen instead.";
            var tipSz = _ui.Measure(tip, tipFont);
            float tipY = sh - UiScale.Px(18, s) - tipSz.Y;
            int pickH = UiScale.Px(62, s, 48);
            int pickW = Math.Min(UiScale.Px(420, s), sw - margin * 2);
            _pickBounds = new Rectangle((sw - pickW) / 2, (int)(tipY - UiScale.Px(14, s) - pickH), pickW, pickH);
            int glow = UiScale.Px(3, s, 2);
            _ui.Rect(sb, _pickBounds.X - glow, _pickBounds.Y - glow, _pickBounds.Width + glow * 2, _pickBounds.Height + glow * 2,
                green * (_pickHover ? 0.5f : 0.28f));
            _ui.Rect(sb, _pickBounds, _pickHover ? new Color(40, 150, 95) : new Color(30, 120, 78));
            _ui.CenterText(sb, "CHOOSE FOLDER", _pickBounds, Color.White, UiScale.FontPx(24, s));
            _ui.Text(sb, tip, new Vector2((sw - tipSz.X) / 2f, tipY), Color.White * 0.5f, tipFont);

            // Steps: side by side on a wide (landscape) screen, stacked otherwise
            float stepsTop = subY + subSz.Y + UiScale.Px(20, s);
            float stepsBottom = _pickBounds.Y - UiScale.Px(20, s);
            int gap = UiScale.Px(16, s);
            bool row = sw > sh;
            int n = Steps.Length;
            int areaW = Math.Min(sw - margin * 2, UiScale.Px(1200, s));
            int areaX = (sw - areaW) / 2;
            int cardW = row ? (areaW - gap * (n - 1)) / n : areaW;
            // Cards no taller than their text needs: the block is centred instead of stretched
            int cardH = row
                ? (int)Math.Min(stepsBottom - stepsTop, UiScale.Px(200, s))
                : (int)Math.Min((stepsBottom - stepsTop - gap * (n - 1)) / n, UiScale.Px(170, s));
            float blockH = row ? cardH : n * cardH + gap * (n - 1);
            stepsTop += Math.Max(0f, (stepsBottom - stepsTop - blockH) / 2f);
            int pad = UiScale.Px(18, s);
            int numFont = UiScale.FontPx(26, s);
            int headFont = UiScale.FontPx(20, s);
            int bodyFont = UiScale.FontPx(17, s);

            for (int i = 0; i < n; i++)
            {
                var r = row
                    ? new Rectangle(areaX + i * (cardW + gap), (int)stepsTop, cardW, cardH)
                    : new Rectangle(areaX, (int)stepsTop + i * (cardH + gap), cardW, cardH);
                _ui.Rect(sb, r, new Color(28, 26, 42));
                Border(sb, r, Color.White * 0.10f);
                _ui.Rect(sb, r.X, r.Y, r.Width, UiScale.Px(3, s, 2), accent * 0.8f);

                // Number badge + heading
                string num = (i + 1).ToString();
                int badge = UiScale.Px(40, s, 30);
                var badgeR = new Rectangle(r.X + pad, r.Y + pad, badge, badge);
                _ui.Rect(sb, badgeR, accent * 0.22f);
                Border(sb, badgeR, accent * 0.8f);
                _ui.CenterText(sb, num, badgeR, Color.White, numFont);

                float textX = badgeR.Right + UiScale.Px(12, s);
                float headMax = r.Right - pad - textX;
                int hf = headFont;
                while (hf > 11 && _ui.Measure(Steps[i].Title, hf).X > headMax) hf--;
                var hsz = _ui.Measure(Steps[i].Title, hf);
                _ui.Text(sb, Steps[i].Title, new Vector2(textX, badgeR.Y + (badge - hsz.Y) / 2f), Color.White, hf);

                // Body, wrapped; shrinks until it fits the card
                float bodyTop = badgeR.Bottom + UiScale.Px(12, s);
                float maxW = r.Width - pad * 2;
                float maxH = r.Bottom - pad - bodyTop;
                int bf = bodyFont;
                var lines = Wrap(Steps[i].Body, bf, maxW);
                float lineH = _ui.Measure("Ag", bf).Y + UiScale.Px(4, s);
                while (bf > 11 && lines.Count * lineH > maxH)
                {
                    bf--;
                    lines = Wrap(Steps[i].Body, bf, maxW);
                    lineH = _ui.Measure("Ag", bf).Y + UiScale.Px(4, s);
                }
                float y = bodyTop;
                foreach (var l in lines)
                {
                    _ui.Text(sb, l, new Vector2(r.X + pad, y), Color.White * 0.78f, bf);
                    y += lineH;
                }
            }
        }

        /// <summary>Progress while <see cref="ModsImport"/> copies, then what each category got.</summary>
        private void DrawImport(SpriteBatch sb, int sw, int sh, float s, ModsImport.Snapshot st)
        {
            Color gold = new Color(255, 215, 0);
            Color green = new Color(70, 220, 140);
            Color red = new Color(255, 90, 90);
            Color dim = Color.White * 0.5f;

            int margin = UiScale.Px(28, s);
            int areaW = Math.Min(sw - margin * 2, UiScale.Px(900, s));
            int areaX = (sw - areaW) / 2;
            float y = UiScale.Px(22, s);

            string title = st.Running ? "IMPORTING MODS" : st.Fatal != null ? "IMPORT FAILED" : "IMPORT FINISHED";
            Color titleColor = st.Running ? gold : st.Fatal != null ? red : green;
            int titleFont = UiScale.FontPx(34, s);
            var tsz = _ui.Measure(title, titleFont);
            _ui.Text(sb, title, new Vector2((sw - tsz.X) / 2f, y), titleColor, titleFont);
            y += tsz.Y + UiScale.Px(6, s);

            int copied = 0, skipped = 0, failed = 0;
            foreach (var c in st.Categories) { copied += c.Copied; skipped += c.Skipped; failed += c.Failed; }
            string sub = st.Running
                ? "Keep the game open until it finishes."
                : st.Fatal ?? $"{copied} copied, {skipped} already there" + (failed > 0 ? $", {failed} failed" : "");
            int subFont = UiScale.FontPx(17, s);
            foreach (var line in Wrap(sub, subFont, areaW))
            {
                var lsz = _ui.Measure(line, subFont);
                _ui.Text(sb, line, new Vector2((sw - lsz.X) / 2f, y), st.Running ? Color.White * 0.75f : st.Fatal != null ? red : Color.White * 0.75f, subFont);
                y += lsz.Y + UiScale.Px(2, s);
            }
            y += UiScale.Px(14, s);

            int bodyFont = UiScale.FontPx(16, s);
            float lineH = _ui.Measure("Ag", bodyFont).Y + UiScale.Px(4, s);

            if (st.Running)
            {
                // Phase, bar, counts, current file
                _ui.Text(sb, _ui.Truncate(st.Phase, bodyFont, areaW), new Vector2(areaX, y), Color.White * 0.9f, bodyFont);
                y += lineH;
                int barH = UiScale.Px(18, s, 12);
                var bar = new Rectangle(areaX, (int)y, areaW, barH);
                _ui.Rect(sb, bar, new Color(40, 36, 58));
                float frac = st.TotalBytes > 0 ? (float)st.DoneBytes / st.TotalBytes
                           : st.TotalFiles > 0 ? (float)st.DoneFiles / st.TotalFiles : 0f;
                frac = MathHelper.Clamp(frac, 0f, 1f);
                _ui.Rect(sb, bar.X, bar.Y, (int)(bar.Width * frac), bar.Height, green);
                Border(sb, bar, Color.White * 0.2f);
                y += barH + UiScale.Px(6, s);
                string counts = st.TotalFiles > 0
                    ? $"{st.DoneFiles} / {st.TotalFiles} files  ·  {Mb(st.DoneBytes)} / {Mb(st.TotalBytes)}"
                    : "Reading your folder...";
                _ui.Text(sb, counts, new Vector2(areaX, y), Color.White * 0.7f, bodyFont);
                y += lineH;
                if (st.Current.Length > 0)
                {
                    _ui.Text(sb, _ui.Truncate(st.Current, bodyFont, areaW), new Vector2(areaX, y), dim, bodyFont);
                    y += lineH;
                }
                y += UiScale.Px(10, s);
            }

            // One row per category
            int rowH = (int)(lineH + UiScale.Px(8, s));
            foreach (var c in st.Categories)
            {
                var r = new Rectangle(areaX, (int)y, areaW, rowH);
                _ui.Rect(sb, r, new Color(28, 26, 42));
                int pad = UiScale.Px(12, s);
                _ui.LeftText(sb, c.Label, r, c.Found ? Color.White : dim, bodyFont, pad);
                string status;
                Color sc;
                if (!c.Found) { status = "not in your folder"; sc = dim; }
                else if (st.Running) { status = c.Files == 1 ? "1 file" : $"{c.Files} files"; sc = Color.White * 0.7f; }
                else
                {
                    status = c.Files == 0 ? "empty"
                        : $"{c.Copied} copied" + (c.Skipped > 0 ? $" · {c.Skipped} already there" : "") + (c.Failed > 0 ? $" · {c.Failed} failed" : "");
                    sc = c.Failed > 0 ? red : green;
                }
                var ssz = _ui.Measure(status, bodyFont);
                _ui.Text(sb, status, new Vector2(r.Right - pad - ssz.X, r.Y + (r.Height - ssz.Y) / 2f), sc, bodyFont);
                y += rowH + UiScale.Px(4, s);
            }

            if (st.Running) return;

            // Errors (first few), then DONE
            int btnH = UiScale.Px(56, s, 44);
            int btnW = Math.Min(UiScale.Px(320, s), sw - margin * 2);
            _doneBounds = new Rectangle((sw - btnW) / 2, sh - UiScale.Px(18, s) - btnH, btnW, btnH);
            int errFont = UiScale.FontPx(14, s);
            float errLine = _ui.Measure("Ag", errFont).Y + UiScale.Px(2, s);
            y += UiScale.Px(6, s);
            foreach (var e in st.Errors)
            {
                if (y + errLine > _doneBounds.Y - UiScale.Px(8, s)) break;
                _ui.Text(sb, _ui.Truncate(e, errFont, areaW), new Vector2(areaX, y), red * 0.9f, errFont);
                y += errLine;
            }
            _ui.Rect(sb, _doneBounds, _doneHover ? new Color(40, 150, 95) : new Color(30, 120, 78));
            _ui.CenterText(sb, "DONE", _doneBounds, Color.White, UiScale.FontPx(24, s));
        }

        private static string Mb(long bytes) =>
            bytes >= 1024L * 1024 * 1024 ? $"{bytes / (1024.0 * 1024 * 1024):0.0} GB" : $"{bytes / (1024.0 * 1024):0} MB";

        private System.Collections.Generic.List<string> Wrap(string text, int size, float maxW)
        {
            var result = new System.Collections.Generic.List<string>();
            foreach (var para in text.Split('\n'))
            {
                string line = "";
                foreach (var word in para.Split(' '))
                {
                    string test = line.Length == 0 ? word : line + " " + word;
                    if (_ui.Measure(test, size).X > maxW && line.Length > 0)
                    {
                        result.Add(line);
                        line = word;
                    }
                    else line = test;
                }
                result.Add(line);
            }
            return result;
        }

        private void Border(SpriteBatch sb, Rectangle r, Color c)
        {
            _ui.Rect(sb, r.X, r.Y, r.Width, 1, c);
            _ui.Rect(sb, r.X, r.Bottom - 1, r.Width, 1, c);
            _ui.Rect(sb, r.X, r.Y, 1, r.Height, c);
            _ui.Rect(sb, r.Right - 1, r.Y, 1, r.Height, c);
        }
    }
}
