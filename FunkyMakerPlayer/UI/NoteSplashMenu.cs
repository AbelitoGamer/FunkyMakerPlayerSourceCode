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
/// NoteSplash selector menu with animated preview and a built-in creator UI
/// for PNG + Sparrow XML + splash.json (fps, scale, alpha, fade, colorizeByLane, colors, offsetX/Y).
/// Works identically with mouse/keyboard on Desktop and touch on Android.
/// </summary>
public class NoteSplashMenu : IScreenOverlay
{
    private readonly Texture2D _pixel;
    private readonly SpriteFont _font;
    private readonly FontRenderer? _fontRenderer;
    private readonly GraphicsDevice _graphicsDevice;

    public bool IsActive { get; set; } = false;
    public int Selection { get; set; } = 0;
    public bool SelectionConfirmed { get; private set; } = false;
    private readonly PickerTouch _touch = new();

    private List<string> _styles = new();
    private NoteSplashStyle? _previewStyle = null;
    private ParticleNoteSplash? _previewParticles = null;
    private float _animTimer = 0f;
    private int _animLane = 0;
    private int _animVariant = 0;
    private int _scrollOffset = 0;
    private int _visibleRows = 10;

    // ── Creator sub-screen state ─────────────────────────────────────────────
    private enum PickTarget { None, ZipArchive, SplashPng, SplashXml }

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
    private string _splashName = "";
    private bool _editingName = false;
    private float _cursorBlink = 0f;
    private readonly Stopwatch _frameClock = new();
    private MouseState _prevInputMs;
    private Point _mousePos;
    private bool _hoverAddBtn;

    private string? _pngPath;
    private string _pngDisplay = "";
    private Texture2D? _pngPreview;
    private string? _xmlPath;
    private string _xmlDisplay = "";
    private NoteSplashStyle? _creatorPreviewStyle;
    private string? _creatorPreviewError;
    private int _creatorTotalFrames = 0;
    private int _creatorLanesReady = 0;
    private float _creatorAnimTimer = 0f;
    private int _creatorAnimLane = 0;
    private int _creatorAnimVariant = 0;
    private NoteStyle? _gameplayNoteStyle;
    private float _strumCycleTime = 0f;
    private readonly float[] _laneSplashTimers = { -1f, -1f, -1f, -1f };
    private readonly int[] _laneSplashVariants = new int[4];
    private readonly float[] _laneHitFlash = new float[4];

    private static readonly (float HitTime, int Lane)[] PreviewHitNotes =
    {
        (0.45f, 0),
        (0.95f, 1),
        (1.45f, 2),
        (1.95f, 3),
        (2.45f, 0),
        (2.45f, 3),
        (2.95f, 1),
        (2.95f, 2),
        (3.45f, 0),
        (3.70f, 1),
        (3.95f, 2),
        (4.20f, 3),
    };
    private const float StrumCycleLen = 4.60f;

    private NoteSplashImporter.SplashOptions _opts = NoteSplashImporter.SplashOptions.Default();
    private int _selectedLane = 0; // 0..3: L, D, U, R
    private readonly Texture2D?[] _arrowIcons = new Texture2D?[4];
    private Texture2D? _centerIcon;
    private bool _iconsLoaded = false;

    private Rectangle _addBtnRect;
    private Rectangle _creatorBackRect, _creatorCreateRect;
    private Rectangle _nameBoxRect, _zipBtnRect, _folderBtnRect;
    private readonly List<HitBox> _creatorHits = new();
    private readonly List<SliderBar> _creatorSliders = new();
    private SliderBar? _activeSlider = null;

    private string _statusMessage = "";
    private bool _statusIsError = false;
    private float _statusTimer = 0f;

#if ANDROID
    private string? _androidStagingDir;
    private sealed class PendingAndroidPick
    {
        public PickTarget Target;
        public string? Path;
        public string DisplayName = "";
        public bool IsFolder;
    }
    private PendingAndroidPick? _pendingPick;
    private string? _pendingAndroidName;
    private volatile bool _androidPickerBusy;
#endif

    public NoteSplashMenu(Texture2D pixel, SpriteFont font, GraphicsDevice graphicsDevice, FontRenderer? fontRenderer = null)
    {
        _pixel = pixel;
        _font = font;
        _graphicsDevice = graphicsDevice;
        _fontRenderer = fontRenderer;
    }

    public void Open(GraphicsDevice graphicsDevice)
    {
        _styles = NoteSplashStyle.GetAvailableStyles();
        Selection = _styles.IndexOf(Game1.NoteSplashStyleName);
        if (Selection < 0) Selection = 0;
        _scrollOffset = 0;
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        _statusMessage = "";
        _statusTimer = 0f;
        _frameClock.Restart();

        LoadPreview(_styles[Selection], graphicsDevice);
        _animTimer = 0f;
        SelectionConfirmed = false;
        _prevInputMs = PointerInput.GetState();
        _touch.Sync();
        IsActive = true;
    }

    public void Close()
    {
        IsActive = false;
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        _previewStyle = null;
        ClearCreatorSlots();
    }

#if !ANDROID
    internal void DevOpen(string mode)
    {
        string m = (mode ?? "").ToLowerInvariant();
        if (m.StartsWith("add") || m.StartsWith("props") || m.StartsWith("demo"))
        {
            OpenCreator();
            if (m.Contains("demo"))
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DefaultMods", "notesplashes", "FMM (Default)");
                string png = Path.Combine(dir, "noteSplashes.png");
                string xml = Path.Combine(dir, "noteSplashes.xml");
                if (File.Exists(png) && File.Exists(xml))
                {
                    AssignPng(png, Path.GetFileName(png), _graphicsDevice);
                    AssignXml(xml, Path.GetFileName(xml), _graphicsDevice);
                    _splashName = "Splash Demo";
                    _creatorAnimTimer = 0.06f;
                }
            }
        }
    }
