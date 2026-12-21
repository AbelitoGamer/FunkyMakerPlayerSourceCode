#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace FunkyMakerPlayer.UI;

/// <summary>
/// Font selector + creative interactive Font Studio creator UI
/// for .ttf / .otf fonts (or .zip / .rar / folder import).
/// Works identically with mouse/keyboard on Desktop and touch on Android.
/// </summary>
public class FontMenu : IScreenOverlay
{
    private readonly Texture2D _pixel;
    private readonly SpriteFont _font;
    private readonly FontRenderer? _fontRenderer;
    private GraphicsDevice? _graphicsDevice;

    public bool IsActive { get; set; } = false;
    public int Selection { get; set; } = 0;
    public bool SelectionConfirmed { get; private set; } = false;
    private readonly PickerTouch _touch = new();

    private List<(string name, string path)> _fonts = new();
    private FontRenderer? _previewFont = null;
    private string _selectedFontPath = "";
    private int _scrollOffset = 0;
    private int _visibleRows = 10;
    private Rectangle _addBtnRect;

    // ── Creator sub-screen state ─────────────────────────────────────────────
    private enum PickTarget { None, FontFile, ZipArchive }
    private enum EditField { None, Name, SampleText }

    private sealed class HitBox
    {
        public Rectangle Rect;
        public Action OnActivate = null!;
    }

    private sealed class SliderBar
    {
        public Rectangle TrackRect;
        public Action<float> OnValueRatio = null!;
    }

    private bool _creatorOpen = false;
    private string _fontName = "";
    private string _sampleText = "SICK!! 999  •  Funky Maker!";
    private EditField _editing = EditField.None;
    private float _cursorBlink = 0f;
    private float _pulseTime = 0f;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private MouseState _prevInputMs;
    private Point _mousePos;

    private string? _pickedFontPath = null;
    private FontRenderer? _creatorPreviewFont = null;
    private string? _creatorPreviewError = null;
    private float _previewSize = 36f;
    private int _swatchIndex = 0;

    private static readonly Color[] Swatches =
    {
        Color.White,
        new(0xFF, 0x44, 0x88),
        new(0x00, 0xEE, 0xFF),
        new(0x44, 0xEE, 0x88),
        new(0xFF, 0xBB, 0x44),
        new(0xB8, 0x66, 0xFF),
    };

    private static readonly (string Label, string Text)[] SamplePresets =
    {
        ("FNF HUD", "SICK!! 999  •  Funky Maker!"),
        ("COMBO",   "COMBO 247   SCORE: 142,850"),
        ("SPANISH", "¡Increíble! Ñandú ÁÉÍÓÚ ¿Listo?"),
        ("ABC 123", "Aa Bb Cc 0123456789 !?+-"),
    };

    private Rectangle _creatorBackRect, _creatorCreateRect;
    private Rectangle _nameBoxRect, _zipBtnRect, _folderBtnRect, _sampleBoxRect;
    private readonly List<HitBox> _creatorHits = new();
    private readonly List<SliderBar> _creatorSliders = new();
    private SliderBar? _activeSlider = null;

    private string _statusMessage = "";
    private bool _statusIsError = false;
    private float _statusTimer = 0f;

#if ANDROID
    private bool _androidPickerBusy = false;
    private string? _androidStagingDir;
    private sealed class PendingAndroidPick
    {
        public PickTarget Target;
        public string? Path;
        public string DisplayName = "";
        public bool IsFolder;
    }
    private PendingAndroidPick? _pendingPick;
    // A class, not a (EditField, string)? tuple: Interlocked.Exchange<T> only takes reference types, primitives
    // and enums; with a struct it throws NotSupportedException (crashed opening Fonts on 32-bit Android).
    private sealed class PendingAndroidText
    {
        public EditField Field;
        public string Value = "";
    }
    private PendingAndroidText? _pendingAndroidText;
#endif

    public FontMenu(Texture2D pixel, SpriteFont font, FontRenderer? fontRenderer = null)
    {
        _pixel = pixel;
        _font = font;
        _fontRenderer = fontRenderer;
    }

    public void Open(GraphicsDevice graphicsDevice)
    {
        _graphicsDevice = graphicsDevice;
        _creatorOpen = false;
        _editing = EditField.None;
        _activeSlider = null;
        TextEntry.Capturing = false;
        ClearCreatorSlots();

        ScanAvailableFonts();
        Selection = 0;
        SelectionConfirmed = false;
        _scrollOffset = 0;
        EnsureSelectionVisible();

        if (_fonts.Count > 0)
            LoadPreview(_fonts[Selection].path, graphicsDevice);
        _statusMessage = "";
        _statusTimer = 0f;
        SyncAllInput();
        IsActive = true;
    }

#if !ANDROID
    /// <summary>Dev-only hook for FMP_OPEN=fonts[:add|demo] screenshot verification.</summary>
    public void DevOpen(string sub)
    {
        if (_graphicsDevice == null) return;
        string s = (sub ?? "").Trim().ToLowerInvariant();
        if (s is "add" or "create" or "demo")
        {
            OpenCreator(_graphicsDevice);
            if (s == "demo")
            {
                _fontName = "Milky Demo";
                string? defFont = File.Exists(DefaultMods.FontPath)
                    ? DefaultMods.FontPath
                    : DefaultMods.Bundled("fonts", DefaultMods.FontFileName);
                if (!string.IsNullOrEmpty(defFont) && File.Exists(defFont))
                    AssignCreatorFont(defFont, _graphicsDevice);
                _swatchIndex = 2; // Cyan highlight for showcase
                _previewSize = 38f;
            }
        }
    }
#endif

    public void Close()
    {
        if (_creatorOpen)
            CloseCreator();
        IsActive = false;
        _editing = EditField.None;
        TextEntry.Capturing = false;
        _previewFont = null;
    }

    private void ScanAvailableFonts()
    {
        _fonts.Clear();
        string defaultName = Path.GetFileNameWithoutExtension(DefaultMods.FontFileName);

        try
        {
            string fontsDir = PlatformPaths.GetFontsPath();
            if (Directory.Exists(fontsDir))
            {
                var files = Directory.GetFiles(fontsDir);
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string file in files)
                {
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (ext != ".otf" && ext != ".ttf") continue;

                    string name = Path.GetFileNameWithoutExtension(file);
                    if (Path.GetFileName(file).Equals(DefaultMods.FontFileName, StringComparison.OrdinalIgnoreCase))
                        _fonts.Insert(0, ($"{name} (Default)", file));
                    else
                        _fonts.Add((name, file));
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FontMenu] Error scanning fonts: {ex.Message}");
        }

        bool hasDefault = _fonts.Count > 0 && _fonts[0].name.EndsWith("(Default)", StringComparison.Ordinal);
        if (!hasDefault)
        {
            string? bundled = DefaultMods.Bundled("fonts", DefaultMods.FontFileName);
            if (bundled != null && File.Exists(bundled))
                _fonts.Insert(0, ($"{defaultName} (Default)", bundled));
        }

        if (_fonts.Count == 0)
            _fonts.Add(("Default", ""));
    }

