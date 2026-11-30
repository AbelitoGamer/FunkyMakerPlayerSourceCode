using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FunkyMakerPlayer.Editors.ArrowCam
{
    /// <summary>Layout, drawing and input of the Arrow Camera Editor.</summary>
    public sealed partial class ArrowCamEditor
    {
        // ── Theme ────────────────────────────────────────────────────────────
        private static readonly Color BG_DARK = new(18, 17, 26);
        private static readonly Color BG_PANEL = new(25, 24, 36);
        private static readonly Color BG_CARD = new(36, 35, 52);
        private static readonly Color ACCENT_PINK = new(255, 68, 136);
        private static readonly Color ACCENT_GOLD = new(255, 215, 0);
        private static readonly Color ACCENT_CYAN = new(0, 200, 255);
        private static readonly Color ACCENT_GREEN = new(65, 225, 145);
        private static readonly Color WARN = new(255, 140, 90);
        private static readonly Color[] LANE_COLORS = { new(194, 75, 153), new(0, 225, 255), new(32, 235, 72), new(249, 57, 63) };
        private static readonly Color[] AREA_COLORS =
        {
            new(255, 128, 64), new(80, 200, 255), new(180, 110, 255), new(90, 230, 140),
            new(255, 205, 70), new(255, 95, 165), new(120, 160, 255), new(200, 232, 90),
        };

        // ── Input state ──────────────────────────────────────────────────────
        private KeyboardState _prevKb;
        private MouseState _prevMouse;
        private float _inputCooldown;
        private readonly List<(Rectangle Rect, Action OnClick, bool Repeat)> _buttons = new();
        private Action? _heldAction;
        private float _heldTimer;

        private enum Drag { None, Scrubber, Grid, EdgeStart, EdgeEnd }
        private Drag _drag;
        private int _dragStartY;
        private float _dragStartTime;
        private string? _hoverInfo;

        // ── Layout ───────────────────────────────────────────────────────────
        private int _sw = 1280, _sh = 720;
        private float _s = 1f;
        private Rectangle _topRect, _scrubRect, _leftRect, _gridRect, _areaLaneRect, _previewRect, _inspectorRect, _statusRect;
        private float _laneW = 60f;
        private float _lanesX;

        public void ResetInputCooldown()
        {
            _inputCooldown = 0.2f;
            BackPressed = false;
            _drag = Drag.None;
            _heldAction = null;
            _prevKb = LayoutKeyboard.GetState();
            _prevMouse = PointerInput.GetState();
        }

        public void SyncInputState()
        {
            _inputCooldown = Math.Max(_inputCooldown, 0.08f);
            _drag = Drag.None;
            _heldAction = null;
            _prevKb = LayoutKeyboard.GetState();
            _prevMouse = PointerInput.GetState();
        }

        private void Layout(int sw, int sh)
        {
            _sw = sw; _sh = sh;
            float s = _s = UiScale.FromScreen(sw, sh);
            int topH = UiScale.Px(46, s, 36);
            int tlH = UiScale.Px(30, s, 24);
            int stH = UiScale.Px(26, s, 22);
            int pad = UiScale.Px(8, s, 4);

            _topRect = new Rectangle(0, 0, sw, topH);
            _scrubRect = new Rectangle(pad, topH + UiScale.Px(4, s), sw - pad * 2, tlH - UiScale.Px(8, s));
            _statusRect = new Rectangle(0, sh - stH, sw, stH);
            int bodyY = topH + tlH + pad / 2;
            int bodyH = Math.Max(100, _statusRect.Y - bodyY - pad / 2);

            int leftW = Math.Clamp((int)(sw * 0.30f), UiScale.Px(290, s), UiScale.Px(470, s));
            _leftRect = new Rectangle(pad, bodyY, leftW, bodyH);
            int headerH = UiScale.Px(72, s, 56);
            _gridRect = new Rectangle(_leftRect.X, _leftRect.Y + headerH, _leftRect.Width, Math.Max(60, _leftRect.Height - headerH));
            int areaW = UiScale.Px(30, s, 22);
            _areaLaneRect = new Rectangle(_gridRect.X + UiScale.Px(6, s), _gridRect.Y, areaW, _gridRect.Height);
            float lanesSpace = _gridRect.Right - _areaLaneRect.Right - UiScale.Px(14, s);
            _laneW = Math.Clamp(lanesSpace / 4f, 20f, UiScale.Px(78, s));
            _lanesX = _areaLaneRect.Right + UiScale.Px(8, s) + Math.Max(0f, (lanesSpace - _laneW * 4f) / 2f);

            var right = new Rectangle(_leftRect.Right + pad, bodyY, sw - _leftRect.Right - pad * 2, bodyH);
            bool landscape = _level?.Scene.Landscape ?? true;
            int ph = landscape ? Math.Min((int)(right.Width * 9f / 16f), (int)(right.Height * 0.52f)) : (int)(right.Height * 0.52f);
            _previewRect = new Rectangle(right.X, right.Y, right.Width, Math.Max(60, ph));
            _inspectorRect = new Rectangle(right.X, _previewRect.Bottom + pad, right.Width, Math.Max(60, right.Bottom - _previewRect.Bottom - pad));
        }

        // ── Grid geometry ────────────────────────────────────────────────────
        private float Bpm => _derivedData?.EffectiveBpm ?? 120f;
        /// <summary>At 1x an 8th note is one lane wide (the Chart Editor shows a 16th per lane width).</summary>
        private float PxPerBeat => _laneW * 2f * _zoom;
        private float PxPerSec => PxPerBeat * Bpm / 60f;
        private float PlayheadY => _gridRect.Y + _gridRect.Height * 0.28f;
        private float YOf(double sec) => PlayheadY + (float)(sec - _time) * PxPerSec;
        private double SecAt(int y) => _time + (y - PlayheadY) / PxPerSec;

        private double SnapSec(double sec)
        {
            double beatSec = 60.0 / Bpm;
            double step = 4.0 / _snapDivisor * beatSec;
            return Math.Clamp(Math.Round(sec / step) * step, 0, _songLength);
        }

        private int AreaAt(double sec)
        {
            for (int i = _areas.Count - 1; i >= 0; i--)
                if (_areas[i].Strumline == _sl && sec >= _areas[i].Start && sec < _areas[i].End) return i;
            return -1;
        }

        private Color AreaColor(int i)
        {
            int key = _gen != null && i < _gen.Reports.Count && _gen.Reports[i].ResolvedBase >= 0 ? _gen.Reports[i].ResolvedBase : i;
            return AREA_COLORS[key % AREA_COLORS.Length];
        }

        private int StrumlineCount => _derivedData?.Strumlines.Count ?? 0;

        private string StrumlineLabel(int sl)
        {
            string role = sl == 0 ? "PLAYER" : sl == 1 ? "OPPONENT" : $"EXTRA {sl}";
            var names = _level?.Scene.Objects.Where(o => (int)o.StrumLine == sl).Select(o => o.Spr).Distinct().Take(3).ToList() ?? new();
            return names.Count > 0 ? $"{role}  ·  {string.Join(", ", names)}" : role;
        }

        // ── Update ───────────────────────────────────────────────────────────
        public void Update(float dt, KeyboardState kb) => Update(dt, kb, _sw, _sh);

        public void Update(float dt, KeyboardState kb, int sw, int sh)
        {
            if (sw > 0 && sh > 0) Layout(sw, sh);
            var ms = PointerInput.GetState();

            if (_toastTimer > 0f && (_toastTimer -= dt) <= 0f) _toast = null;
            PollSave();

            if (_phase == Phase.Loading && _loadTask != null && _loadTask.IsCompleted)
            {
                _phase = _error != null || _baseDocs == null ? Phase.Error : Phase.Ready;
                _loadTask = null;
                if (_phase == Phase.Ready) ApplyDevSelect();
            }

            if (!Game1.CanAcceptInput)
            {
                PausePlayback();
                _drag = Drag.None;
                _heldAction = null;
                _prevKb = default;
                _prevMouse = Game1.NeutralMouseState(ms);
                return;
            }

            bool Pressed(Keys k) => kb.IsKeyDown(k) && !_prevKb.IsKeyDown(k);
            bool leftDown = ms.LeftButton == ButtonState.Pressed;
            bool leftJust = leftDown && _prevMouse.LeftButton == ButtonState.Released;
            bool rightJust = ms.RightButton == ButtonState.Pressed && _prevMouse.RightButton == ButtonState.Released;

            if (_phase != Phase.Ready)
            {
                if (Pressed(Keys.Escape) || (_phase == Phase.Error && Pressed(Keys.Enter)))
                    RequestBack(force: true);
                else if (leftJust) ClickButtons(ms.Position);
                _prevKb = kb;
                _prevMouse = ms;
                return;
            }

            if (_inputCooldown > 0f || _saveTask != null)
            {
                _inputCooldown -= dt;
                _prevKb = kb;
                _prevMouse = ms;
                return;
            }

            // Keyboard (only the usual editor shortcuts; everything else is a button)
            bool ctrl = kb.IsKeyDown(Keys.LeftControl) || kb.IsKeyDown(Keys.RightControl);
            if (_confirmExitOpen)
            {
                if (Pressed(Keys.Escape)) _confirmExitOpen = false;
            }
            else
            {
                if (Pressed(Keys.Space)) TogglePlay();
                if (ctrl && Pressed(Keys.S)) Save();
                if (ctrl && Pressed(Keys.Z)) Undo();
                if (ctrl && Pressed(Keys.Y)) Redo();
                if (Pressed(Keys.Escape))
                {
                    if (_pendingStart != null) _pendingStart = null;
                    else RequestBack();
                }
            }

            // Mouse
            var p = ms.Position;
            if (leftJust && !ClickButtons(p) && !_confirmExitOpen)
            {
                if (_scrubRect.Contains(p)) { _drag = Drag.Scrubber; SeekFromScrubber(p.X); }
                else if (_areaLaneRect.Contains(p)) AreaLaneDown(p);
                else if (_gridRect.Contains(p) && !_playing) { _drag = Drag.Grid; _dragStartY = p.Y; _dragStartTime = _time; }
            }
            if (rightJust && _areaLaneRect.Contains(p)) _pendingStart = null;

            if (leftDown && _heldAction != null && (_heldTimer -= dt) <= 0f)
            {
                _heldAction();
                _heldTimer = 0.06f;
            }

            if (leftDown) UpdateDrag(p);
            else
            {
                _drag = Drag.None;
                _heldAction = null;
                _changeOpen = false;
            }

            int wheel = ms.ScrollWheelValue - _prevMouse.ScrollWheelValue;
            if (wheel != 0 && _leftRect.Contains(p) && !_confirmExitOpen)
            {
                if (ctrl) _zoom = Math.Clamp(_zoom * (wheel > 0 ? 1.15f : 1f / 1.15f), 0.25f, 4f);
                else if (!_playing) ScrollBy(-wheel / 120f * (60f / Bpm));
            }
            UpdateSmoothScroll(dt);

            UpdateHover(p);

            // Playback
            if (_playing)
            {
                float prev = _time;
                if (_audio.HasAudioTrack)
                {
                    _audio.Update();
                    if (!_audio.IsPlaying) _playing = false;
                    else
                    {
                        _time = _audio.CurrentTime / 1000f;
                        // The audio clock can step back a few ms: hold instead of replaying the preview.
                        if (_time < prev && prev - _time < 0.05f) _time = prev;
                    }
                }
                else
                {
                    _time += dt;
                    if (_time >= _songLength) { _time = _songLength; _playing = false; }
                }
                if (_playing && _time >= prev) UpdatePreviewPlaying(prev, _time, Math.Max(0f, _time - prev));
                else if (_playing) { SyncPreviewToTime(_time); _playNoteIdx = FirstNoteAfter(_time); }
            }

            _sinceRegen += dt;
            if (_regenPending && (_sinceRegen > 0.15f || !leftDown)) Regenerate();

            if (!_playing) UpdatePreviewPaused(dt);

            _prevKb = kb;
            _prevMouse = ms;
        }

        private bool ClickButtons(Point p)
        {
            for (int i = _buttons.Count - 1; i >= 0; i--)
            {
                var (rect, onClick, repeat) = _buttons[i];
                if (!rect.Contains(p)) continue;
                onClick();
                if (repeat) { _heldAction = onClick; _heldTimer = 0.4f; }
                return true;
            }
            return false;
        }

        private void SeekFromScrubber(int x)
        {
            float norm = Math.Clamp((x - _scrubRect.X) / (float)Math.Max(1, _scrubRect.Width), 0f, 1f);
            SeekTo(norm * _songLength);
        }

        private void AreaLaneDown(Point p)
        {
            double sec = SecAt(p.Y);
            var sel = Selected;
            if (sel != null && sel.Strumline == _sl)
            {
                int tol = UiScale.Px(6, _s, 4);
                if (Math.Abs(p.Y - YOf(sel.Start)) <= tol) { BeginChange(); _drag = Drag.EdgeStart; return; }
                if (Math.Abs(p.Y - YOf(sel.End)) <= tol) { BeginChange(); _drag = Drag.EdgeEnd; return; }
            }
            int hit = AreaAt(sec);
            if (hit >= 0)
            {
                _selected = hit;
                _pendingStart = null;
                _template = _areas[hit].Clone();
                UiSfx.Play(UiSound.Toggle);
                return;
            }
            _selected = -1;
            double snapped = SnapSec(sec);
            if (_pendingStart == null)
            {
                _pendingStart = snapped;
                ShowToast("START set: click again to place the END (right-click cancels)");
            }
            else
            {
                CreateArea(_pendingStart.Value, snapped);
                _pendingStart = null;
            }
        }

        private void UpdateDrag(Point p)
        {
            switch (_drag)
            {
                case Drag.Scrubber:
                    SeekFromScrubber(p.X);
                    break;
                case Drag.Grid:
                    SeekTo(_dragStartTime - (p.Y - _dragStartY) / PxPerSec);
                    break;
                case Drag.EdgeStart:
                case Drag.EdgeEnd:
                {
                    var a = Selected;
                    if (a == null) { _drag = Drag.None; break; }
                    double sec = SnapSec(SecAt(p.Y));
                    if (_drag == Drag.EdgeStart) a.Start = Math.Min(sec, a.End - 0.05);
                    else a.End = Math.Max(sec, a.Start + 0.05);
                    AreasChanged();
                    break;
                }
            }
        }

        private void UpdateHover(Point p)
        {
            _hoverInfo = null;
            if (!_gridRect.Contains(p) || _sl >= _gridNotes.Count) return;
            if (_areaLaneRect.Contains(p))
            {
                double sec = SecAt(p.Y);
                int a = AreaAt(sec);
                _hoverInfo = a >= 0 ? $"Area {a + 1}: click to edit" : _pendingStart != null ? $"Click to place the END at {SnapSec(sec):F2}s" : $"Click to place a START at {SnapSec(sec):F2}s";
                return;
            }
            int lane = (int)MathF.Floor((p.X - _lanesX) / _laneW);
            if (lane < 0 || lane > 3) return;
            float half = _laneW * 0.4f;
            foreach (var n in _gridNotes[_sl])
            {
                if (n.Lane != lane) continue;
                float y = YOf(n.Sec);
                float yEnd = Math.Max(y + half, YOf(n.End));
                if (p.Y < y - half || p.Y > yEnd) continue;
                _hoverInfo = DescribeNote(n);
                return;
            }
        }

        private string DescribeNote(GridNote n)
        {
            string dir = ArrowCamGenerator.DirectionNames[n.Lane];
            string text = $"{dir} · {n.Sec:F3}s";
            if (_gen != null && _gen.Marks.TryGetValue((_sl, n.Lane, n.Idx), out var m))
            {
                var rep = _gen.Reports[m.Area];
                int cam = rep.DirectionCameras[n.Lane];
                text += m.Kind switch
                {
                    NoteCamKind.Pack => $" · area {m.Area + 1} · onPress pack #{n.Press} -> camera {cam}" + (n.Miss >= 0 ? $" · onMiss #{n.Miss}" : ""),
                    NoteCamKind.Event => $" · area {m.Area + 1} · CameraSet event -> camera {cam}" + (n.Press >= 0 ? $" (keeps its own pack #{n.Press})" : ""),
                    NoteCamKind.Chord => $" · area {m.Area + 1} · chord: the event of another lane moves the camera",
                    _ => "",
                };
            }
            else if (n.Press >= 0) text += $" · own onPress pack #{n.Press}";
            return text;
        }

        // ── Draw ─────────────────────────────────────────────────────────────
        public void Draw(SpriteBatch sb, int screenWidth, int screenHeight)
        {
            Layout(screenWidth, screenHeight);
            _buttons.Clear();
            if (_phase == Phase.Ready)
            {
                EnsurePreviewLoaded(sb.GraphicsDevice);
                if (!_playing && (_previewNeedsRebuild || _previewNeedsSeek)) SyncPreviewToTime(_time);
                RenderPreviewToTarget(sb);
            }

            _ui.Rect(sb, 0, 0, _sw, _sh, BG_DARK);
            if (_phase == Phase.Loading) { DrawCentered(sb, "Loading Arrow Camera Editor...", Path.GetFileName(_levelPath), Color.White); return; }
            if (_phase == Phase.Error)
            {
                DrawTopBar(sb, showActions: false);
                DrawCentered(sb, "CAN'T EDIT THIS LEVEL", _error ?? "Unknown error", new Color(255, 95, 95));
                return;
            }

            DrawTopBar(sb, showActions: true);
            DrawScrubber(sb);
            DrawLeftPanel(sb);
            DrawPreview(sb);
            DrawInspector(sb);
            DrawStatusBar(sb);
            if (_confirmExitOpen) DrawConfirmExit(sb);
            if (_toast != null) DrawToast(sb);
        }

        private int F(float size) => UiScale.FontPx(size, _s);
        private int P(float v) => UiScale.Px(v, _s);

        private void Border(SpriteBatch sb, Rectangle r, Color c)
        {
            _ui.Rect(sb, r.X, r.Y, r.Width, 1, c);
            _ui.Rect(sb, r.X, r.Bottom - 1, r.Width, 1, c);
            _ui.Rect(sb, r.X, r.Y, 1, r.Height, c);
            _ui.Rect(sb, r.Right - 1, r.Y, 1, r.Height, c);
        }

        private void Button(SpriteBatch sb, Rectangle r, string text, Color bg, Color fg, Action onClick, bool repeat = false, bool enabled = true, int font = 0)
        {
            bool hovered = enabled && r.Contains(_prevMouse.Position);
            _ui.Rect(sb, r, enabled ? (hovered ? Color.Lerp(bg, Color.White, 0.14f) : bg) : bg * 0.5f);
            Border(sb, r, hovered ? Color.White * 0.7f : Color.White * 0.16f);
            int fs = font > 0 ? font : F(12);
            _ui.CenterText(sb, _ui.Truncate(text, fs, r.Width - P(6)), r, enabled ? fg : fg * 0.4f, fs);
            if (enabled) _buttons.Add((r, onClick, repeat));
        }

        private void DrawCentered(SpriteBatch sb, string title, string sub, Color titleColor)
        {
            var r1 = new Rectangle(0, _sh / 2 - P(40), _sw, P(36));
            var r2 = new Rectangle(P(40), _sh / 2, _sw - P(80), P(28));
            _ui.CenterText(sb, title, r1, titleColor, F(26));
            _ui.CenterText(sb, _ui.Truncate(sub, F(15), r2.Width), r2, Color.White * 0.8f, F(15));
        }

        private void DrawTopBar(SpriteBatch sb, bool showActions)
        {
            _ui.Rect(sb, _topRect, BG_PANEL);
            _ui.Rect(sb, _topRect.X, _topRect.Bottom - 1, _topRect.Width, 1, ACCENT_CYAN * 0.4f);
            int h = _topRect.Height - P(12);
            int y = P(6);
            var back = new Rectangle(P(8), y, P(110), h);
            Button(sb, back, PointerInput.BackLabel, BG_CARD, Color.White, () => RequestBack());

            string title = "ARROW CAMERA EDITOR";
            _ui.Text(sb, title, new Vector2(back.Right + P(14), y + P(1)), ACCENT_GOLD, F(16));
            _ui.Text(sb, _ui.Truncate(LevelDisplayName + (_modified ? "  *" : ""), F(11), P(360)), new Vector2(back.Right + P(14), y + P(19)), Color.White * 0.6f, F(11));
            if (!showActions) return;

            int x = _topRect.Right - P(8);
            Rectangle Alloc(int w) { x -= w; var r = new Rectangle(x, y, w, h); x -= P(6); return r; }
            Button(sb, Alloc(P(84)), _saveTask != null ? "SAVING" : "SAVE", new Color(28, 96, 66), Color.White, () => Save(), enabled: _saveTask == null);
            Button(sb, Alloc(P(64)), "REDO", BG_CARD, Color.White, Redo, enabled: _redo.Count > 0);
            Button(sb, Alloc(P(64)), "UNDO", BG_CARD, Color.White, Undo, enabled: _undo.Count > 0);
            Button(sb, Alloc(P(84)), _playing ? "PAUSE" : "PLAY", _playing ? new Color(90, 40, 60) : new Color(30, 60, 96), Color.White, TogglePlay);
            string t = $"{FormatTime(_time)} / {FormatTime(_songLength)}";
            var tsz = _ui.Measure(t, F(13));
            _ui.Text(sb, t, new Vector2(x - tsz.X - P(6), y + (h - tsz.Y) / 2f), Color.White * 0.85f, F(13));
        }

        private static string FormatTime(float sec)
        {
            sec = Math.Max(0f, sec);
            int m = (int)(sec / 60f);
            return $"{m}:{sec - m * 60f:00.00}";
        }

        private void DrawScrubber(SpriteBatch sb)
        {
            var r = _scrubRect;
            _ui.Rect(sb, r, BG_CARD);
            float len = Math.Max(0.01f, _songLength);
            for (int i = 0; i < _areas.Count; i++)
            {
                var a = _areas[i];
                int x0 = r.X + (int)(a.Start / len * r.Width);
                int x1 = r.X + (int)(a.End / len * r.Width);
                bool mine = a.Strumline == _sl;
                int hh = mine ? r.Height : r.Height / 3;
                _ui.Rect(sb, x0, r.Bottom - hh, Math.Max(2, x1 - x0), hh, AreaColor(i) * (mine ? (i == _selected ? 0.9f : 0.55f) : 0.35f));
            }
            int px = r.X + (int)(_time / len * r.Width);
            _ui.Rect(sb, px - 1, r.Y - P(2), 3, r.Height + P(4), ACCENT_GOLD);
            Border(sb, r, Color.White * 0.15f);
        }

        // ── Left panel: strumline selector + grid ────────────────────────────
        private void DrawLeftPanel(SpriteBatch sb)
        {
            _ui.Rect(sb, _leftRect, BG_PANEL);
            Border(sb, _leftRect, ACCENT_CYAN * 0.25f);
            int pad = P(6);
            int bh = P(28);
            int y = _leftRect.Y + pad;
            int slCount = StrumlineCount;

            var prevBtn = new Rectangle(_leftRect.X + pad, y, P(34), bh);
            var nextBtn = new Rectangle(_leftRect.Right - pad - P(34), y, P(34), bh);
            Button(sb, prevBtn, "<", BG_CARD, Color.White, () => ChangeStrumline(-1), enabled: slCount > 1, font: F(15));
            Button(sb, nextBtn, ">", BG_CARD, Color.White, () => ChangeStrumline(1), enabled: slCount > 1, font: F(15));
            var mid = new Rectangle(prevBtn.Right + pad, y, nextBtn.X - prevBtn.Right - pad * 2, bh);
            _ui.Rect(sb, mid, BG_DARK);
            _ui.CenterText(sb, _sl.ToString(), new Rectangle(mid.X, mid.Y, P(30), mid.Height), ACCENT_GOLD, F(18));
            _ui.LeftText(sb, _ui.Truncate(StrumlineLabel(_sl), F(11), mid.Width - P(40)), mid, Color.White * 0.85f, F(11), P(32));

            y += bh + pad;
            int sh2 = P(24);
            int x = _leftRect.X + pad;
            _ui.LeftText(sb, "SNAP", new Rectangle(x, y, P(40), sh2), Color.White * 0.6f, F(11));
            x += P(40);
            Button(sb, new Rectangle(x, y, P(24), sh2), "<", BG_CARD, Color.White, () => CycleSnap(-1));
            _ui.CenterText(sb, $"1/{_snapDivisor}", new Rectangle(x + P(24), y, P(46), sh2), Color.White, F(12));
            Button(sb, new Rectangle(x + P(70), y, P(24), sh2), ">", BG_CARD, Color.White, () => CycleSnap(1));
            x += P(108);
            _ui.LeftText(sb, "ZOOM", new Rectangle(x, y, P(42), sh2), Color.White * 0.6f, F(11));
            x += P(42);
            Button(sb, new Rectangle(x, y, P(24), sh2), "-", BG_CARD, Color.White, () => _zoom = Math.Max(0.25f, _zoom / 1.2f), repeat: true);
            _ui.CenterText(sb, $"{_zoom:0.##}x", new Rectangle(x + P(24), y, P(44), sh2), Color.White, F(12));
            Button(sb, new Rectangle(x + P(68), y, P(24), sh2), "+", BG_CARD, Color.White, () => _zoom = Math.Min(4f, _zoom * 1.2f), repeat: true);

            DrawGrid(sb);
        }

        private void ChangeStrumline(int dir)
        {
            int n = StrumlineCount;
            if (n <= 1) return;
            _sl = (_sl + dir + n) % n;
            _pendingStart = null;
            if (Selected != null && Selected.Strumline != _sl) _selected = -1;
        }

        private void CycleSnap(int dir)
        {
            int i = Array.IndexOf(SNAP_VALUES, _snapDivisor);
            if (i < 0) i = 3;
            _snapDivisor = SNAP_VALUES[Math.Clamp(i + dir, 0, SNAP_VALUES.Length - 1)];
        }

        private void DrawGrid(SpriteBatch sb)
        {
            var g = _gridRect;
            var gd = sb.GraphicsDevice;
            sb.End();
            var prevScissor = gd.ScissorRectangle;
            gd.ScissorRectangle = Rectangle.Intersect(g, gd.Viewport.Bounds);
            sb.Begin(samplerState: SamplerState.LinearClamp, rasterizerState: _scissor ??= new RasterizerState { ScissorTestEnable = true, CullMode = CullMode.None });
            try { DrawGridContents(sb); }
            finally
            {
                sb.End();
                gd.ScissorRectangle = prevScissor;
                sb.Begin(samplerState: SamplerState.LinearClamp);
            }
        }

        private RasterizerState? _scissor;

        private void DrawGridContents(SpriteBatch sb)
        {
            var g = _gridRect;
            _ui.Rect(sb, g, new Color(14, 13, 20));
            int lanesW = (int)(_laneW * 4);
            var lanesRect = new Rectangle((int)_lanesX, g.Y, lanesW, g.Height);
            _ui.Rect(sb, lanesRect, new Color(22, 21, 32));
            _ui.Rect(sb, _areaLaneRect, new Color(30, 28, 44));

            double top = SecAt(g.Y), bottom = SecAt(g.Bottom);

            // Areas behind everything
            for (int i = 0; i < _areas.Count; i++)
            {
                var a = _areas[i];
                if (a.Strumline != _sl || a.End < top || a.Start > bottom) continue;
                int y0 = (int)YOf(a.Start), y1 = (int)YOf(a.End);
                bool sel = i == _selected;
                bool skipped = _gen != null && i < _gen.Reports.Count && _gen.Reports[i].Skipped;
                var c = skipped ? WARN : AreaColor(i);
                _ui.Rect(sb, lanesRect.X, y0, lanesRect.Width, y1 - y0, c * (sel ? 0.13f : 0.07f));
                var ar = new Rectangle(_areaLaneRect.X + P(2), y0, _areaLaneRect.Width - P(4), Math.Max(2, y1 - y0));
                _ui.Rect(sb, ar, c * (sel ? 0.85f : 0.5f));
                if (sel)
                {
                    Border(sb, new Rectangle(lanesRect.X - P(2), y0, lanesRect.Width + P(4), Math.Max(2, y1 - y0)), c * 0.8f);
                    _ui.Rect(sb, ar.X - P(2), y0 - 2, ar.Width + P(4), 4, Color.White);
                    _ui.Rect(sb, ar.X - P(2), y1 - 2, ar.Width + P(4), 4, Color.White);
                }
                string label = skipped ? "!" : _gen != null && i < _gen.Reports.Count && _gen.Reports[i].ResolvedBase >= 0 ? $"C{_gen.Reports[i].ResolvedBase}" : $"{i + 1}";
                if (y1 - y0 > P(16))
                    _ui.CenterText(sb, label, new Rectangle(ar.X, Math.Max(ar.Y, g.Y) + P(2), ar.Width, P(16)), Color.Black, F(10));
            }

            // Beat lines
            float beatSec = 60f / Bpm;
            int firstBeat = (int)Math.Floor(top / beatSec);
            for (int b = Math.Max(0, firstBeat); b * beatSec <= bottom; b++)
            {
                int y = (int)YOf(b * beatSec);
                bool measure = b % 4 == 0;
                _ui.Rect(sb, lanesRect.X, y, lanesRect.Width, 1, measure ? new Color(120, 120, 150) : new Color(52, 52, 68));
                if (measure)
                    _ui.Text(sb, (b / 4).ToString(), new Vector2(lanesRect.Right + P(3), y - P(7)), Color.White * 0.35f, F(9));
            }
            for (int l = 1; l < 4; l++)
                _ui.Rect(sb, (int)(_lanesX + l * _laneW), g.Y, 1, g.Height, new Color(40, 40, 56));

            // Notes
            if (_sl < _gridNotes.Count)
            {
                float size = Math.Clamp(PxPerBeat * 0.5f, _laneW * 0.4f, _laneW * 0.78f);
                foreach (var n in _gridNotes[_sl])
                {
                    if (n.End < top - 1 || n.Sec > bottom + 1) continue;
                    float cx = _lanesX + (n.Lane + 0.5f) * _laneW;
                    float cy = YOf(n.Sec);
                    NoteMark mark = default;
                    bool marked = _gen != null && _gen.Marks.TryGetValue((_sl, n.Lane, n.Idx), out mark);
                    float alpha = marked ? 1f : 0.55f;
                    if (n.End > n.Sec)
                    {
                        float ye = YOf(n.End);
                        int w = Math.Max(4, (int)(_laneW * 0.24f));
                        _ui.Rect(sb, (int)(cx - w / 2f), (int)cy, w, (int)(ye - cy), LANE_COLORS[n.Lane] * (0.55f * alpha));
                    }
                    DrawNote(sb, n.Lane, n.Skin, cx, cy, size, alpha);
                    if (marked)
                    {
                        string badge = mark.Kind switch { NoteCamKind.Pack => "P", NoteCamKind.Event => "E", _ => "·" };
                        Color bc = mark.Kind switch { NoteCamKind.Pack => ACCENT_GREEN, NoteCamKind.Event => ACCENT_GOLD, _ => Color.Gray };
                        int bs = Math.Max(10, (int)(size * 0.34f));
                        var br = new Rectangle((int)(cx + size * 0.5f - bs), (int)(cy + size * 0.5f - bs), bs, bs);
                        _ui.Rect(sb, br, Color.Black * 0.75f);
                        _ui.CenterText(sb, badge, br, bc, Math.Max(8, (int)(bs * 0.8f)));
                    }
                }
            }

            // Pending START and hover ghost
            if (_pendingStart is double ps)
            {
                int y = (int)YOf(ps);
                _ui.Rect(sb, _areaLaneRect.X, y - 1, lanesRect.Right - _areaLaneRect.X, 3, ACCENT_GREEN);
                _ui.Text(sb, "START", new Vector2(lanesRect.X + P(4), y - P(16)), ACCENT_GREEN, F(11));
            }
            if (_areaLaneRect.Contains(_prevMouse.Position) && !_confirmExitOpen)
            {
                int y = (int)YOf(SnapSec(SecAt(_prevMouse.Y)));
                _ui.Rect(sb, _areaLaneRect.X, y, lanesRect.Right - _areaLaneRect.X, 1, Color.White * 0.6f);
            }

            // Playhead
            int phy = (int)PlayheadY;
            _ui.Rect(sb, g.X, phy - 1, g.Width, 3, ACCENT_GOLD * 0.9f);
        }

        private void DrawNote(SpriteBatch sb, int lane, float skin, float cx, float cy, float size, float alpha)
        {
            var frame = _noteStyle?.GetNoteFrame(lane, NoteSkins.Normalize(skin));
            if (frame != null)
            {
                int skinType = NoteSkins.Normalize(skin);
                bool dedicated = _noteStyle!.NoteFrames[lane, skinType] != null;
                Color tint = skinType == 0 ? (_noteStyle.ColorizeByLane ? LANE_COLORS[lane] : Color.White) : (dedicated ? Color.White : _noteStyle.GetSkinTint(skinType));
                float fw = frame.FrameW > 0 ? frame.FrameW : frame.Source.Width;
                float fh = frame.FrameH > 0 ? frame.FrameH : frame.Source.Height;
                float sc = Math.Min(size / Math.Max(1f, fw), size / Math.Max(1f, fh));
                if (frame.Rotated)
                {
                    var pivot = new Vector2(frame.Source.Width * 0.5f, frame.Source.Height * 0.5f);
                    sb.Draw(frame.Texture, new Vector2(cx, cy), frame.Source, tint * alpha, -MathF.PI / 2f, pivot, sc, SpriteEffects.None, 0f);
                }
                else
                {
                    var pos = new Vector2(cx - fw * sc * 0.5f - frame.OffsetX * sc, cy - fh * sc * 0.5f - frame.OffsetY * sc);
                    sb.Draw(frame.Texture, pos, frame.Source, tint * alpha, 0f, Vector2.Zero, sc, SpriteEffects.None, 0f);
                }
                return;
            }
            int s = (int)(size * 0.8f);
            var r = new Rectangle((int)(cx - s / 2f), (int)(cy - s / 2f), s, s);
            _ui.Rect(sb, r, LANE_COLORS[lane] * (0.85f * alpha));
            _ui.CenterText(sb, ArrowCamGenerator.DirectionNames[lane][..1], r, Color.White * alpha, Math.Max(8, s / 2));
        }

        // ── Preview ──────────────────────────────────────────────────────────
        private void DrawPreview(SpriteBatch sb)
        {
            var r = _previewRect;
            _ui.Rect(sb, r, new Color(12, 12, 18));
            Border(sb, r, ACCENT_CYAN * 0.45f);
            if (_previewTarget == null)
            {
                _ui.CenterText(sb, _level != null && _level.Scene.Objects.Count == 0 ? "Chart-only level (no stage)" : "Loading stage...", r, Color.Gray, F(13));
                return;
            }
            float scale = Math.Min((float)(r.Width - 4) / _previewW, (float)(r.Height - 4) / _previewH);
            int w = (int)(_previewW * scale), h = (int)(_previewH * scale);
            sb.Draw(_previewTarget, new Rectangle(r.X + (r.Width - w) / 2, r.Y + (r.Height - h) / 2, w, h), Color.White);
            if (_previewEvents != null)
            {
                var cam = _previewEvents.Camera;
                string info = $"cam x {cam.X:0.#}  y {cam.Y:0.#}  zoom {cam.Scale:0.###}";
                var sz = _ui.Measure(info, F(10));
                _ui.Rect(sb, r.X + P(4), r.Bottom - (int)sz.Y - P(8), (int)sz.X + P(8), (int)sz.Y + P(4), Color.Black * 0.6f);
                _ui.Text(sb, info, new Vector2(r.X + P(8), r.Bottom - sz.Y - P(6)), Color.White * 0.8f, F(10));
            }
        }

        // ── Inspector ────────────────────────────────────────────────────────
        private void DrawInspector(SpriteBatch sb)
        {
            var r = _inspectorRect;
            _ui.Rect(sb, r, BG_PANEL);
            Border(sb, r, ACCENT_CYAN * 0.25f);
            var a = Selected;
            if (a == null || a.Strumline != _sl) { DrawHelp(sb, r); return; }

            int pad = P(8);
            int rowH = P(25);
            int y = r.Y + pad;
            var rep = _gen != null && _selected < _gen.Reports.Count ? _gen.Reports[_selected] : null;

            _ui.Text(sb, $"AREA {_selected + 1}", new Vector2(r.X + pad, y), AreaColor(_selected), F(15));
            _ui.Text(sb, $"SL {a.Strumline}  ·  {a.Start:F2}s - {a.End:F2}s", new Vector2(r.X + pad + P(78), y + P(2)), Color.White * 0.7f, F(12));
            Button(sb, new Rectangle(r.Right - pad - P(80), y - P(2), P(80), P(24)), "DELETE", new Color(96, 32, 46), Color.White, DeleteSelected);
            Button(sb, new Rectangle(r.Right - pad - P(80) - P(6) - P(124), y - P(2), P(124), P(24)), "COPY TO ALL AREAS", BG_CARD, ACCENT_CYAN, ApplySettingsToAll, enabled: _areas.Count > 1);
            y += P(30);

            int colW = (r.Width - pad * 3) / 2;
            int xA = r.X + pad, xB = xA + colW + pad;
            int yA = y, yB = y;

            string baseText = a.BaseCamera >= 0 ? $"CAM {a.BaseCamera}" : rep?.ResolvedBase >= 0 ? $"AUTO (CAM {rep!.ResolvedBase})" : "AUTO (none)";
            Cycle(sb, xA, ref yA, colW, rowH, "Base camera", baseText, () => CycleBaseCamera(-1), () => CycleBaseCamera(1));
            Stepper(sb, xA, ref yA, colW, rowH, "Push left/right", $"{a.PushX:0.#}", EditSelected(x => x.PushX = Step(x.PushX, -1, 0, 500)), EditSelected(x => x.PushX = Step(x.PushX, 1, 0, 500)));
            Stepper(sb, xA, ref yA, colW, rowH, "Push up/down", $"{a.PushY:0.#}", EditSelected(x => x.PushY = Step(x.PushY, -1, 0, 500)), EditSelected(x => x.PushY = Step(x.PushY, 1, 0, 500)));
            string unit = a.TimeUnit == "beats" ? "b" : "s";
            Stepper(sb, xA, ref yA, colW, rowH, "Push speed", $"{a.PushTime:0.00}{unit}", EditSelected(x => x.PushTime = Step(x.PushTime, -0.05, 0, 20)), EditSelected(x => x.PushTime = Step(x.PushTime, 0.05, 0, 20)));
            Cycle(sb, xA, ref yA, colW, rowH, "Push easing", a.PushEasing, EditSelected(x => x.PushEasing = CycleEasing(x.PushEasing, -1)), EditSelected(x => x.PushEasing = CycleEasing(x.PushEasing, 1)));
            Toggle(sb, xA, ref yA, colW, rowH, "Speed unit", a.TimeUnit == "beats" ? "BEATS" : "SECONDS", true, EditSelected(x => x.TimeUnit = x.TimeUnit == "beats" ? "seconds" : "beats"));

            Toggle(sb, xB, ref yB, colW, rowH, "Return to base", a.ReturnEnabled ? "ON" : "OFF", a.ReturnEnabled, EditSelected(x => x.ReturnEnabled = !x.ReturnEnabled));
            Stepper(sb, xB, ref yB, colW, rowH, "Return after", $"{a.ReturnDelay:0.00}s", EditSelected(x => x.ReturnDelay = Step(x.ReturnDelay, -0.05, 0, 10)), EditSelected(x => x.ReturnDelay = Step(x.ReturnDelay, 0.05, 0, 10)), a.ReturnEnabled);
            Stepper(sb, xB, ref yB, colW, rowH, "Return speed", $"{a.ReturnTime:0.00}{unit}", EditSelected(x => x.ReturnTime = Step(x.ReturnTime, -0.05, 0, 20)), EditSelected(x => x.ReturnTime = Step(x.ReturnTime, 0.05, 0, 20)));
            Cycle(sb, xB, ref yB, colW, rowH, "Return easing", a.ReturnEasing, EditSelected(x => x.ReturnEasing = CycleEasing(x.ReturnEasing, -1)), EditSelected(x => x.ReturnEasing = CycleEasing(x.ReturnEasing, 1)));
            bool packs = a.Method == ArrowCamMethod.Packs;
            Toggle(sb, xB, ref yB, colW, rowH, "Method", packs ? "ACTION PACKS" : "EVENTS", true, EditSelected(x => x.Method = x.Method == ArrowCamMethod.Packs ? ArrowCamMethod.Events : ArrowCamMethod.Packs));
            Toggle(sb, xB, ref yB, colW, rowH, "Miss recentres", a.MissRecenter ? "ON" : "OFF", a.MissRecenter && packs, EditSelected(x => x.MissRecenter = !x.MissRecenter), packs);
            Toggle(sb, xB, ref yB, colW, rowH, "Focus base at start", a.FocusAtStart ? "ON" : "OFF", a.FocusAtStart, EditSelected(x => x.FocusAtStart = !x.FocusAtStart));

            y = Math.Max(yA, yB) + P(4);
            if (rep == null) return;
            var lines = new List<(string, Color)>();
            if (!rep.Skipped)
            {
                string dirs = string.Join(" ", rep.DirectionCameras.Select((c, k) => $"{ArrowCamGenerator.DirectionNames[k][0]}{c}"));
                lines.Add(($"{rep.Notes} notes: {rep.ViaPacks} by pack, {rep.ViaEvents} by event · {rep.Returns} returns · cameras {dirs}" +
                           (rep.NewCameras + rep.NewPacks > 0 ? $" · new: {rep.NewCameras} cam, {rep.NewPacks} pack" : ""), Color.White * 0.75f));
            }
            foreach (var w in rep.Warnings) lines.Add(("! " + w, WARN));
            foreach (var (text, color) in lines)
            {
                if (y + P(16) > r.Bottom) break;
                _ui.Text(sb, _ui.Truncate(text, F(11), r.Width - pad * 2), new Vector2(r.X + pad, y), color, F(11));
                y += P(17);
            }
        }

        private void RowLabel(SpriteBatch sb, int x, int y, int w, int h, string label, bool enabled)
        {
            _ui.LeftText(sb, _ui.Truncate(label, F(11), w * 0.45f), new Rectangle(x, y, (int)(w * 0.45f), h), Color.White * (enabled ? 0.75f : 0.35f), F(11));
        }

        private void Stepper(SpriteBatch sb, int x, ref int y, int w, int h, string label, string value, Action minus, Action plus, bool enabled = true)
        {
            RowLabel(sb, x, y, w, h, label, enabled);
            int cx = x + (int)(w * 0.45f);
            int cw = w - (int)(w * 0.45f);
            int bw = P(26);
            Button(sb, new Rectangle(cx, y + 1, bw, h - 2), "-", BG_CARD, Color.White, minus, repeat: true, enabled: enabled);
            Button(sb, new Rectangle(cx + cw - bw, y + 1, bw, h - 2), "+", BG_CARD, Color.White, plus, repeat: true, enabled: enabled);
            _ui.CenterText(sb, value, new Rectangle(cx + bw, y, cw - bw * 2, h), enabled ? Color.White : Color.White * 0.4f, F(12));
            y += h + P(3);
        }

        private void Cycle(SpriteBatch sb, int x, ref int y, int w, int h, string label, string value, Action prev, Action next)
        {
            RowLabel(sb, x, y, w, h, label, true);
            int cx = x + (int)(w * 0.45f);
            int cw = w - (int)(w * 0.45f);
            int bw = P(26);
            Button(sb, new Rectangle(cx, y + 1, bw, h - 2), "<", BG_CARD, Color.White, prev);
            Button(sb, new Rectangle(cx + cw - bw, y + 1, bw, h - 2), ">", BG_CARD, Color.White, next);
            _ui.CenterText(sb, _ui.Truncate(value, F(11), cw - bw * 2 - P(4)), new Rectangle(cx + bw, y, cw - bw * 2, h), ACCENT_GOLD, F(11));
            y += h + P(3);
        }

        private void Toggle(SpriteBatch sb, int x, ref int y, int w, int h, string label, string value, bool on, Action toggle, bool enabled = true)
        {
            RowLabel(sb, x, y, w, h, label, enabled);
            int cx = x + (int)(w * 0.45f);
            int cw = w - (int)(w * 0.45f);
            Button(sb, new Rectangle(cx, y + 1, cw, h - 2), value, on ? new Color(30, 80, 60) : BG_CARD, on ? ACCENT_GREEN : Color.White * 0.8f, toggle, enabled: enabled, font: F(11));
            y += h + P(3);
        }

        private void DrawHelp(SpriteBatch sb, Rectangle r)
        {
            int pad = P(10);
            int y = r.Y + pad;
            _ui.Text(sb, "HOW IT WORKS", new Vector2(r.X + pad, y), ACCENT_GOLD, F(14));
            y += P(24);
            string[] help =
            {
                "1. Pick the strumline of the character with  < >  above the grid.",
                "2. Click the thin lane left of the arrows to place a START, then click again for the END.",
                "3. Notes inside the area push the camera toward their arrow, away from the base camera.",
                "4. Click an area to edit it here; drag its white top/bottom edge to resize it.",
                "   Right-click cancels a START.   P = note gets an action pack, E = a timeline event.",
                "SAVE writes the cameras, packs and events into the .fnmm (the first save keeps a backup).",
            };
            foreach (var line in help)
            {
                if (y + P(16) > r.Bottom) return;
                _ui.Text(sb, _ui.Truncate(line, F(11), r.Width - pad * 2), new Vector2(r.X + pad, y), Color.White * 0.75f, F(11));
                y += P(18);
            }
            y += P(6);
            var warns = _loadWarnings.Concat(_gen?.Warnings ?? new List<string>()).ToList();
            if (Selected != null && Selected.Strumline != _sl)
                warns.Insert(0, $"The selected area is on strumline {Selected.Strumline}.");
            foreach (var w in warns)
            {
                if (y + P(16) > r.Bottom) return;
                _ui.Text(sb, _ui.Truncate("! " + w, F(11), r.Width - pad * 2), new Vector2(r.X + pad, y), WARN, F(11));
                y += P(17);
            }
        }

        private void DrawStatusBar(SpriteBatch sb)
        {
            var r = _statusRect;
            _ui.Rect(sb, r, BG_PANEL);
            _ui.Rect(sb, r.X, r.Y, r.Width, 1, Color.White * 0.08f);
            string right = "";
            if (_gen != null)
            {
                var t = _gen.Tracking;
                right = $"Areas {_areas.Count}  ·  Cameras {_gen.TotalCameras} (+{t.Cameras.Count})  ·  Packs {_gen.TotalPacks} (+{t.Packs.Count})  ·  Events +{_gen.GeneratedEvents}";
            }
            var rsz = _ui.Measure(right, F(11));
            Color rc = _gen != null && _gen.TotalCameras > ArrowCamGenerator.FmmCameraLimit ? WARN : Color.White * 0.6f;
            _ui.Text(sb, right, new Vector2(r.Right - rsz.X - P(8), r.Y + (r.Height - rsz.Y) / 2f), rc, F(11));
            string left = _hoverInfo ?? "Space play/pause  ·  wheel scroll  ·  Ctrl+wheel zoom  ·  Ctrl+S save  ·  Ctrl+Z / Ctrl+Y undo/redo";
            _ui.LeftText(sb, _ui.Truncate(left, F(11), r.Width - rsz.X - P(30)), r, Color.White * 0.75f, F(11), P(8));
        }

        private void DrawToast(SpriteBatch sb)
        {
            var sz = _ui.Measure(_toast!, F(13));
            var r = new Rectangle((int)(_sw / 2f - sz.X / 2f) - P(12), _statusRect.Y - P(44), (int)sz.X + P(24), P(32));
            _ui.Rect(sb, r, Color.Black * 0.8f);
            Border(sb, r, ACCENT_GOLD * 0.6f);
            _ui.CenterText(sb, _toast!, r, Color.White, F(13));
        }

        private void DrawConfirmExit(SpriteBatch sb)
        {
            _buttons.Clear();
            _ui.Rect(sb, 0, 0, _sw, _sh, Color.Black * 0.6f);
            int w = P(460), h = P(150);
            var r = new Rectangle(_sw / 2 - w / 2, _sh / 2 - h / 2, w, h);
            _ui.Rect(sb, r, BG_PANEL);
            Border(sb, r, ACCENT_GOLD * 0.7f);
            _ui.CenterText(sb, "UNSAVED CHANGES", new Rectangle(r.X, r.Y + P(12), r.Width, P(26)), ACCENT_GOLD, F(18));
            _ui.CenterText(sb, "Save the arrow cameras before leaving?", new Rectangle(r.X, r.Y + P(44), r.Width, P(22)), Color.White * 0.8f, F(13));
            int bw = (w - P(16) * 4) / 3, by = r.Bottom - P(48);
            Button(sb, new Rectangle(r.X + P(16), by, bw, P(34)), "SAVE & EXIT", new Color(28, 96, 66), Color.White, () => { _confirmExitOpen = false; Save(exitAfter: true); });
            Button(sb, new Rectangle(r.X + P(16) * 2 + bw, by, bw, P(34)), "DISCARD", new Color(96, 32, 46), Color.White, () => { _confirmExitOpen = false; RequestBack(force: true); });
            Button(sb, new Rectangle(r.X + P(16) * 3 + bw * 2, by, bw, P(34)), "CANCEL", BG_CARD, Color.White, () => _confirmExitOpen = false);
        }
    }
}