#endif

    private void LoadPreview(string styleName, GraphicsDevice graphicsDevice)
    {
        _previewStyle = NoteSplashStyle.LoadByName(styleName, graphicsDevice);

        if (styleName.StartsWith("Particles:"))
        {
            _previewParticles = new ParticleNoteSplash(graphicsDevice);
            if (styleName.Contains("CircleExpand"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.CircleExpand;
            else if (styleName.Contains("SplashDrops"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.SplashDrops;
            else if (styleName.Contains("StarBurst"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.StarBurst;
            else if (styleName.Contains("Explosion"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.Explosion;
            else if (styleName.Contains("RingPulse"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.RingPulse;
            else if (styleName.Contains("Randomizer"))
                _previewParticles.CurrentStyle = ParticleNoteSplash.SplashStyle.Randomizer;
        }
        else
        {
            _previewParticles = null;
        }
    }

    public void Update(KeyboardState kb, KeyboardState prevKb, float deltaTime, GraphicsDevice graphicsDevice, List<NoteRenderer> noteRenderers)
    {
        if (!IsActive) return;

        float dt = Math.Clamp(deltaTime > 0f ? deltaTime : (float)_frameClock.Elapsed.TotalSeconds, 0f, 0.2f);
        _frameClock.Restart();
        _cursorBlink += dt;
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

        var readyName = Interlocked.Exchange(ref _pendingAndroidName, null);
        if (readyName != null)
        {
            if (readyName.Length > 0) _splashName = readyName.Trim();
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
            // Advance live gameplay strumline & per-lane splash timers
            ApplyOptionsToPreviewStyle();
            float prevCycle = _strumCycleTime;
            _strumCycleTime = (_strumCycleTime + dt) % StrumCycleLen;
            bool wrapped = _strumCycleTime < prevCycle;

            foreach (var (hitT, lane) in PreviewHitNotes)
            {
                bool hit = wrapped
                    ? (hitT >= prevCycle || hitT <= _strumCycleTime)
                    : (hitT > prevCycle && hitT <= _strumCycleTime);
                if (hit)
                    TriggerPreviewSplash(lane);
            }

            float maxDur = _creatorPreviewStyle?.Duration ?? 0.40f;
            for (int i = 0; i < 4; i++)
            {
                if (_laneHitFlash[i] > 0f)
                    _laneHitFlash[i] = Math.Max(0f, _laneHitFlash[i] - dt * 5f);
                if (_laneSplashTimers[i] >= 0f)
                {
                    _laneSplashTimers[i] += dt;
                    if (_laneSplashTimers[i] >= maxDur)
                        _laneSplashTimers[i] = -1f;
                }
            }

            _creatorAnimTimer += dt;
            if (_creatorAnimTimer >= maxDur + 0.08f)
            {
                _creatorAnimTimer = 0f;
                _creatorAnimLane = (_creatorAnimLane + 1) % 4;
                _creatorAnimVariant = _creatorPreviewStyle?.PickVariant(_creatorAnimLane) ?? 0;
            }
            UpdateCreator(kb, prevKb, justClicked, graphicsDevice);
            return;
        }

        _hoverAddBtn = _addBtnRect.Contains(_mousePos);
        if ((justClicked && _hoverAddBtn) || (kb.IsKeyDown(Keys.I) && !prevKb.IsKeyDown(Keys.I)))
        {
            OpenCreator();
            return;
        }

        if (wheelDelta != 0 && _styles.Count > _visibleRows)
        {
            int maxScroll = Math.Max(0, _styles.Count - _visibleRows);
            _scrollOffset = Math.Clamp(_scrollOffset + (wheelDelta > 0 ? -1 : 1), 0, maxScroll);
        }

        // Update animation timer (loops continuously)
        _animTimer += dt;
        float loopDuration = _previewStyle?.Duration ?? 0.5f;
        if (_animTimer >= loopDuration + 0.5f)
        {
            _animTimer = 0f;
            _animLane = (_animLane + 1) % 4;
            _animVariant = _previewStyle?.PickVariant(_animLane) ?? 0;

            if (_previewParticles != null)
            {
                int sw = _graphicsDevice.Viewport.Width;
                int sh = _graphicsDevice.Viewport.Height;
                float previewX = sw * 0.42f;
                float previewCx = previewX + (sw - previewX - 16f) / 2f;
                float previewCy = sh / 2f;
                _previewParticles.Trigger(_animLane, new Vector2(previewCx, previewCy));
            }
        }

        if (_previewParticles != null)
            _previewParticles.Update(new GameTime(TimeSpan.Zero, TimeSpan.FromSeconds(dt)));

        var tap = _touch.Poll(Selection);
        if (tap.Select is int pick && pick >= 0 && pick < _styles.Count && pick != Selection)
        {
            Selection = pick;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
            _animTimer = 0f;
        }

        if (kb.IsKeyDown(Keys.Up) && !prevKb.IsKeyDown(Keys.Up))
        {
            Selection = (Selection - 1 + _styles.Count) % _styles.Count;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
            _animTimer = 0f;
        }
        if (kb.IsKeyDown(Keys.Down) && !prevKb.IsKeyDown(Keys.Down))
        {
            Selection = (Selection + 1) % _styles.Count;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
            _animTimer = 0f;
        }

        if (tap.Confirm ||
            (kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
            (kb.IsKeyDown(Keys.Space) && !prevKb.IsKeyDown(Keys.Space)))
        {
            Game1.NoteSplashStyleName = _styles[Selection];
            SelectionConfirmed = true;
            Close();
        }

        if (tap.Cancel || (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            Close();
    }

    private void TriggerPreviewSplash(int lane)
    {
        int l = lane & 3;
        _laneHitFlash[l] = 1f;
        _laneSplashTimers[l] = 0f;
        _laneSplashVariants[l] = _creatorPreviewStyle?.PickVariant(l) ?? 0;
    }

    private void OpenCreator()
    {
        _creatorOpen = true;
        _editingName = false;
        _activeSlider = null;
        _creatorAnimTimer = 0f;
        _creatorAnimLane = 0;
        _strumCycleTime = 0.40f;
        for (int i = 0; i < 4; i++) { _laneSplashTimers[i] = -1f; _laneHitFlash[i] = 0f; }
        try { _gameplayNoteStyle = NoteStyle.LoadByName(Game1.NoteStyleName, _graphicsDevice); } catch { _gameplayNoteStyle = null; }
        EnsureCreatorIconsLoaded(_graphicsDevice);
        TextEntry.Capturing = false;
        TextEntry.Clear();
        _statusMessage = "";
        _statusTimer = 0f;
        SyncAllInput();
    }

    private void EnsureCreatorIconsLoaded(GraphicsDevice gd)
    {
        if (_iconsLoaded) return;
        _iconsLoaded = true;
        string[] arrowNames = { "arrow_left", "arrow_down", "arrow_up", "arrow_right" };
        for (int i = 0; i < 4; i++)
            _arrowIcons[i] = LoadEditorIcon(gd, arrowNames[i]);
        _centerIcon = LoadEditorIcon(gd, "reset_origin");
    }

    private static Texture2D? LoadEditorIcon(GraphicsDevice gd, string name)
    {
        string[] paths = OperatingSystem.IsAndroid()
            ? new[] { $"images/ui/character_editor/{name}.png", $"Assets/images/ui/character_editor/{name}.png" }
            : new[] { $"Assets/images/ui/character_editor/{name}.png", $"images/ui/character_editor/{name}.png" };
        foreach (string p in paths)
        {
            try
            {
                using var stream = TitleContainer.OpenStream(p);
                return Texture2D.FromStream(gd, stream);
            }
            catch { }
        }
        return null;
    }

    private void CloseCreator()
    {
        _creatorOpen = false;
        _editingName = false;
        _gameplayNoteStyle = null;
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

        if (_editingName)
        {
            string typed = TextEntry.Drain();
            if (typed.Length > 0)
            {
                foreach (char c in typed)
                {
                    if (_splashName.Length < 36 && c >= ' ')
                        _splashName += c;
                }
            }
            if (kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back) && _splashName.Length > 0)
                _splashName = _splashName[..^1];

            if ((kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
                (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            {
                _editingName = false;
                TextEntry.Capturing = false;
                return;
            }

            if (justClicked && !_nameBoxRect.Contains(_mousePos))
            {
                _editingName = false;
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
            LaunchAndroidNamePrompt();
#else
            _editingName = true;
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
    private void LaunchAndroidNamePrompt()
    {
        if (_androidPickerBusy) return;
        _androidPickerBusy = true;
        string cur = _splashName;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            string? entered = await TextEntry.PromptAsync("NoteSplash Name", "Name for the new splash folder:", cur, password: false);
            _androidPickerBusy = false;
            if (entered != null)
                Interlocked.Exchange(ref _pendingAndroidName, entered.Length == 0 ? " " : entered);
        });
    }
#endif

    private void StartPickFile(PickTarget target, GraphicsDevice gd)
    {
        (string filter, string title) = target switch
        {
            PickTarget.ZipArchive => ("Splash Archive (*.zip;*.rar)\0*.ZIP;*.zip;*.RAR;*.rar\0All Files (*.*)\0*.*\0\0", "Select NoteSplash Archive (.zip / .rar)"),
            PickTarget.SplashXml => ("Sparrow XML (*.xml)\0*.XML;*.xml\0All Files (*.*)\0*.*\0\0", "Select NoteSplash XML (.xml)"),
            _ => ("PNG Image (*.png)\0*.PNG;*.png\0All Files (*.*)\0*.*\0\0", "Select NoteSplash PNG Image")
        };

#if ANDROID
        _androidPickerBusy = true;
        _androidStagingDir ??= Path.Combine(Path.GetTempPath(), "fmp_sp_ui_" + Guid.NewGuid().ToString("N")[..8]);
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
        string? dir = PlatformPaths.PickDesktopFolder("Select NoteSplash Folder (PNG + XML)");
        SyncAllInput();
        if (!string.IsNullOrEmpty(dir))
            HandlePickedFolder(dir, Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), gd);
#endif
    }

    private void HandlePickedFolder(string folderPath, string displayName, GraphicsDevice gd)
    {
        try
        {
            string? preferred = !string.IsNullOrWhiteSpace(_splashName)
                ? _splashName
                : (!string.IsNullOrWhiteSpace(displayName) ? displayName : null);
            var res = NoteSplashImporter.ImportFromFolder(folderPath, gd, preferred);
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
            string? preferred = string.IsNullOrWhiteSpace(_splashName) ? null : _splashName;
            var res = NoteSplashImporter.ImportFromArchive(path, gd, preferred);
            ApplyFinishedImport(res, gd);
            return;
        }

        string ext = Path.GetExtension(displayName);
        if (target == PickTarget.SplashXml)
        {
            if (!string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .xml file.", isError: true, duration: 4.0f);
                return;
            }
            AssignXml(path, displayName, gd);
            if (string.IsNullOrEmpty(_pngPath))
            {
                string sibling = Path.ChangeExtension(path, ".png");
                if (File.Exists(sibling))
                    AssignPng(sibling, Path.GetFileName(sibling), gd);
            }
        }
        else if (target == PickTarget.SplashPng)
        {
            if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .png image.", isError: true, duration: 4.0f);
                return;
            }
            AssignPng(path, displayName, gd);
            if (string.IsNullOrEmpty(_xmlPath))
            {
                string sibling = Path.ChangeExtension(path, ".xml");
                if (File.Exists(sibling))
                    AssignXml(sibling, Path.GetFileName(sibling), gd);
            }
        }

        if (string.IsNullOrWhiteSpace(_splashName))
        {
            string stem = Path.GetFileNameWithoutExtension(displayName);
            if (!string.IsNullOrWhiteSpace(stem) &&
                !stem.Equals("noteSplashes", StringComparison.OrdinalIgnoreCase) &&
                !stem.Equals("splash", StringComparison.OrdinalIgnoreCase))
            {
                _splashName = stem;
            }
        }
    }

    private void AssignPng(string path, string display, GraphicsDevice gd)
    {
        try { _pngPreview?.Dispose(); } catch { }
        _pngPreview = null;
        _pngPath = path;
        _pngDisplay = display;
        try
        {
            using var fs = File.OpenRead(path);
            _pngPreview = Texture2D.FromStream(gd, fs);
        }
        catch
        {
            _pngPreview = null;
        }
        RebuildCreatorPreview(gd);
    }

    private void AssignXml(string path, string display, GraphicsDevice gd)
    {
        _xmlPath = path;
        _xmlDisplay = display;
        RebuildCreatorPreview(gd);
    }

    private void RebuildCreatorPreview(GraphicsDevice gd)
    {
        _creatorPreviewStyle = null;
        _creatorPreviewError = null;
        _creatorTotalFrames = 0;
        _creatorLanesReady = 0;

        if (string.IsNullOrEmpty(_pngPath) || !File.Exists(_pngPath) ||
            string.IsNullOrEmpty(_xmlPath) || !File.Exists(_xmlPath))
            return;

        string tmp = Path.Combine(Path.GetTempPath(), "fmp_sp_prev_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(tmp);
            string stem = Path.GetFileNameWithoutExtension(_pngPath);
            if (string.IsNullOrWhiteSpace(stem)) stem = "noteSplashes";
            File.Copy(_pngPath, Path.Combine(tmp, stem + ".png"), overwrite: true);
            File.Copy(_xmlPath, Path.Combine(tmp, stem + ".xml"), overwrite: true);
            NoteSplashImporter.WriteSplashJson(Path.Combine(tmp, "splash.json"), _opts);

            var loaded = NoteSplashStyle.LoadFromFolder(tmp, gd);
            if (loaded == null || !loaded.HasTextures)
            {
                _creatorPreviewError = "No valid splash animations found in XML.";
                return;
            }

            _creatorPreviewStyle = loaded;
            for (int lane = 0; lane < 4; lane++)
            {
                if (loaded.SplashFrames[lane] != null)
                {
                    _creatorLanesReady++;
                    foreach (var v in loaded.Variants[lane])
                        _creatorTotalFrames += v.Count;
                }
            }
            _creatorAnimTimer = 0f;
        }
        catch (Exception ex)
        {
            _creatorPreviewError = ex.Message;
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    private void ApplyOptionsToPreviewStyle()
    {
        if (_creatorPreviewStyle == null) return;
        _creatorPreviewStyle.AnimationFps = _opts.Fps;
        _creatorPreviewStyle.Scale = _opts.Scale;
        _creatorPreviewStyle.Alpha = _opts.Alpha;
        _creatorPreviewStyle.Fade = _opts.Fade;
        _creatorPreviewStyle.ColorizeByLane = _opts.ColorizeByLane;
        if (_opts.UseCustomColors)
        {
            _creatorPreviewStyle.LaneColors = new[]
            {
                new Color(_opts.Colors[0][0], _opts.Colors[0][1], _opts.Colors[0][2]),
                new Color(_opts.Colors[1][0], _opts.Colors[1][1], _opts.Colors[1][2]),
                new Color(_opts.Colors[2][0], _opts.Colors[2][1], _opts.Colors[2][2]),
                new Color(_opts.Colors[3][0], _opts.Colors[3][1], _opts.Colors[3][2]),
            };
        }
        else
        {
            _creatorPreviewStyle.LaneColors = null;
        }
        for (int i = 0; i < 4; i++)
        {
            _creatorPreviewStyle.OffsetX[i] = _opts.OffsetX[i];
            _creatorPreviewStyle.OffsetY[i] = _opts.OffsetY[i];
        }
    }

    private void SubmitCreate(GraphicsDevice gd)
    {
        var res = NoteSplashImporter.CreateFromSlots(_splashName, _pngPath, _xmlPath, _opts, gd);
        ApplyFinishedImport(res, gd);
    }

    private void ApplyFinishedImport(NoteSplashImporter.ImportResult res, GraphicsDevice gd)
    {
        if (!res.Success || string.IsNullOrEmpty(res.StyleName))
        {
            SetStatus(res.Message, isError: true, duration: 5.0f);
            return;
        }

        CloseCreator();
        _styles = NoteSplashStyle.GetAvailableStyles();
        int idx = _styles.IndexOf(res.StyleName);
        if (idx >= 0)
        {
            Selection = idx;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], gd);
            _animTimer = 0f;
        }
        SetStatus(res.Message, isError: false, duration: 4.5f);
    }

    private void ClearCreatorSlots()
    {
        try { _pngPreview?.Dispose(); } catch { }
        _pngPreview = null;
        _pngPath = null;
        _pngDisplay = "";
        _xmlPath = null;
        _xmlDisplay = "";
        _creatorPreviewStyle = null;
        _creatorPreviewError = null;
        _creatorTotalFrames = 0;
        _creatorLanesReady = 0;
        _opts = NoteSplashImporter.SplashOptions.Default();
        _splashName = "";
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
    }

    private void EnsureSelectionVisible()
    {
        if (_styles.Count <= _visibleRows) { _scrollOffset = 0; return; }
        if (Selection < _scrollOffset) _scrollOffset = Selection;
        else if (Selection >= _scrollOffset + _visibleRows) _scrollOffset = Selection - _visibleRows + 1;
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _styles.Count - _visibleRows));
    }

    private void SetStatus(string msg, bool isError, float duration)
    {
        _statusMessage = msg;
        _statusIsError = isError;
        _statusTimer = duration;
    }

    private static int Sc(float base720, float u, int minPx = 8)
        => Math.Max(minPx, (int)MathF.Round(base720 * u));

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
        Color accentColor = new Color(0x00, 0xFF, 0xFF);

        DrawRect(spriteBatch, 0, 0, sw, sh, Color.Black * 0.92f);

        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        _touch.BeginRows();
        DrawRect(spriteBatch, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(spriteBatch, 0, hh - 2, sw, 2, accentColor * 0.7f);
        DrawRect(spriteBatch, 0, 0, 4, hh, accentColor);

        DrawText(spriteBatch, "NOTE SPLASH", new Vector2(20 * u, 6 * u), accentColor,
            Math.Clamp((int)(sh * 0.055f), 32, 64), 1.3f);

        _touch.DrawHeaderButtons(spriteBatch, _pixel, _font, _fontRenderer, sw, sh, accentColor);

        // ── Left panel: splash style list + Add button ──────────────────────
        float listX = 16f * u;
        float listW = sw * 0.38f;
        float listY = hh + 10f * u;
        float itemH = 38f * u;

        DrawText(spriteBatch, "STYLES", new Vector2(listX + 8, listY), accentColor * 0.6f,
            Math.Clamp((int)(sh * 0.028f), 16, 28), 0.65f);
        listY += 22f * u;

        int footerH = Math.Clamp((int)(32f * u), 24, 48);
        int addBtnH = Math.Clamp((int)(42f * u), 36, 56);
        int addBtnY = sh - footerH - addBtnH - (int)(8f * u);
        _addBtnRect = new Rectangle((int)listX, addBtnY, (int)listW, addBtnH);

        float availListH = Math.Max(itemH, addBtnY - listY - 8f * u);
        _visibleRows = Math.Max(3, (int)(availListH / itemH));
        EnsureSelectionVisible();

        int endIdx = Math.Min(_styles.Count, _scrollOffset + _visibleRows);
        for (int i = _scrollOffset; i < endIdx; i++)
        {
            int rowIdx = i - _scrollOffset;
            float iy = listY + rowIdx * itemH;
            bool sel = i == Selection;
            bool cur = _styles[i] == Game1.NoteSplashStyleName;

            _touch.AddRow(i, new Rectangle((int)listX, (int)(iy - 2), (int)listW, (int)(itemH - 2)));
            if (sel)
            {
                DrawRect(spriteBatch, (int)listX, (int)(iy - 2), (int)listW, (int)(itemH - 2), accentColor * 0.18f);
                DrawRect(spriteBatch, (int)listX, (int)(iy - 2), 3, (int)(itemH - 2), accentColor);
            }

            Color textColor = sel ? Color.White : (cur ? accentColor : Color.White * 0.6f);
            string label = _styles[i] + (cur ? " (active)" : "");
            DrawText(spriteBatch, label, new Vector2(listX + 12 * u, iy + 8 * u), textColor,
                Math.Clamp((int)(sh * 0.032f), 18, 32), 0.82f);
        }

        if (_styles.Count > _visibleRows)
        {
            int trackH = Math.Max(16, (int)(_visibleRows * itemH - 4));
            int sbX = (int)(listX + listW + 4);
            DrawRect(spriteBatch, sbX, (int)listY, 4, trackH, Color.White * 0.12f);
            int thumbH = Math.Max(14, (int)(trackH * (_visibleRows / (float)_styles.Count)));
            int thumbY = (int)listY + (int)((trackH - thumbH) * (_scrollOffset / (float)Math.Max(1, _styles.Count - _visibleRows)));
            DrawRect(spriteBatch, sbX, thumbY, 4, thumbH, accentColor * 0.7f);
        }

        DrawButton(spriteBatch, _addBtnRect, "+ ADD SPLASH (PNG / XML)", _hoverAddBtn, accentColor, u);

        // ── Right panel: splash preview ───────────────────────────────────────
        float previewX = sw * 0.42f;
        float previewCx = previewX + (sw - previewX - 16f) / 2f;
        float previewCy = sh / 2f;

        DrawText(spriteBatch, "PREVIEW", new Vector2(previewX + 8, hh + 10f * u), accentColor * 0.6f,
            Math.Clamp((int)(sh * 0.028f), 16, 28), 0.65f);

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stColor = _statusIsError ? new Color(0xFF, 0x55, 0x66) : new Color(0x55, 0xEE, 0x88);
            DrawText(spriteBatch, _statusMessage, new Vector2(previewX + 120f * u, hh + 11f * u), stColor,
                Math.Clamp((int)(sh * 0.024f), 14, 24), 0.62f);
        }

        var style = _previewStyle;
        float infoY = hh + 46f * u;
        Color infoColor = Color.White * 0.7f;
        int infoSize = Math.Clamp((int)(sh * 0.030f), 16, 28);
        int noteSize = (int)(infoSize * 0.85f);

        var info = new List<(string text, bool small)>();
        if (style != null && style.HasTextures)
        {
            string typeLabel = style.IsVSlice ? (style.IsPixel ? "Type: V-Slice (Pixel)" : "Type: V-Slice")
                : style.IsPsychEngine ? "Type: Psych Engine"
                : "Type: Codename";
            info.Add((typeLabel, false));
            info.Add(($"FPS: {style.AnimationFps:0.##}", false));
            info.Add(($"Length: {style.Duration:F2}s", false));
            info.Add(($"Scale: {style.Scale:F2}x", false));
        }
        else
        {
            info.Add(("Type: Code", false));
            info.Add(("Built in", true));
        }

        foreach (var (text, small) in info)
        {
            DrawText(spriteBatch, text, new Vector2(previewX + 8, infoY),
                small ? infoColor * 0.6f : infoColor, small ? noteSize : infoSize, small ? 0.65f : 0.7f);
            infoY += small ? 20f : 24f;
        }

        float receptorSize = NoteRenderer.LANE_WIDTH * 0.8f;
        Color[] laneColors = {
            new Color(0xC2, 0x4B, 0x99),
            new Color(0x00, 0xFF, 0xFF),
            new Color(0x12, 0xFA, 0x05),
            new Color(0xF9, 0x39, 0x3F)
        };
        string[] laneNames = { "LEFT", "DOWN", "UP", "RIGHT" };

        int laneSize = Math.Clamp((int)(sh * 0.030f), 16, 28);
        Vector2 laneMeasure = MeasureText(laneNames[_animLane], laneSize, 0.7f);
        DrawText(spriteBatch, laneNames[_animLane],
            new Vector2(previewCx - laneMeasure.X / 2f, previewCy + 60),
            laneColors[_animLane] * 0.7f, laneSize, 0.7f);

        float loopDuration = style?.Duration ?? 0.5f;
        if (_previewParticles != null)
        {
            _previewParticles.Draw(spriteBatch);
        }
        else if (_animTimer < loopDuration)
        {
            if (style != null && style.HasTextures && style.SplashFrames[_animLane] != null)
            {
                var frame = style.FrameAt(_animLane, _animTimer, _animVariant);
                if (frame != null)
                {
                    if (style.IsPixel)
                    {
                        spriteBatch.End();
                        spriteBatch.Begin(samplerState: SamplerState.PointClamp);
                    }
                    float splashScale = style.Scale;
                    Color tint = style.TintFor(_animLane, laneColors[_animLane]) * style.AlphaAt(_animLane, _animTimer, _animVariant);
                    float drawX = previewCx - frame.FrameW * splashScale / 2f + (-frame.OffsetX + style.OffsetX[_animLane]) * splashScale;
                    float drawY = previewCy - frame.FrameH * splashScale / 2f + (-frame.OffsetY + style.OffsetY[_animLane]) * splashScale;
                    spriteBatch.Draw(frame.Texture, new Vector2(drawX, drawY), frame.Source, tint,
                        0f, Vector2.Zero, splashScale, SpriteEffects.None, 0f);
                    if (style.IsPixel)
                    {
                        spriteBatch.End();
                        spriteBatch.Begin(samplerState: SamplerState.LinearClamp);
                    }
                }
            }
            else
            {
                float progress = _animTimer / loopDuration;
                float splashAlpha = (1f - progress) * 0.8f;
                float splashScale = 1f + progress * 0.5f;
                Color splashColor = laneColors[_animLane] * splashAlpha;
                float splashSize = receptorSize * splashScale;
                float particleLen = splashSize * 0.4f;
                float particleThick = 8f;
                float offset = splashSize * 0.3f * progress;

                DrawRect(spriteBatch, (int)(previewCx - particleLen / 2), (int)(previewCy - particleThick / 2 - offset), (int)particleLen, (int)particleThick, splashColor);
                DrawRect(spriteBatch, (int)(previewCx - particleLen / 2), (int)(previewCy - particleThick / 2 + offset), (int)particleLen, (int)particleThick, splashColor);
                DrawRect(spriteBatch, (int)(previewCx - particleThick / 2 - offset), (int)(previewCy - particleLen / 2), (int)particleThick, (int)particleLen, splashColor);
                DrawRect(spriteBatch, (int)(previewCx - particleThick / 2 + offset), (int)(previewCy - particleLen / 2), (int)particleThick, (int)particleLen, splashColor);
            }
        }

        string hint = PickerTouch.HintText + (PointerInput.IsTouch ? "" : "   |   I: add");
        int hintSize = Math.Clamp((int)(sh * 0.023f), 12, 22);
        Vector2 hintMeasure = MeasureText(hint, hintSize, 0.55f);
        DrawText(spriteBatch, hint, new Vector2(sw / 2f - hintMeasure.X / 2f, sh - hintMeasure.Y - 8 * u),
            Color.White * 0.4f, hintSize, 0.55f);
    }

    // ── NoteSplash Creator UI ────────────────────────────────────────────────

    private void DrawCreator(SpriteBatch sb, int sw, int sh)
    {
        _creatorHits.Clear();
        _creatorSliders.Clear();
        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        Color cyan = new Color(0x00, 0xFF, 0xFF);
        Color green = new Color(0x44, 0xEE, 0x88);
        Color amber = new Color(0xFF, 0xBB, 0x44);

        DrawRect(sb, 0, 0, sw, sh, new Color(10, 10, 18));

        DrawRect(sb, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(sb, 0, hh - 2, sw, 2, cyan * 0.7f);
        DrawRect(sb, 0, 0, 4, hh, cyan);
        DrawText(sb, "ADD NOTE SPLASH", new Vector2(20 * u, 6 * u), cyan,
            Math.Clamp((int)(sh * 0.052f), 28, Sc(56, u)), 1.2f);

        int bh = (int)(hh * 0.72f);
        int bw = (int)(bh * 2.8f);
        int bgap = Math.Max(8, bh / 3);
        int by = (hh - bh) / 2;
        bool readyToCreate = _creatorPreviewStyle != null && _creatorPreviewStyle.HasTextures;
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

        // Row 1: Splash Name + .ZIP/.RAR + FOLDER quick import
        int nameH = Math.Clamp(Sc(36, u), 32, Sc(44, u));
        int quickW = Math.Clamp((int)(contentW * 0.145f), Sc(126, u), Sc(185, u));
        int folderW = Math.Clamp((int)(contentW * 0.135f), Sc(116, u), Sc(170, u));
        _nameBoxRect = new Rectangle(layoutX, y, contentW - quickW - folderW - rowGap * 2, nameH);
        _zipBtnRect = new Rectangle(_nameBoxRect.Right + rowGap, y, quickW, nameH);
        _folderBtnRect = new Rectangle(_zipBtnRect.Right + rowGap, y, folderW, nameH);

        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Y, _nameBoxRect.Width, _nameBoxRect.Height, new Color(20, 22, 36));
        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Bottom - 2, _nameBoxRect.Width, 2,
            _editingName ? cyan : Color.White * 0.35f);
        int nf = Math.Clamp((int)(sh * 0.024f), 14, Sc(22, u));
        string caret = _editingName && ((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "";
        string shownName = string.IsNullOrEmpty(_splashName) && !_editingName
            ? "Splash Name (tap/click to rename)"
            : $"Name: {_splashName}{caret}";
        DrawText(sb, shownName, new Vector2(_nameBoxRect.X + 12 * u, _nameBoxRect.Y + (nameH - nf) * 0.45f),
            string.IsNullOrEmpty(_splashName) && !_editingName ? Color.White * 0.45f : Color.White, nf, 0.65f);

        DrawButton(sb, _zipBtnRect, ".ZIP / .RAR", _zipBtnRect.Contains(_mousePos), amber, u);
        DrawButton(sb, _folderBtnRect, "FOLDER", _folderBtnRect.Contains(_mousePos), cyan * 0.85f, u);
        y += nameH + rowGap;

        // Row 2: Unified Left Pane (PNG+XML Card + splash.json Properties) + Right Pane (Live Strumline Preview)
        int footerH = Math.Clamp(Sc(24, u), 20, Sc(32, u));
        int bodyBottom = sh - footerH - Math.Max(4, Sc(4, u));
        int bodyH = Math.Max(220, bodyBottom - y);
        int paneGap = Math.Clamp(Sc(12, u), 10, Sc(16, u));
        int rightW = Math.Clamp((int)(contentW * 0.31f), Sc(270, u), Sc(410, u));
        int leftW = contentW - rightW - paneGap;

        int filesH = Math.Clamp((int)(bodyH * 0.23f), 88, Sc(118, u));
        DrawUnifiedFilesCard(sb, layoutX, y, leftW, filesH, u, sh, cyan, green, amber);

        int propsY = y + filesH + rowGap;
        int propsH = Math.Max(140, bodyH - filesH - rowGap);
        DrawCreatorPropsSection(sb, layoutX, propsY, leftW, propsH, u, sh, cyan, amber);

        DrawCreatorPreviewPane(sb, new Rectangle(layoutX + leftW + paneGap, y, rightW, bodyH), cyan, readyToCreate, u, sh);

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stColor = _statusIsError ? new Color(0xFF, 0x55, 0x66) : green;
            int sf = Math.Clamp((int)(sh * 0.021f), 12, Sc(20, u));
            Vector2 ssz = MeasureText(_statusMessage, sf, 0.58f);
            DrawText(sb, _statusMessage, new Vector2((sw - ssz.X) / 2f, sh - ssz.Y - 4 * u), stColor, sf, 0.58f);
        }
        else
        {
            string cHint = "Pick PNG + XML (or .ZIP / Folder), adjust the look below, and tap CREATE.";
            int hf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
            Vector2 hsz = MeasureText(cHint, hf, 0.54f);
            DrawText(sb, cHint, new Vector2((sw - hsz.X) / 2f, sh - hsz.Y - 4 * u), Color.White * 0.45f, hf, 0.54f);
        }
    }

    private void DrawUnifiedFilesCard(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color cyan, Color green, Color amber)
    {
        var card = new Rectangle(x, y, w, h);
        DrawBoxOutline(sb, card, new Color(18, 20, 32), cyan * 0.5f);

        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int thumbSz = Math.Clamp(h - pad * 2, 56, Sc(96, u));
        var thumbRect = new Rectangle(card.X + pad, card.Y + (h - thumbSz) / 2, thumbSz, thumbSz);
        DrawBoxOutline(sb, thumbRect, Color.Black * 0.55f, cyan * 0.4f);
        if (_pngPreview != null && !_pngPreview.IsDisposed)
        {
            float s = Math.Min((thumbRect.Width - 6f) / Math.Max(1, _pngPreview.Width), (thumbRect.Height - 6f) / Math.Max(1, _pngPreview.Height));
            float dw = _pngPreview.Width * s;
            float dh = _pngPreview.Height * s;
            sb.Draw(_pngPreview, new Rectangle((int)(thumbRect.Center.X - dw / 2f), (int)(thumbRect.Center.Y - dh / 2f), (int)dw, (int)dh), Color.White);
        }
        else
        {
            int pf = Math.Clamp(Sc(14, u), 11, Sc(18, u));
            Vector2 pm = MeasureText("PNG", pf, 0.6f);
            DrawText(sb, "PNG", new Vector2(thumbRect.Center.X - pm.X / 2f, thumbRect.Center.Y - pm.Y / 2f), Color.White * 0.25f, pf, 0.6f);
        }

        int btnColW = Math.Clamp((int)(w * 0.24f), Sc(128, u), Sc(176, u));
        int tx = thumbRect.Right + pad;
        int infoW = Math.Max(120, card.Right - pad - btnColW - pad - tx);
        int titleF = Math.Clamp((int)(sh * 0.023f), 13, Sc(20, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 11, Sc(15, u));

        bool hasPng = !string.IsNullOrEmpty(_pngPath) && File.Exists(_pngPath);
        bool hasXml = !string.IsNullOrEmpty(_xmlPath) && File.Exists(_xmlPath);

        DrawText(sb, "Splash Files", new Vector2(tx, card.Y + pad - 1), Color.White, titleF, 0.6f);
        string statusBadge = !string.IsNullOrEmpty(_creatorPreviewError) ? "ERR" : (hasPng && hasXml ? "READY" : "REQ");
        Color badgeCol = !string.IsNullOrEmpty(_creatorPreviewError) ? new Color(0xFF, 0x55, 0x66) : ((hasPng && hasXml) ? green : amber);
        DrawBadgeRight(sb, tx + infoW, card.Y + pad - 1, statusBadge, badgeCol, Math.Max(10, subF - 1));

        string pngLine = hasPng ? "Image: Ready" : "Image: Not selected";
        string xmlLine = hasXml ? "Animations: Ready" : "Animations: Not selected";

        int line1Y = card.Y + pad + titleF + Sc(5, u);
        DrawText(sb, pngLine, new Vector2(tx, line1Y), hasPng ? green * 0.9f : Color.White * 0.55f, subF, 0.5f);
        DrawText(sb, xmlLine, new Vector2(tx, line1Y + subF + 4), hasXml ? green * 0.9f : Color.White * 0.45f, subF, 0.5f);

        if (!string.IsNullOrEmpty(_creatorPreviewError))
        {
            DrawText(sb, ShortName(_creatorPreviewError, 38), new Vector2(tx, line1Y + (subF + 4) * 2),
                new Color(0xFF, 0x55, 0x66), Math.Max(10, subF - 1), 0.48f);
        }

        // Right column inside card: stacked PICK PNG / PICK XML buttons
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int btnH = Math.Max(26, (h - pad * 2 - btnGap) / 2);
        int bx = card.Right - pad - btnColW;
        var pngRect = new Rectangle(bx, card.Y + pad, btnColW, btnH);
        var xmlRect = new Rectangle(bx, pngRect.Bottom + btnGap, btnColW, h - pad * 2 - btnH - btnGap);
        DrawButton(sb, pngRect, hasPng ? "CHANGE PNG" : "PICK PNG", pngRect.Contains(_mousePos), hasPng ? green : cyan, u);
        DrawButton(sb, xmlRect, hasXml ? "CHANGE XML" : "PICK XML", xmlRect.Contains(_mousePos), hasXml ? green : cyan, u);
        _creatorHits.Add(new HitBox { Rect = pngRect, OnActivate = () => StartPickFile(PickTarget.SplashPng, _graphicsDevice) });
        _creatorHits.Add(new HitBox { Rect = xmlRect, OnActivate = () => StartPickFile(PickTarget.SplashXml, _graphicsDevice) });
    }

    private void DrawCreatorPropsSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color cyan, Color amber)
    {
        int gap = Math.Clamp(Sc(7, u), 5, Sc(10, u));
        int rowH = Math.Clamp((h - gap * 3) / 4, 42, Sc(66, u));

        // Row 1: 3-column sliders (FPS | Scale | Alpha)
        int col3W = (w - gap * 2) / 3;
        DrawSliderCard(sb, new Rectangle(x, y, col3W, rowH), "FPS", $"{_opts.Fps:0}",
            _opts.Fps, 10f, 60f, 1f, v => _opts.Fps = MathF.Round(v), cyan, u, sh);
        DrawSliderCard(sb, new Rectangle(x + col3W + gap, y, col3W, rowH), "Scale", $"{_opts.Scale:0.00}x",
            _opts.Scale, 0.15f, 2.00f, 0.05f, v => _opts.Scale = MathF.Round(v, 2), cyan, u, sh);
        DrawSliderCard(sb, new Rectangle(x + (col3W + gap) * 2, y, w - (col3W + gap) * 2, rowH), "Alpha", $"{_opts.Alpha:0.00}",
            _opts.Alpha, 0.10f, 1.00f, 0.05f, v => _opts.Alpha = MathF.Round(v, 2), cyan, u, sh);

        // Row 2: Toggles (Fade | Colorize | Hex Tints) + Arrow PNG selector + Center (reset_origin.png)
        int y2 = y + rowH + gap;
        int row2H = Math.Clamp(Sc(44, u), 34, Math.Min(Sc(52, u), rowH));
        int togW = Math.Clamp((int)(w * 0.125f), Sc(74, u), Sc(112, u));
        var fadeR = new Rectangle(x, y2, togW, row2H);
        var colzR = new Rectangle(fadeR.Right + gap, y2, togW, row2H);
        var custR = new Rectangle(colzR.Right + gap, y2, togW, row2H);
        DrawToggleCard(sb, fadeR, "Fade", _opts.Fade, () => _opts.Fade = !_opts.Fade, amber, u, sh);
        DrawToggleCard(sb, colzR, "Colorize", _opts.ColorizeByLane, () => _opts.ColorizeByLane = !_opts.ColorizeByLane, cyan, u, sh);
        DrawToggleCard(sb, custR, "Hex Tints", _opts.UseCustomColors, () => _opts.UseCustomColors = !_opts.UseCustomColors, new Color(0x44, 0xEE, 0x88), u, sh);

        int laneAreaX = custR.Right + gap * 2;
        int resetW = Math.Clamp(Sc(54, u), 44, Sc(70, u));
        int lanesTotalW = Math.Max(136, x + w - laneAreaX - resetW - gap);
        int lw = (lanesTotalW - gap * 3) / 4;
        Color[] fallbackLaneCols = { new(0xC2, 0x4B, 0x99), new(0x00, 0xFF, 0xFF), new(0x12, 0xFA, 0x05), new(0xF9, 0x39, 0x3F) };
        string[] fallbackSyms = { "<", "v", "^", ">" };
        for (int i = 0; i < 4; i++)
        {
            var lr = new Rectangle(laneAreaX + i * (lw + gap), y2, lw, row2H);
            Color lc = _opts.UseCustomColors
                ? new Color(_opts.Colors[i][0], _opts.Colors[i][1], _opts.Colors[i][2])
                : fallbackLaneCols[i];
            bool active = _selectedLane == i;
            bool hover = lr.Contains(_mousePos);
            DrawBoxOutline(sb, lr, active ? lc * 0.22f : new Color(18, 20, 32), (active || hover) ? lc : Color.White * 0.2f);
            DrawLaneArrowIcon(sb, i, lr, active ? 1f : 0.72f, fallbackSyms[i], lc, u);
            int cap = i;
            _creatorHits.Add(new HitBox { Rect = lr, OnActivate = () => { _selectedLane = cap; TriggerPreviewSplash(cap); } });
        }
        var rstRect = new Rectangle(laneAreaX + lanesTotalW + gap, y2, x + w - (laneAreaX + lanesTotalW + gap), row2H);
        bool rstHover = rstRect.Contains(_mousePos);
        DrawBoxOutline(sb, rstRect, rstHover ? amber * 0.24f : new Color(20, 22, 34), rstHover ? amber : amber * 0.65f);
        DrawIconFit(sb, _centerIcon, rstRect, rstHover ? Color.White : amber, "C", u);
        _creatorHits.Add(new HitBox { Rect = rstRect, OnActivate = () => { _opts.OffsetX[_selectedLane] = 0; _opts.OffsetY[_selectedLane] = 0; TriggerPreviewSplash(_selectedLane); } });

        // Row 3: Offset X | Offset Y for selected lane
        int y3 = y2 + row2H + gap;
        int col2W = (w - gap) / 2;
        string[] fullLaneNames = { "LEFT", "DOWN", "UP", "RIGHT" };
        DrawSliderCard(sb, new Rectangle(x, y3, col2W, rowH), $"Offset X ({fullLaneNames[_selectedLane]})", $"{_opts.OffsetX[_selectedLane]}",
            _opts.OffsetX[_selectedLane], -120f, 120f, 1f, v => _opts.OffsetX[_selectedLane] = (int)MathF.Round(v), amber, u, sh);
        DrawSliderCard(sb, new Rectangle(x + col2W + gap, y3, w - col2W - gap, rowH), $"Offset Y ({fullLaneNames[_selectedLane]})", $"{_opts.OffsetY[_selectedLane]}",
            _opts.OffsetY[_selectedLane], -120f, 120f, 1f, v => _opts.OffsetY[_selectedLane] = (int)MathF.Round(v), amber, u, sh);

        // Row 4: RGB sliders + quick tint presets
        int y4 = y3 + rowH + gap;
        int rgbH = Math.Max(54, y + h - y4);
        var rgbCard = new Rectangle(x, y4, w, rgbH);
        DrawBoxOutline(sb, rgbCard, new Color(18, 20, 32), Color.White * 0.16f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 11, Sc(16, u));
        int[] targetRgb = _opts.Colors[_selectedLane];
        Color previewCol = new Color(targetRgb[0], targetRgb[1], targetRgb[2]);
        string hexStr = $"#{targetRgb[0]:X2}{targetRgb[1]:X2}{targetRgb[2]:X2}";
        DrawText(sb, _opts.UseCustomColors
                ? $"{fullLaneNames[_selectedLane]} Tint Color ({hexStr})"
                : $"{fullLaneNames[_selectedLane]} Hex Tints OFF (native / ColorizeByLane)",
            new Vector2(rgbCard.X + pad, rgbCard.Y + Sc(7, u)), _opts.UseCustomColors ? previewCol : Color.White * 0.45f, tf, 0.55f);

        int presetH = Math.Clamp(tf + Sc(8, u), 22, Sc(28, u));
        int presetW = Math.Clamp(Sc(76, u), 62, Sc(94, u));
        var fnfPresetR = new Rectangle(rgbCard.Right - pad - presetW, rgbCard.Y + Sc(4, u), presetW, presetH);
        var whitePresetR = new Rectangle(fnfPresetR.X - gap - presetW, rgbCard.Y + Sc(4, u), presetW, presetH);
        DrawButton(sb, whitePresetR, "NO TINT", whitePresetR.Contains(_mousePos), new Color(0xE8, 0xEC, 0xFF), u);
        DrawButton(sb, fnfPresetR, "FNF", fnfPresetR.Contains(_mousePos), cyan, u);
        _creatorHits.Add(new HitBox
        {
            Rect = whitePresetR,
            OnActivate = () =>
            {
                for (int i = 0; i < 4; i++) _opts.Colors[i] = new[] { 255, 255, 255 };
                _opts.UseCustomColors = true;
                _opts.ColorizeByLane = false;
            }
        });
        _creatorHits.Add(new HitBox
        {
            Rect = fnfPresetR,
            OnActivate = () =>
            {
                int[][] fnf = { new[] { 0xC2, 0x4B, 0x99 }, new[] { 0x00, 0xFF, 0xFF }, new[] { 0x12, 0xFA, 0x05 }, new[] { 0xF9, 0x39, 0x3F } };
                for (int i = 0; i < 4; i++) _opts.Colors[i] = fnf[i];
                _opts.UseCustomColors = true;
                _opts.ColorizeByLane = true;
            }
        });

        int slY = rgbCard.Y + Math.Max(tf + Sc(12, u), presetH + Sc(10, u));
        int slH = Math.Max(24, Math.Min(Sc(52, u), rgbCard.Bottom - Sc(8, u) - slY));
        int slW = (rgbCard.Width - pad * 2 - gap * 2) / 3;
        Color[] chanCols = { new(0xFF, 0x55, 0x66), new(0x44, 0xEE, 0x88), new(0x44, 0xAA, 0xFF) };
        string[] chanTags = { "R", "G", "B" };
        for (int ch = 0; ch < 3; ch++)
        {
            var sr = new Rectangle(rgbCard.X + pad + ch * (slW + gap), slY, slW, slH);
            DrawBoxOutline(sb, sr, new Color(12, 14, 22), Color.White * 0.14f);
            DrawText(sb, $"{chanTags[ch]}:{targetRgb[ch]}", new Vector2(sr.X + Sc(6, u), sr.Y + (sr.Height - tf) * 0.45f), chanCols[ch], tf - 1, 0.5f);
            int trackX = sr.X + Math.Clamp(Sc(52, u), 46, Sc(66, u));
            int trackH = Math.Clamp(Sc(10, u), 8, Sc(14, u));
            int trackW = Math.Max(28, sr.Right - Sc(8, u) - trackX);
            var trackRect = new Rectangle(trackX, sr.Y + (sr.Height - trackH) / 2, trackW, trackH);
            float t = targetRgb[ch] / 255f;
            DrawRect(sb, trackRect.X, trackRect.Y, trackRect.Width, trackRect.Height, Color.Black * 0.65f);
            DrawRect(sb, trackRect.X, trackRect.Y, (int)(trackRect.Width * t), trackRect.Height, chanCols[ch] * (_opts.UseCustomColors ? 0.85f : 0.3f));
            DrawRect(sb, trackRect.X + (int)(trackRect.Width * t) - 2, sr.Y + 3, Math.Max(4, Sc(4, u)), sr.Height - 6, Color.White);
            int chan = ch;
            _creatorSliders.Add(new SliderBar
            {
                TrackRect = trackRect,
                OnValueRatio = ratio => { _opts.UseCustomColors = true; targetRgb[chan] = Math.Clamp((int)MathF.Round(ratio * 255f), 0, 255); }
            });
        }
    }

    private void DrawLaneArrowIcon(SpriteBatch sb, int lane, Rectangle r, float alpha, string fallbackSym, Color fallbackCol, float u)
    {
        if (_gameplayNoteStyle?.GetNoteFrame(lane, 0) is AtlasFrame nf)
        {
            int pad = Math.Clamp(Sc(5, u), 3, Sc(8, u));
            float maxSide = Math.Max(1f, Math.Max(nf.FrameW, nf.FrameH));
            float s = Math.Min((r.Width - pad * 2) / maxSide, (r.Height - pad * 2) / maxSide);
            float drawX = r.Center.X - nf.FrameW * s / 2f + (-nf.OffsetX) * s;
            float drawY = r.Center.Y - nf.FrameH * s / 2f + (-nf.OffsetY) * s;
            sb.Draw(nf.Texture, new Vector2(drawX, drawY), nf.Source, Color.White * alpha, 0f, Vector2.Zero, s, SpriteEffects.None, 0f);
            return;
        }
        DrawIconFit(sb, _arrowIcons[lane], r, fallbackCol * alpha, fallbackSym, u);
    }

    private void DrawIconFit(SpriteBatch sb, Texture2D? tex, Rectangle r, Color tint, string fallback, float u)
    {
        if (tex != null && !tex.IsDisposed)
        {
            int pad = Math.Clamp(Sc(6, u), 4, Sc(10, u));
            float maxW = Math.Max(8, r.Width - pad * 2);
            float maxH = Math.Max(8, r.Height - pad * 2);
            float s = Math.Min(maxW / Math.Max(1, tex.Width), maxH / Math.Max(1, tex.Height));
            float dw = tex.Width * s;
            float dh = tex.Height * s;
            sb.Draw(tex, new Rectangle((int)(r.Center.X - dw / 2f), (int)(r.Center.Y - dh / 2f), (int)dw, (int)dh), tint);
        }
        else
        {
            int tf = Math.Clamp((int)(r.Height * 0.44f), 12, Sc(18, u));
            Vector2 sz = MeasureText(fallback, tf, 0.6f);
            DrawText(sb, fallback, new Vector2(r.Center.X - sz.X / 2f, r.Center.Y - sz.Y / 2f), tint, tf, 0.6f);
        }
    }

    private void DrawCreatorPreviewPane(SpriteBatch sb, Rectangle r, Color accent, bool ready, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(14, 16, 26), accent * 0.55f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int hdrF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        DrawText(sb, "LIVE PREVIEW", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.58f);

        Color readyCol = ready ? new Color(0x44, 0xEE, 0x88) : new Color(0xFF, 0xBB, 0x44);
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, ready ? "READY" : "NEEDS PNG+XML", readyCol, Math.Max(11, hdrF - Sc(4, u)));

        int topY = r.Y + pad + hdrF + Sc(6, u);
        int tipF = Math.Clamp((int)(sh * 0.017f), 11, Sc(14, u));
        int tipH = tipF + Sc(6, u);
        int canvasH = Math.Max(160, r.Bottom - pad - tipH - Sc(4, u) - topY);
        var canvas = new Rectangle(r.X + pad, topY, r.Width - pad * 2, canvasH);
        DrawBoxOutline(sb, canvas, new Color(8, 10, 17), Color.White * 0.12f);

        Color[] fallbackLaneCols = { new(0xC2, 0x4B, 0x99), new(0x00, 0xFF, 0xFF), new(0x12, 0xFA, 0x05), new(0xF9, 0x39, 0x3F) };
        string[] fallbackSyms = { "<", "v", "^", ">" };
        int lanePad = Sc(8, u);
        float laneW = (canvas.Width - lanePad * 2) / 4f;
        float receptorY = canvas.Y + Math.Clamp((int)(canvas.Height * 0.28f), Sc(46, u), Sc(92, u));
        float noteFit = Math.Clamp(laneW / 128f, 0.40f, 0.90f);
        int iconStripH = Math.Clamp(Sc(28, u), 22, Sc(36, u));

        // 1. Lane columns, click hitboxes & real NoteStyle receptors
        for (int i = 0; i < 4; i++)
        {
            int colX = (int)(canvas.X + lanePad + i * laneW);
            int colW = (int)laneW;
            float lx = colX + laneW / 2f;
            var laneColRect = new Rectangle(colX, canvas.Y + 2, colW, canvas.Height - 4);
            bool hovered = laneColRect.Contains(_mousePos);
            bool flash = _laneHitFlash[i] > 0.08f;
            Color slotCol = _opts.UseCustomColors
                ? new Color(_opts.Colors[i][0], _opts.Colors[i][1], _opts.Colors[i][2])
                : fallbackLaneCols[i];

            if (i == _selectedLane || hovered)
                DrawRect(sb, laneColRect.X + 2, laneColRect.Y + 2, laneColRect.Width - 4, laneColRect.Height - 4,
                    slotCol * (i == _selectedLane ? 0.055f : 0.03f));
            if (i > 0)
                DrawRect(sb, colX, canvas.Y + 8, 1, canvas.Height - 16, Color.White * 0.05f);

            int cap = i;
            _creatorHits.Add(new HitBox { Rect = laneColRect, OnActivate = () => { _selectedLane = cap; TriggerPreviewSplash(cap); } });

            List<AtlasFrame>? recFrames = flash
                ? (_gameplayNoteStyle?.ReceptorFrames[i, 2] ?? _gameplayNoteStyle?.ReceptorFrames[i, 0])
                : _gameplayNoteStyle?.ReceptorFrames[i, 0];
            if (recFrames != null && recFrames.Count > 0 && _gameplayNoteStyle != null)
            {
                AtlasFrame rf = recFrames[0];
                float rs = _gameplayNoteStyle.ReceptorScale * noteFit;
                float rx = lx - rf.FrameW * rs / 2f + (-rf.OffsetX) * rs;
                float ry = receptorY - rf.FrameH * rs / 2f + (-rf.OffsetY) * rs;
                sb.Draw(rf.Texture, new Vector2(rx, ry), rf.Source, Color.White * (flash ? 1f : 0.85f), 0f, Vector2.Zero, rs, SpriteEffects.None, 0f);
            }
            else
            {
                int guideSz = Math.Clamp((int)(laneW * 0.60f), Sc(26, u), Sc(50, u));
                DrawBoxOutline(sb,
                    new Rectangle((int)(lx - guideSz / 2f), (int)(receptorY - guideSz / 2f), guideSz, guideSz),
                    slotCol * (flash ? 0.18f : 0.05f), slotCol * (flash ? 0.90f : 0.35f));
            }

            var iconR = new Rectangle((int)(lx - iconStripH / 2f), canvas.Bottom - iconStripH - 4, iconStripH, iconStripH);
            DrawLaneArrowIcon(sb, i, iconR, i == _selectedLane ? 1f : 0.55f, fallbackSyms[i], slotCol, u);
        }

        // 2. Approaching notes on beat (upscroll to receptorY)
        float scrollSpeed = Math.Max(140f, canvas.Height * 0.82f);
        float maxNoteY = canvas.Bottom - iconStripH - Sc(14, u);
        float maxLookahead = Math.Max(0.25f, (maxNoteY - receptorY) / scrollSpeed);
        foreach (var (hitT, lane) in PreviewHitNotes)
        {
            float dtToHit = hitT - _strumCycleTime;
            if (dtToHit < 0f) dtToHit += StrumCycleLen;
            if (dtToHit < 0f || dtToHit > maxLookahead) continue;

            float lx = canvas.X + lanePad + lane * laneW + laneW / 2f;
            float ny = receptorY + dtToHit * scrollSpeed;
            if (_gameplayNoteStyle?.GetNoteFrame(lane, 0) is AtlasFrame nfFrame && _gameplayNoteStyle != null)
            {
                float ns = _gameplayNoteStyle.NoteScale * noteFit;
                float nx = lx - nfFrame.FrameW * ns / 2f + (-nfFrame.OffsetX) * ns;
                float nyy = ny - nfFrame.FrameH * ns / 2f + (-nfFrame.OffsetY) * ns;
                sb.Draw(nfFrame.Texture, new Vector2(nx, nyy), nfFrame.Source, Color.White, 0f, Vector2.Zero, ns, SpriteEffects.None, 0f);
            }
            else
            {
                int sz = Math.Clamp((int)(laneW * 0.42f), 16, 36);
                DrawBoxOutline(sb, new Rectangle((int)(lx - sz / 2f), (int)(ny - sz / 2f), sz, sz),
                    fallbackLaneCols[lane] * 0.5f, fallbackLaneCols[lane]);
            }
        }

        // 3. Active splashes across all 4 lanes
        if (_creatorPreviewStyle != null && _creatorPreviewStyle.HasTextures)
        {
            float s = _creatorPreviewStyle.Scale * Math.Clamp(laneW / 95f, 0.55f, 1.15f);
            for (int i = 0; i < 4; i++)
            {
                float t = _laneSplashTimers[i];
                if (t < 0f || t >= _creatorPreviewStyle.Duration) continue;

                var frame = _creatorPreviewStyle.FrameAt(i, t, _laneSplashVariants[i]);
                if (frame == null) continue;

                float lx = canvas.X + lanePad + i * laneW + laneW / 2f;
                Color tint = _creatorPreviewStyle.TintFor(i, fallbackLaneCols[i])
                             * _creatorPreviewStyle.AlphaAt(i, t, _laneSplashVariants[i]);
                float drawX = lx - frame.FrameW * s / 2f + (-frame.OffsetX + _creatorPreviewStyle.OffsetX[i]) * s;
                float drawY = receptorY - frame.FrameH * s / 2f + (-frame.OffsetY + _creatorPreviewStyle.OffsetY[i]) * s;
                sb.Draw(frame.Texture, new Vector2(drawX, drawY), frame.Source, tint, 0f, Vector2.Zero, s, SpriteEffects.None, 0f);
            }
        }
        else if (!string.IsNullOrEmpty(_creatorPreviewError))
        {
            int nf = Math.Clamp((int)(sh * 0.020f), 12, Sc(16, u));
            string msg = "Invalid XML";
            Vector2 ms = MeasureText(msg, nf, 0.5f);
            DrawText(sb, msg, new Vector2(canvas.Center.X - ms.X / 2f, canvas.Bottom - iconStripH - ms.Y - Sc(10, u)), new Color(0xFF, 0x55, 0x66) * 0.8f, nf, 0.5f);
        }

        string tip = "Tap any arrow above to test";
        Vector2 tsz = MeasureText(tip, tipF, 0.48f);
        DrawText(sb, tip, new Vector2(r.Center.X - tsz.X / 2f, canvas.Bottom + Sc(5, u)), Color.White * 0.48f, tipF, 0.48f);
    }

    // ── Shared UI primitives ─────────────────────────────────────────────────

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

    private void DrawToggleCard(SpriteBatch sb, Rectangle r, string label, bool on, Action onToggle, Color accent, float u, int sh)
    {
        bool hover = r.Contains(_mousePos);
        DrawBoxOutline(sb, r, on ? accent * 0.18f : new Color(18, 20, 32), (hover || on) ? accent * 0.85f : Color.White * 0.16f);
        int tf = Math.Clamp((int)(sh * 0.018f), 11, Sc(15, u));
        Vector2 lsz = MeasureText(label, tf, 0.52f);
        DrawText(sb, label, new Vector2(r.Center.X - lsz.X / 2f, r.Y + Sc(5, u)), Color.White * 0.8f, tf, 0.52f);
        string state = on ? "ON" : "OFF";
        Vector2 ssz = MeasureText(state, tf, 0.58f);
        DrawText(sb, state, new Vector2(r.Center.X - ssz.X / 2f, r.Bottom - ssz.Y - Sc(5, u)), on ? accent : Color.White * 0.45f, tf, 0.58f);
        _creatorHits.Add(new HitBox { Rect = r, OnActivate = onToggle });
    }

    private void DrawTabButton(SpriteBatch sb, Rectangle r, string label, bool active, Color accent, float u)
    {
        bool hover = r.Contains(_mousePos);
        DrawBoxOutline(sb, r, active ? accent * 0.22f : new Color(18, 20, 32), (active || hover) ? accent : Color.White * 0.2f);
        int tf = Math.Clamp((int)(r.Height * 0.44f), 12, Sc(18, u));
        Vector2 sz = MeasureText(label, tf, 0.6f);
        DrawText(sb, label, new Vector2(r.Center.X - sz.X / 2f, r.Center.Y - sz.Y / 2f),
            active ? Color.White : Color.White * 0.6f, tf, 0.6f);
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

    private static string ShortName(string s, int maxLen)
        => s.Length <= maxLen ? s : s[..Math.Max(1, maxLen - 2)] + "..";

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