    private void EnsureSelectionVisible()
    {
        if (Selection < _scrollOffset) _scrollOffset = Selection;
        if (Selection >= _scrollOffset + _visibleRows)
            _scrollOffset = Math.Max(0, Selection - _visibleRows + 1);
    }

    private void LoadPreview(string fontPath, GraphicsDevice graphicsDevice)
    {
        _previewFont = null;
        _selectedFontPath = fontPath;

        if (!string.IsNullOrEmpty(fontPath) && File.Exists(fontPath))
        {
            try
            {
                _previewFont = new FontRenderer(graphicsDevice, fontPath);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[FontMenu] Error loading preview font: {ex.Message}");
            }
        }
    }

    public void Update(KeyboardState kb, KeyboardState prevKb, GraphicsDevice graphicsDevice)
    {
        if (!IsActive) return;
        _graphicsDevice = graphicsDevice;

        float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, 0f, 0.2f);
        _frameClock.Restart();
        _cursorBlink += dt;
        _pulseTime += dt;
        if (_statusTimer > 0f)
            _statusTimer = Math.Max(0f, _statusTimer - dt);

#if ANDROID
        var readyPick = Interlocked.Exchange(ref _pendingPick, null);
        if (readyPick != null)
        {
            _androidPickerBusy = false;
            if (!string.IsNullOrEmpty(readyPick.Path))
            {
                if (readyPick.IsFolder)
                    HandlePickedFolder(readyPick.Path, readyPick.DisplayName, graphicsDevice);
                else
                    HandlePickedFile(readyPick.Target, readyPick.Path, readyPick.DisplayName, graphicsDevice);
            }
            else
            {
                _statusMessage = "";
                _statusTimer = 0f;
            }
            SyncAllInput();
            return;
        }

        var readyText = Interlocked.Exchange(ref _pendingAndroidText, null);
        if (readyText != null)
        {
            var txt = readyText;
            if (txt.Field == EditField.Name && txt.Value.Length > 0)
                _fontName = txt.Value.Trim();
            else if (txt.Field == EditField.SampleText && txt.Value.Trim().Length > 0)
                _sampleText = txt.Value.Trim();
            SyncAllInput();
            return;
        }
#endif

        var ms = PointerInput.GetState();
        bool justClicked = ms.LeftButton == ButtonState.Pressed && _prevInputMs.LeftButton == ButtonState.Released;
        int wheelDelta = ms.ScrollWheelValue - _prevInputMs.ScrollWheelValue;
        _mousePos = ms.Position;
        _prevInputMs = ms;

        if (_creatorOpen)
        {
            UpdateCreator(kb, prevKb, justClicked, graphicsDevice);
            return;
        }

        if (justClicked && _addBtnRect.Contains(_mousePos))
        {
            OpenCreator(graphicsDevice);
            return;
        }

        if (kb.IsKeyDown(Keys.I) && !prevKb.IsKeyDown(Keys.I))
        {
            OpenCreator(graphicsDevice);
            return;
        }

        if (wheelDelta != 0 && _fonts.Count > 0)
        {
            int step = wheelDelta > 0 ? -1 : 1;
            int next = Math.Clamp(Selection + step, 0, _fonts.Count - 1);
            if (next != Selection)
            {
                Selection = next;
                EnsureSelectionVisible();
                LoadPreview(_fonts[Selection].path, graphicsDevice);
            }
        }

        var tap = _touch.Poll(Selection);
        if (tap.Select is int pick && pick >= 0 && pick < _fonts.Count && pick != Selection)
        {
            Selection = pick;
            EnsureSelectionVisible();
            LoadPreview(_fonts[Selection].path, graphicsDevice);
        }

        if (_fonts.Count > 0 && kb.IsKeyDown(Keys.Up) && !prevKb.IsKeyDown(Keys.Up))
        {
            Selection = (Selection - 1 + _fonts.Count) % _fonts.Count;
            EnsureSelectionVisible();
            LoadPreview(_fonts[Selection].path, graphicsDevice);
        }

        if (_fonts.Count > 0 && kb.IsKeyDown(Keys.Down) && !prevKb.IsKeyDown(Keys.Down))
        {
            Selection = (Selection + 1) % _fonts.Count;
            EnsureSelectionVisible();
            LoadPreview(_fonts[Selection].path, graphicsDevice);
        }

        if (tap.Confirm ||
            (kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
            (kb.IsKeyDown(Keys.Space) && !prevKb.IsKeyDown(Keys.Space)))
        {
            SelectionConfirmed = _fonts.Count > 0 && !string.IsNullOrEmpty(_selectedFontPath);
            Close();
            return;
        }

        if (tap.Cancel || (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            Close();
    }

    public string GetSelectedFontPath() => _selectedFontPath;

    // ── Creator Lifecycle & File Handling ────────────────────────────────────

    private void OpenCreator(GraphicsDevice gd)
    {
        _creatorOpen = true;
        _editing = EditField.None;
        _activeSlider = null;
        TextEntry.Capturing = false;
        TextEntry.Clear();
        _statusMessage = "";
        _statusTimer = 0f;
        SyncAllInput();
    }

    private void CloseCreator()
    {
        _creatorOpen = false;
        _editing = EditField.None;
        _activeSlider = null;
        TextEntry.Capturing = false;
        TextEntry.Clear();
        ClearCreatorSlots();
        SyncAllInput();
    }

    private void UpdateCreator(KeyboardState kb, KeyboardState prevKb, bool justClicked, GraphicsDevice gd)
    {
        _touch.Sync();

#if ANDROID
        if (_androidPickerBusy)
        {
            if (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape))
                _androidPickerBusy = false;
            return;
        }
#endif

        if (_editing != EditField.None)
        {
            string typed = TextEntry.Drain();
            if (typed.Length > 0)
            {
                foreach (char c in typed)
                {
                    if (c < ' ') continue;
                    if (_editing == EditField.Name && _fontName.Length < 36) _fontName += c;
                    else if (_editing == EditField.SampleText && _sampleText.Length < 48) _sampleText += c;
                }
            }
            if (kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back))
            {
                if (_editing == EditField.Name && _fontName.Length > 0) _fontName = _fontName[..^1];
                else if (_editing == EditField.SampleText && _sampleText.Length > 0) _sampleText = _sampleText[..^1];
            }
            if ((kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
                (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            {
                _editing = EditField.None;
                TextEntry.Capturing = false;
            }
            Rectangle activeBox = _editing == EditField.Name ? _nameBoxRect : _sampleBoxRect;
            if (justClicked && !activeBox.Contains(_mousePos))
            {
                _editing = EditField.None;
                TextEntry.Capturing = false;
            }
            else
            {
                return;
            }
        }

        if (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape))
        {
            CloseCreator();
            return;
        }

        if (_prevInputMs.LeftButton == ButtonState.Pressed && _activeSlider != null)
        {
            float t = Math.Clamp((_mousePos.X - _activeSlider.TrackRect.X) / (float)Math.Max(1, _activeSlider.TrackRect.Width), 0f, 1f);
            _activeSlider.OnValueRatio(t);
            return;
        }
        if (_prevInputMs.LeftButton != ButtonState.Pressed)
            _activeSlider = null;

        if (!justClicked) return;

        if (_creatorBackRect.Contains(_mousePos)) { CloseCreator(); return; }
        if (_creatorCreateRect.Contains(_mousePos)) { SubmitCreate(gd); return; }
        if (_zipBtnRect.Contains(_mousePos)) { StartPickFile(PickTarget.ZipArchive, gd); return; }
        if (_folderBtnRect.Contains(_mousePos)) { StartPickFolder(gd); return; }

        foreach (var sl in _creatorSliders)
        {
            var expanded = new Rectangle(sl.TrackRect.X - 4, sl.TrackRect.Y - 6, sl.TrackRect.Width + 8, sl.TrackRect.Height + 12);
            if (expanded.Contains(_mousePos))
            {
                _activeSlider = sl;
                float t = Math.Clamp((_mousePos.X - sl.TrackRect.X) / (float)Math.Max(1, sl.TrackRect.Width), 0f, 1f);
                sl.OnValueRatio(t);
                return;
            }
        }

        if (_nameBoxRect.Contains(_mousePos))
        {
#if ANDROID
            LaunchAndroidTextPrompt(EditField.Name, "Font Name", "Name for the new font:", _fontName);
#else
            _editing = EditField.Name;
            TextEntry.Clear();
            TextEntry.Capturing = true;
#endif
            return;
        }

        if (_sampleBoxRect.Contains(_mousePos))
        {
#if ANDROID
            LaunchAndroidTextPrompt(EditField.SampleText, "Preview Text", "Type text to preview this font:", _sampleText);
#else
            _editing = EditField.SampleText;
            TextEntry.Clear();
            TextEntry.Capturing = true;
#endif
            return;
        }

        foreach (var hb in _creatorHits)
        {
            if (hb.Rect.Contains(_mousePos))
            {
                hb.OnActivate();
                return;
            }
        }
    }

#if ANDROID
    private void LaunchAndroidTextPrompt(EditField field, string title, string prompt, string cur)
    {
        if (_androidPickerBusy) return;
        _androidPickerBusy = true;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            string? entered = await TextEntry.PromptAsync(title, prompt, cur, password: false);
            _androidPickerBusy = false;
            if (entered != null)
                Interlocked.Exchange(ref _pendingAndroidText,
                    new PendingAndroidText { Field = field, Value = entered.Length == 0 ? " " : entered });
        });
    }
#endif

    private void StartPickFile(PickTarget target, GraphicsDevice gd)
    {
        (string filter, string title) = target == PickTarget.ZipArchive
            ? ("Font Archive (*.zip;*.rar)\0*.ZIP;*.zip;*.RAR;*.rar\0All Files (*.*)\0*.*\0\0", "Select Font Archive (.zip / .rar)")
            : ("Font Files (*.ttf;*.otf)\0*.TTF;*.ttf;*.OTF;*.otf\0All Files (*.*)\0*.*\0\0", "Select Font File (.ttf / .otf)");

#if ANDROID
        _androidPickerBusy = true;
        _androidStagingDir ??= Path.Combine(Path.GetTempPath(), "fmp_font_ui_" + Guid.NewGuid().ToString("N")[..8]);
        string staging = _androidStagingDir;
        SetStatus("Opening file picker...", isError: false, duration: 60f);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var (path, display) = await PlatformPaths.OpenSingleFileToStagingAsync(staging);
            Interlocked.Exchange(ref _pendingPick, new PendingAndroidPick
            {
                Target = target, Path = path, DisplayName = display, IsFolder = false
            });
        });
#elif !BLAZORGL
        var files = PlatformPaths.PickDesktopFiles(filter, title, allowMultiSelect: false);
        SyncAllInput();
        if (files.Count == 0) return;
        HandlePickedFile(target, files[0], Path.GetFileName(files[0]), gd);
#endif
    }

    private void StartPickFolder(GraphicsDevice gd)
    {
#if ANDROID
        _androidPickerBusy = true;
        SetStatus("Opening folder picker...", isError: false, duration: 60f);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var (stagingDir, folderName) = await PlatformPaths.OpenDirectoryPickerToStagingAsync();
            Interlocked.Exchange(ref _pendingPick, new PendingAndroidPick
            {
                Target = PickTarget.None, Path = stagingDir, DisplayName = folderName, IsFolder = true
            });
        });
#elif !BLAZORGL
        string? dir = PlatformPaths.PickDesktopFolder("Select Folder Containing Font (.ttf / .otf)");
        SyncAllInput();
        if (!string.IsNullOrEmpty(dir))
            HandlePickedFolder(dir, Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), gd);
#endif
    }

    private void HandlePickedFolder(string folderPath, string displayName, GraphicsDevice gd)
    {
        try
        {
            string? preferred = !string.IsNullOrWhiteSpace(_fontName) ? _fontName : null;
            var res = FontImporter.ImportFromFolder(folderPath, gd, preferred);
            ApplyFinishedImport(res, gd);
        }
        finally
        {
#if ANDROID
            try { if (Directory.Exists(folderPath)) Directory.Delete(folderPath, true); } catch { }
#endif
        }
    }

    private void HandlePickedFile(PickTarget target, string path, string displayName, GraphicsDevice gd)
    {
        if (target == PickTarget.ZipArchive)
        {
            string? preferred = string.IsNullOrWhiteSpace(_fontName) ? null : _fontName;
            var res = FontImporter.ImportFromArchive(path, gd, preferred);
            ApplyFinishedImport(res, gd);
            return;
        }

        string ext = Path.GetExtension(displayName);
        if (!string.Equals(ext, ".ttf", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(ext, ".otf", StringComparison.OrdinalIgnoreCase))
        {
            SetStatus("Please select a .ttf or .otf font file.", isError: true, duration: 4.0f);
            return;
        }

        AssignCreatorFont(path, gd, displayName);
    }

    private void AssignCreatorFont(string path, GraphicsDevice gd, string? displayName = null)
    {
        _creatorPreviewError = null;
        try
        {
            var loaded = new FontRenderer(gd, path);
            _creatorPreviewFont = loaded;
            _pickedFontPath = path;
            if (string.IsNullOrWhiteSpace(_fontName))
                _fontName = Path.GetFileNameWithoutExtension(displayName ?? path);
        }
        catch (Exception ex)
        {
            _creatorPreviewFont = null;
            _pickedFontPath = null;
            _creatorPreviewError = ex.Message;
            SetStatus($"Invalid font: {ex.Message}", isError: true, duration: 4.5f);
        }
    }

    private void SubmitCreate(GraphicsDevice gd)
    {
        var res = FontImporter.ImportFromFile(_pickedFontPath, gd, _fontName);
        ApplyFinishedImport(res, gd);
    }

    private void ApplyFinishedImport(FontImporter.ImportResult res, GraphicsDevice gd)
    {
        if (!res.Success || string.IsNullOrEmpty(res.FontFilePath))
        {
            SetStatus(res.Message, isError: true, duration: 5.0f);
            return;
        }

        CloseCreator();
        ScanAvailableFonts();
        int idx = _fonts.FindIndex(f => string.Equals(f.path, res.FontFilePath, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            Selection = idx;
            EnsureSelectionVisible();
            LoadPreview(_fonts[Selection].path, gd);
        }
        SetStatus(res.Message, isError: false, duration: 4.5f);
    }

    private void ClearCreatorSlots()
    {
        _pickedFontPath = null;
        _creatorPreviewFont = null;
        _creatorPreviewError = null;
        _fontName = "";
#if ANDROID
        if (!string.IsNullOrEmpty(_androidStagingDir))
        {
            try { if (Directory.Exists(_androidStagingDir)) Directory.Delete(_androidStagingDir, true); } catch { }
            _androidStagingDir = null;
        }
#endif
    }

    private void SyncAllInput()
    {
        _touch.Sync();
        _prevInputMs = PointerInput.GetState();
        _mousePos = _prevInputMs.Position;
    }

    private void SetStatus(string msg, bool isError, float duration)
    {
        _statusMessage = msg;
        _statusIsError = isError;
        _statusTimer = duration;
    }

    private static int Sc(float base720, float u, int minPx = 8)
        => Math.Max(minPx, (int)MathF.Round(base720 * u));

    // ── Main Selector Screen Draw ────────────────────────────────────────────

    public void Draw(SpriteBatch spriteBatch, int screenWidth, int screenHeight)
    {
        if (!IsActive) return;

        if (_creatorOpen)
        {
            DrawCreator(spriteBatch, screenWidth, screenHeight);
            return;
        }

        int sw = screenWidth;
        int sh = screenHeight;
        Color pink = new Color(0xFF, 0x44, 0x88);
        Color cyan = new Color(0x00, 0xEE, 0xFF);
        Color green = new Color(0x44, 0xEE, 0x88);
        Color amber = new Color(0xFF, 0xBB, 0x44);

        DrawRect(spriteBatch, 0, 0, sw, sh, Color.Black * 0.92f);

        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        _touch.BeginRows();
        DrawRect(spriteBatch, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(spriteBatch, 0, hh - 2, sw, 3, pink * 0.8f);
        DrawRect(spriteBatch, 0, 0, 4, hh, pink);

        DrawText(spriteBatch, "SELECT FONT", new Vector2(20 * u, 6 * u), pink,
            Math.Clamp((int)(sh * 0.055f), 32, 64), 1.1f);

        _touch.DrawHeaderButtons(spriteBatch, _pixel, _font, _fontRenderer, sw, sh, pink);

        // Left panel: font list + Add button
        float listX = 20f * u;
        float listW = sw * 0.36f;
        float listY = hh + 14f * u;
        float itemH = 42f * u;

        int footerH = Math.Clamp((int)(32f * u), 24, 48);
        int addBtnH = Math.Clamp((int)(42f * u), 36, 56);
        int addBtnY = sh - footerH - addBtnH - (int)(8f * u);
        _addBtnRect = new Rectangle((int)listX, addBtnY, (int)listW, addBtnH);

        float availListH = Math.Max(itemH, addBtnY - listY - 8f * u);
        _visibleRows = Math.Max(3, (int)(availListH / itemH));
        EnsureSelectionVisible();

        DrawRect(spriteBatch, (int)listX - 4, (int)listY - 6, (int)listW + 8, (int)(addBtnY - listY), new Color(15, 15, 25) * 0.85f);

        int endIdx = Math.Min(_fonts.Count, _scrollOffset + _visibleRows);
        for (int i = _scrollOffset; i < endIdx; i++)
        {
            int rowIdx = i - _scrollOffset;
            float y = listY + rowIdx * itemH;
            bool sel = i == Selection;

            _touch.AddRow(i, new Rectangle((int)listX, (int)y - 2, (int)listW, (int)itemH - 4));
            if (sel)
            {
                DrawRect(spriteBatch, (int)listX, (int)y - 2, (int)listW, (int)itemH - 4, pink * 0.28f);
                DrawRect(spriteBatch, (int)listX, (int)y - 2, 4, (int)itemH - 4, pink);
            }

            Color textColor = sel ? Color.White : Color.White * 0.72f;
            int textSize = Math.Clamp((int)(itemH * 0.48f), 16, 36);
            DrawText(spriteBatch, _fonts[i].name, new Vector2(listX + 12 * u, y + 7 * u), textColor, textSize, 0.7f);
        }

        DrawButton(spriteBatch, _addBtnRect, "+ ADD FONT", _addBtnRect.Contains(_mousePos), green, u);

        // Right panel: Creative Typography Showcase
        float previewX = listX + listW + 24f * u;
        float previewW = sw - previewX - 24f * u;
        float previewY = listY - 6f;
        float previewH = addBtnY + addBtnH - previewY;
        var pRect = new Rectangle((int)previewX, (int)previewY, (int)previewW, (int)previewH);
        DrawBoxOutline(spriteBatch, pRect, new Color(14, 16, 26) * 0.95f, pink * 0.35f);

        if (_previewFont != null)
        {
            int pPad = Sc(16, u);
            string selName = Selection >= 0 && Selection < _fonts.Count ? _fonts[Selection].name : "Font";

            // Hero Aa + Title
            int heroSz = Math.Clamp((int)(previewH * 0.14f), 36, Sc(76, u));
            _previewFont.DrawString(spriteBatch, "Aa", new Vector2(pRect.X + pPad, pRect.Y + pPad - 4), pink, heroSz);
            Vector2 aaSz = _previewFont.MeasureString("Aa", heroSz);

            int titleSz = Math.Clamp((int)(previewH * 0.068f), 20, Sc(38, u));
            _previewFont.DrawString(spriteBatch, selName, new Vector2(pRect.X + pPad + aaSz.X + Sc(16, u), pRect.Y + pPad + (heroSz - titleSz) * 0.25f), Color.White, titleSz);
            int tagSz = Math.Clamp((int)(previewH * 0.036f), 13, Sc(20, u));
            _previewFont.DrawString(spriteBatch, "Funky Maker Player!", new Vector2(pRect.X + pPad + aaSz.X + Sc(16, u), pRect.Y + pPad + titleSz + Sc(12, u)), cyan * 0.9f, tagSz);

            int hudY = pRect.Y + pPad + heroSz + Sc(14, u);
            int hudH = Math.Clamp((int)(previewH * 0.24f), 74, Sc(132, u));
            var hudBox = new Rectangle(pRect.X + pPad, hudY, pRect.Width - pPad * 2, hudH);
            DrawHudPreviewStrip(spriteBatch, _previewFont, hudBox, u, green, amber, cyan, pink);

            // Glyph showcase below HUD mockup
            int gy = hudBox.Bottom + Sc(16, u);
            int gSz = Math.Clamp((int)(previewH * 0.050f), 16, Sc(28, u));
            string[] lines =
            {
                "ABCDEFGHIJKLMNOPQRSTUVWXYZ",
                "abcdefghijklmnopqrstuvwxyz",
                "0123456789   ! ? . , : + -   Ñáéíóú"
            };
            foreach (string line in lines)
            {
                if (gy + gSz > pRect.Bottom - pPad) break;
                _previewFont.DrawString(spriteBatch, line, new Vector2(pRect.X + pPad, gy), Color.White * 0.85f, gSz);
                gy += gSz + Sc(12, u);
            }
        }
        else
        {
            int nf = Math.Clamp((int)(previewH * 0.045f), 16, 26);
            Vector2 m = MeasureText("Font preview unavailable", nf, 0.6f);
            DrawText(spriteBatch, "Font preview unavailable",
                new Vector2(pRect.Center.X - m.X / 2f, pRect.Center.Y - m.Y / 2f), Color.White * 0.4f, nf, 0.6f);
        }

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stCol = _statusIsError ? new Color(0xFF, 0x55, 0x66) : green;
            int sf = Math.Clamp((int)(sh * 0.022f), 13, 22);
            Vector2 sm = MeasureText(_statusMessage, sf, 0.55f);
            DrawText(spriteBatch, _statusMessage, new Vector2((sw - sm.X) / 2f, sh - sm.Y - 6 * u), stCol, sf, 0.55f);
        }
        else
        {
            string hint = PickerTouch.HintText + (PointerInput.IsTouch ? "" : "   |   I: add");
            int hintSize = Math.Clamp((int)(sh * 0.022f), 12, 22);
            Vector2 hintMeasure = MeasureText(hint, hintSize, 0.52f);
            DrawText(spriteBatch, hint, new Vector2(sw / 2f - hintMeasure.X / 2f, sh - hintMeasure.Y - 6 * u),
                Color.White * 0.45f, hintSize, 0.52f);
        }
    }

    private void DrawHudPreviewStrip(SpriteBatch sb, FontRenderer font, Rectangle r, float u, Color green, Color amber, Color cyan, Color pink)
    {
        DrawBoxOutline(sb, r, new Color(8, 10, 18), cyan * 0.35f);
        int pad = Sc(10, u);
        int topSz = Math.Clamp((int)(r.Height * 0.24f), 14, Sc(24, u));
        font.DrawString(sb, "SCORE: 142,850", new Vector2(r.X + pad, r.Y + pad), Color.White * 0.92f, topSz);
        Vector2 missSz = font.MeasureString("MISSES: 0", topSz);
        font.DrawString(sb, "MISSES: 0", new Vector2(r.Right - pad - missSz.X, r.Y + pad), green, topSz);

        float pulse = 1f + 0.05f * MathF.Sin(_pulseTime * 5f);
        int sickSz = Math.Clamp((int)(r.Height * 0.36f * pulse), 18, Sc(40, u));
        int row2Y = r.Y + pad + topSz + Sc(10, u);
        font.DrawString(sb, "SICK!!", new Vector2(r.X + pad, row2Y), cyan, sickSz);
        Vector2 sm = font.MeasureString("SICK!!", sickSz);
        int subSz = Math.Clamp((int)(r.Height * 0.26f), 14, Sc(26, u));
        font.DrawString(sb, "COMBO 247", new Vector2(r.X + pad + sm.X + Sc(18, u), row2Y + (sickSz - subSz) * 0.45f), amber, subSz);
    }

    // ── Creative Font Studio Creator UI ──────────────────────────────────────

    private void DrawCreator(SpriteBatch sb, int sw, int sh)
    {
        _creatorHits.Clear();
        _creatorSliders.Clear();
        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        Color pink = new Color(0xFF, 0x44, 0x88);
        Color cyan = new Color(0x00, 0xEE, 0xFF);
        Color green = new Color(0x44, 0xEE, 0x88);
        Color amber = new Color(0xFF, 0xBB, 0x44);

        DrawRect(sb, 0, 0, sw, sh, new Color(10, 10, 18));

        // Header
        DrawRect(sb, 0, 0, sw, hh, new Color(18, 14, 28));
        DrawRect(sb, 0, hh - 2, sw, 2, pink * 0.75f);
        DrawRect(sb, 0, 0, 4, hh, pink);
        DrawText(sb, "ADD FONT", new Vector2(20 * u, 6 * u), pink,
            Math.Clamp((int)(sh * 0.052f), 28, Sc(56, u)), 1.2f);

        int bh = (int)(hh * 0.72f);
        int bw = (int)(bh * 2.8f);
        int bgap = Math.Max(8, bh / 3);
        int by = (hh - bh) / 2;
        bool readyToCreate = _creatorPreviewFont != null;
        _creatorCreateRect = new Rectangle(sw - bgap - bw, by, bw, bh);
        _creatorBackRect = new Rectangle(_creatorCreateRect.X - bgap - bw, by, bw, bh);
        DrawButton(sb, _creatorBackRect, "BACK", _creatorBackRect.Contains(_mousePos), Color.White * 0.45f, u);
        DrawButton(sb, _creatorCreateRect, "CREATE", _creatorCreateRect.Contains(_mousePos),
            readyToCreate ? green : green * 0.45f, u);

        int pad = Math.Clamp(Sc(16, u), 12, Sc(28, u));
        int rawW = sw - pad * 2;
        int contentW = Math.Min(rawW, Sc(1340, u));
        int layoutX = pad + (rawW - contentW) / 2;
        int y = hh + Math.Clamp(Sc(10, u), 6, Sc(16, u));
        int rowGap = Math.Clamp(Sc(8, u), 6, Sc(12, u));

        // Row 1: Font Name + .ZIP/.RAR + FOLDER
        int nameH = Math.Clamp(Sc(36, u), 32, Sc(44, u));
        int quickW = Math.Clamp((int)(contentW * 0.145f), Sc(126, u), Sc(185, u));
        int folderW = Math.Clamp((int)(contentW * 0.135f), Sc(116, u), Sc(170, u));
        _nameBoxRect = new Rectangle(layoutX, y, contentW - quickW - folderW - rowGap * 2, nameH);
        _zipBtnRect = new Rectangle(_nameBoxRect.Right + rowGap, y, quickW, nameH);
        _folderBtnRect = new Rectangle(_zipBtnRect.Right + rowGap, y, folderW, nameH);

        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Y, _nameBoxRect.Width, _nameBoxRect.Height, new Color(20, 22, 36));
        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Bottom - 2, _nameBoxRect.Width, 2,
            _editing == EditField.Name ? pink : Color.White * 0.35f);
        int nf = Math.Clamp((int)(sh * 0.024f), 14, Sc(22, u));
        string caret = _editing == EditField.Name && ((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "";
        string shownName = string.IsNullOrEmpty(_fontName) && _editing != EditField.Name
            ? "Font Name (tap/click to rename)"
            : $"Name: {_fontName}{caret}";
        DrawText(sb, shownName, new Vector2(_nameBoxRect.X + 12 * u, _nameBoxRect.Y + (nameH - nf) * 0.45f),
            string.IsNullOrEmpty(_fontName) && _editing != EditField.Name ? Color.White * 0.45f : Color.White, nf, 0.65f);

        DrawButton(sb, _zipBtnRect, ".ZIP / .RAR", _zipBtnRect.Contains(_mousePos), amber, u);
        DrawButton(sb, _folderBtnRect, "FOLDER", _folderBtnRect.Contains(_mousePos), cyan * 0.85f, u);
        y += nameH + rowGap;

        // Row 2: Left Pane (Font File + Playground Controls) + Right Pane (Live Font Studio)
        int footerH = Math.Clamp(Sc(24, u), 20, Sc(32, u));
        int bodyBottom = sh - footerH - Math.Max(4, Sc(4, u));
        int bodyH = Math.Max(220, bodyBottom - y);
        int paneGap = Math.Clamp(Sc(12, u), 10, Sc(16, u));
        int leftW = Math.Clamp((int)(contentW * 0.44f), Sc(320, u), Sc(560, u));
        int rightW = contentW - leftW - paneGap;

        int fileH = Math.Clamp((int)(bodyH * 0.24f), 84, Sc(118, u));
        DrawCreatorFileCard(sb, new Rectangle(layoutX, y, leftW, fileH), u, sh, pink, green, amber);

        int playY = y + fileH + rowGap;
        int playH = Math.Max(130, bodyH - fileH - rowGap);
        DrawCreatorPlaygroundCard(sb, new Rectangle(layoutX, playY, leftW, playH), u, sh, cyan, pink, amber);

        DrawCreatorStudioPane(sb, new Rectangle(layoutX + leftW + paneGap, y, rightW, bodyH), pink, readyToCreate, u, sh, cyan, green, amber);

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stColor = _statusIsError ? new Color(0xFF, 0x55, 0x66) : green;
            int sf = Math.Clamp((int)(sh * 0.021f), 12, Sc(20, u));
            Vector2 ssz = MeasureText(_statusMessage, sf, 0.58f);
            DrawText(sb, _statusMessage, new Vector2((sw - ssz.X) / 2f, sh - ssz.Y - 4 * u), stColor, sf, 0.58f);
        }
        else
        {
            string cHint = "Pick a .TTF or .OTF font (or .ZIP / Folder), test your text in the studio, and tap CREATE.";
            int hf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
            Vector2 hsz = MeasureText(cHint, hf, 0.54f);
            DrawText(sb, cHint, new Vector2((sw - hsz.X) / 2f, sh - hsz.Y - 4 * u), Color.White * 0.45f, hf, 0.54f);
        }
    }

    private void DrawCreatorFileCard(SpriteBatch sb, Rectangle r, float u, int sh, Color pink, Color green, Color amber)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), pink * 0.5f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int titleF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 11, Sc(15, u));

        bool hasFont = _creatorPreviewFont != null;
        int btnW = Math.Clamp((int)(r.Width * 0.36f), Sc(126, u), Sc(180, u));
        int btnH = Math.Clamp(r.Height - pad * 2, 36, Sc(62, u));
        var pickR = new Rectangle(r.Right - pad - btnW, r.Y + (r.Height - btnH) / 2, btnW, btnH);

        int infoW = Math.Max(100, pickR.X - pad - (r.X + pad));
        DrawText(sb, "Font File (.TTF / .OTF)", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, titleF, 0.6f);
        string badge = !string.IsNullOrEmpty(_creatorPreviewError) ? "ERR" : (hasFont ? "READY" : "REQ");
        Color badgeCol = !string.IsNullOrEmpty(_creatorPreviewError) ? new Color(0xFF, 0x55, 0x66) : (hasFont ? green : amber);
        DrawBadgeRight(sb, r.X + pad + infoW, r.Y + pad - 1, badge, badgeCol, Math.Max(10, subF - 1));

        string stateLine = !string.IsNullOrEmpty(_creatorPreviewError)
            ? "Error: Unreadable font"
            : (hasFont ? "Font: Ready to preview & install" : "Font: Not selected");
        Color stCol = !string.IsNullOrEmpty(_creatorPreviewError) ? new Color(0xFF, 0x55, 0x66) : (hasFont ? green * 0.9f : Color.White * 0.55f);
        DrawText(sb, stateLine, new Vector2(r.X + pad, r.Y + pad + titleF + Sc(8, u)), stCol, subF, 0.5f);

        DrawButton(sb, pickR, hasFont ? "CHANGE FONT" : "PICK .TTF / .OTF", pickR.Contains(_mousePos), hasFont ? green : pink, u);
        _creatorHits.Add(new HitBox { Rect = pickR, OnActivate = () => StartPickFile(PickTarget.FontFile, _graphicsDevice!) });
    }

    private void DrawCreatorPlaygroundCard(SpriteBatch sb, Rectangle r, float u, int sh, Color cyan, Color pink, Color amber)
    {
        DrawBoxOutline(sb, r, new Color(16, 18, 29), cyan * 0.35f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int gap = Math.Clamp(Sc(7, u), 5, Sc(10, u));
        int innerW = r.Width - pad * 2;
        int hdrF = Math.Clamp((int)(sh * 0.021f), 12, Sc(18, u));
        DrawText(sb, "Test Playground", new Vector2(r.X + pad, r.Y + pad - 1), Color.White * 0.92f, hdrF, 0.56f);

        // 1. Sample text input box
        int boxY = r.Y + pad + hdrF + Sc(6, u);
        int boxH = Math.Clamp(Sc(36, u), 30, Sc(44, u));
        _sampleBoxRect = new Rectangle(r.X + pad, boxY, innerW, boxH);
        DrawBoxOutline(sb, _sampleBoxRect, new Color(10, 12, 20), _editing == EditField.SampleText ? cyan : Color.White * 0.2f);
        int sf = Math.Clamp((int)(sh * 0.020f), 12, Sc(18, u));
        string caret = _editing == EditField.SampleText && ((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "";
        DrawText(sb, _sampleText + caret, new Vector2(_sampleBoxRect.X + Sc(10, u), _sampleBoxRect.Y + (boxH - sf) * 0.45f), Color.White * 0.92f, sf, 0.55f);

        // 2. Quick sample preset chips
        int chipY = boxY + boxH + gap;
        int chipH = Math.Clamp(Sc(28, u), 24, Sc(34, u));
        int chipW = (innerW - gap * 3) / 4;
        for (int i = 0; i < SamplePresets.Length; i++)
        {
            int cx = r.X + pad + i * (chipW + gap);
            int cw = i == 3 ? (r.Right - pad - cx) : chipW;
            var cr = new Rectangle(cx, chipY, cw, chipH);
            bool active = string.Equals(_sampleText, SamplePresets[i].Text, StringComparison.Ordinal);
            bool hover = cr.Contains(_mousePos);
            DrawBoxOutline(sb, cr, active ? cyan * 0.20f : new Color(18, 21, 34), (active || hover) ? cyan : Color.White * 0.16f);
            int cf = Math.Clamp((int)(chipH * 0.44f), 10, Sc(14, u));
            Vector2 cm = MeasureText(SamplePresets[i].Label, cf, 0.5f);
            DrawText(sb, SamplePresets[i].Label, new Vector2(cr.Center.X - cm.X / 2f, cr.Center.Y - cm.Y / 2f),
                active ? Color.White : cyan * 0.85f, cf, 0.5f);
            string capTxt = SamplePresets[i].Text;
            _creatorHits.Add(new HitBox { Rect = cr, OnActivate = () => _sampleText = capTxt });
        }

        // 3. Size slider
        int slY = chipY + chipH + gap;
        int slH = Math.Clamp(Sc(50, u), 42, Sc(62, u));
        DrawSliderCard(sb, new Rectangle(r.X + pad, slY, innerW, slH), "Preview Size", $"{_previewSize:0} px",
            _previewSize, 20f, 64f, 2f, v => _previewSize = MathF.Round(v), amber, u, sh);

        // 4. Color swatches row
        int swY = slY + slH + gap;
        int swH = Math.Max(28, Math.Min(Sc(42, u), r.Bottom - pad - swY));
        int swW = (innerW - gap * (Swatches.Length - 1)) / Swatches.Length;
        for (int i = 0; i < Swatches.Length; i++)
        {
            int sx = r.X + pad + i * (swW + gap);
            int wCell = i == Swatches.Length - 1 ? (r.Right - pad - sx) : swW;
            var sr = new Rectangle(sx, swY, wCell, swH);
            bool sel = _swatchIndex == i;
            DrawBoxOutline(sb, sr, Swatches[i] * (sel ? 0.95f : 0.60f), sel ? Color.White : Color.White * 0.25f);
            if (sel)
                DrawBoxOutline(sb, new Rectangle(sr.X + 2, sr.Y + 2, sr.Width - 4, sr.Height - 4), Color.Transparent, Color.Black * 0.65f);
            int cap = i;
            _creatorHits.Add(new HitBox { Rect = sr, OnActivate = () => _swatchIndex = cap });
        }
    }

    private void DrawCreatorStudioPane(SpriteBatch sb, Rectangle r, Color accent, bool ready, float u, int sh, Color cyan, Color green, Color amber)
    {
        DrawBoxOutline(sb, r, new Color(14, 16, 26), accent * 0.55f);
        int pad = Math.Clamp(Sc(12, u), 8, Sc(16, u));
        int hdrF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        DrawText(sb, "LIVE FONT STUDIO", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.58f);

        Color readyCol = ready ? green : amber;
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, ready ? "READY" : "PICK FONT", readyCol, Math.Max(11, hdrF - Sc(4, u)));

        int topY = r.Y + pad + hdrF + Sc(8, u);
        var canvas = new Rectangle(r.X + pad, topY, r.Width - pad * 2, Math.Max(140, r.Bottom - pad - topY));
        DrawBoxOutline(sb, canvas, new Color(8, 10, 17), Color.White * 0.12f);

        FontRenderer? activeFont = _creatorPreviewFont ?? _fontRenderer;
        Color sampleCol = Swatches[_swatchIndex];
        int cPad = Sc(12, u);

        if (activeFont != null)
        {
            float alpha = _creatorPreviewFont != null ? 1f : 0.35f;

            // 1. Giant Aa + custom sample text
            int heroSz = Math.Clamp((int)(canvas.Height * 0.15f), 34, Sc(70, u));
            activeFont.DrawString(sb, "Aa", new Vector2(canvas.X + cPad, canvas.Y + cPad - 4), accent * alpha, heroSz);
            Vector2 aaSz = activeFont.MeasureString("Aa", heroSz);

            string titleDisplay = string.IsNullOrWhiteSpace(_fontName) ? "Your Font" : _fontName.Trim();
            int titleSz = Math.Clamp((int)(canvas.Height * 0.065f), 18, Sc(32, u));
            activeFont.DrawString(sb, titleDisplay,
                new Vector2(canvas.X + cPad + aaSz.X + Sc(14, u), canvas.Y + cPad + (heroSz - titleSz) * 0.4f),
                Color.White * alpha, titleSz);

            int sampleY = canvas.Y + cPad + heroSz + Sc(10, u);
            int sampleSz = Math.Clamp((int)(_previewSize * u), 18, Math.Min(Sc(64, u), (int)(canvas.Height * 0.16f)));
            string shownSample = string.IsNullOrWhiteSpace(_sampleText) ? "Funky Maker Player!" : _sampleText;
            activeFont.DrawString(sb, shownSample, new Vector2(canvas.X + cPad, sampleY), sampleCol * alpha, sampleSz);

            // 2. Mini In-Game HUD preview box
            int hudY = sampleY + sampleSz + Sc(18, u);
            int hudH = Math.Clamp((int)(canvas.Height * 0.25f), 68, Sc(124, u));
            if (hudY + hudH < canvas.Bottom - Sc(56, u))
            {
                var hudRect = new Rectangle(canvas.X + cPad, hudY, canvas.Width - cPad * 2, hudH);
                DrawHudPreviewStrip(sb, activeFont, hudRect, u, green * alpha, amber * alpha, cyan * alpha, accent * alpha);

                // 3. Glyph coverage strip below HUD
                int gy = hudRect.Bottom + Sc(14, u);
                int gSz = Math.Clamp((int)(canvas.Height * 0.050f), 14, Sc(24, u));
                if (gy + gSz * 2 + 12 < canvas.Bottom - cPad)
                {
                    activeFont.DrawString(sb, "ABCDEFGHIJKLMNOPQRSTUVWXYZ", new Vector2(canvas.X + cPad, gy), Color.White * (0.78f * alpha), gSz);
                    activeFont.DrawString(sb, "0123456789   ¡!¿?.,:+-   Ñáéíóú", new Vector2(canvas.X + cPad, gy + gSz + Sc(8, u)), Color.White * (0.65f * alpha), gSz);
                }
            }

            if (_creatorPreviewFont == null)
            {
                int bf = Math.Clamp(Sc(14, u), 12, Sc(16, u));
                string hint = "Pick a .TTF or .OTF file to preview it live";
                Vector2 hm = MeasureText(hint, bf, 0.5f);
                DrawText(sb, hint, new Vector2(canvas.Center.X - hm.X / 2f, canvas.Bottom - hm.Y - Sc(10, u)), amber * 0.8f, bf, 0.5f);
            }
        }
    }

    // ── Shared UI Primitives ─────────────────────────────────────────────────

    private void DrawSliderCard(SpriteBatch sb, Rectangle r, string label, string valueText,
        float value, float min, float max, float step, Action<float> onChange, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), Color.White * 0.16f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 11, Sc(16, u));
        DrawText(sb, label, new Vector2(r.X + pad, r.Y + Sc(5, u)), Color.White * 0.85f, tf, 0.52f);
        Vector2 vsz = MeasureText(valueText, tf, 0.52f);
        DrawText(sb, valueText, new Vector2(r.Right - pad - vsz.X, r.Y + Sc(5, u)), accent, tf, 0.52f);

        int btnW = Math.Clamp(Sc(22, u), 20, Sc(28, u));
        int btnH = Math.Clamp(Sc(18, u), 16, Sc(24, u));
        int trackY = r.Bottom - Sc(7, u) - btnH / 2;
        var minusR = new Rectangle(r.X + pad, trackY - btnH / 2, btnW, btnH);
        var plusR = new Rectangle(r.Right - pad - btnW, trackY - btnH / 2, btnW, btnH);
        DrawButton(sb, minusR, "-", minusR.Contains(_mousePos), Color.White * 0.5f, u);
        DrawButton(sb, plusR, "+", plusR.Contains(_mousePos), Color.White * 0.5f, u);
        _creatorHits.Add(new HitBox { Rect = minusR, OnActivate = () => onChange(Math.Clamp(value - step, min, max)) });
        _creatorHits.Add(new HitBox { Rect = plusR, OnActivate = () => onChange(Math.Clamp(value + step, min, max)) });

        int trPad = Sc(6, u);
        int trackH = Math.Clamp(Sc(8, u), 6, Sc(10, u));
        var trackRect = new Rectangle(minusR.Right + trPad, trackY - trackH / 2, Math.Max(30, plusR.X - trPad - (minusR.Right + trPad)), trackH);
        float t = Math.Clamp((value - min) / Math.Max(0.0001f, max - min), 0f, 1f);
        DrawRect(sb, trackRect.X, trackRect.Y, trackRect.Width, trackRect.Height, Color.Black * 0.65f);
        DrawRect(sb, trackRect.X, trackRect.Y, (int)(trackRect.Width * t), trackRect.Height, accent * 0.85f);
        DrawRect(sb, trackRect.X + (int)(trackRect.Width * t) - 2, trackRect.Y - 3, 4, trackRect.Height + 6, Color.White);

        _creatorSliders.Add(new SliderBar
        {
            TrackRect = trackRect,
            OnValueRatio = ratio => onChange(Math.Clamp(min + ratio * (max - min), min, max))
        });
    }

    private void DrawButton(SpriteBatch sb, Rectangle r, string label, bool hover, Color accent, float u)
    {
        DrawBoxOutline(sb, r, hover ? accent * 0.24f : new Color(20, 22, 34), hover ? accent : accent * 0.6f);
        int tf = Math.Clamp((int)(r.Height * 0.42f), 11, Sc(18, u));
        Vector2 sz = MeasureText(label, tf, 0.58f);
        DrawText(sb, label, new Vector2(r.Center.X - sz.X / 2f, r.Center.Y - sz.Y / 2f),
            hover ? Color.White : Color.White * 0.85f, tf, 0.58f);
    }

    private void DrawBadgeRight(SpriteBatch sb, int rightEdge, int y, string text, Color color, int fontSize)
    {
        Vector2 sz = MeasureText(text, fontSize, 0.5f);
        int pw = (int)sz.X + 10;
        int ph = (int)sz.Y + 4;
        DrawBoxOutline(sb, new Rectangle(rightEdge - pw, y, pw, ph), color * 0.18f, color * 0.65f);
        DrawText(sb, text, new Vector2(rightEdge - pw + 5, y + 2), color, fontSize, 0.5f);
    }

    private Vector2 MeasureText(string text, int fontPx, float fallbackScale)
        => _fontRenderer != null ? _fontRenderer.MeasureString(text, fontPx) : _font.MeasureUi(text) * fallbackScale;

    private void DrawText(SpriteBatch sb, string text, Vector2 pos, Color color, int fontPx, float fallbackScale)
    {
        if (_fontRenderer != null)
            _fontRenderer.DrawString(sb, text, pos, color, fontPx);
        else
            sb.DrawUiString(_font, text, pos, color, 0f, Vector2.Zero, fallbackScale, SpriteEffects.None, 0f);
    }

    private void DrawBoxOutline(SpriteBatch sb, Rectangle r, Color fill, Color border)
    {
        DrawRect(sb, r.X, r.Y, r.Width, r.Height, fill);
        DrawRect(sb, r.X, r.Y, r.Width, 1, border);
        DrawRect(sb, r.X, r.Bottom - 1, r.Width, 1, border);
        DrawRect(sb, r.X, r.Y, 1, r.Height, border);
        DrawRect(sb, r.Right - 1, r.Y, 1, r.Height, border);
    }

    private void DrawRect(SpriteBatch sb, int x, int y, int w, int h, Color c)
    {
        if (w <= 0 || h <= 0) return;
        sb.Draw(_pixel, new Rectangle(x, y, w, h), c);
    }
}
