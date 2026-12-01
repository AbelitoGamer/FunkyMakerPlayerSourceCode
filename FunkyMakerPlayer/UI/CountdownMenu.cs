#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Audio;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using SixLabors.ImageSharp.PixelFormats;

namespace FunkyMakerPlayer.UI;

/// <summary>
/// Countdown pack selector + integrated Countdown creator UI
/// for ready.png, set.png, go.png + optional three/two/one/go sounds
/// (or .zip / .rar / folder import). Works identically on Desktop and Android.
/// </summary>
public class CountdownMenu : IScreenOverlay
{
    private readonly Texture2D _pixel;
    private readonly SpriteFont _font;
    private readonly FontRenderer? _fontRenderer;
    private GraphicsDevice? _graphicsDevice;

    public bool IsActive { get; set; } = false;
    public int Selection { get; set; } = 0;
    public bool SelectionConfirmed { get; private set; } = false;
    private readonly PickerTouch _touch = new();

    private List<string> _packs = new();
    private Texture2D? _previewReady = null;
    private Texture2D? _previewSet = null;
    private Texture2D? _previewGo = null;
    private int _scrollOffset = 0;
    private int _visibleRows = 10;
    private Rectangle _addBtnRect;

    // ── Creator sub-screen state ─────────────────────────────────────────────
    private enum PickTarget
    {
        None,
        ZipArchive,
        ImgReady,
        ImgSet,
        ImgGo,
        SndThree,
        SndTwo,
        SndOne,
        SndGo
    }

    private sealed class HitBox
    {
        public Rectangle Rect;
        public Action OnActivate = null!;
    }

    private bool _creatorOpen = false;
    private string _packName = "";
    private bool _editingName = false;
    private float _cursorBlink = 0f;
    private readonly Stopwatch _frameClock = Stopwatch.StartNew();
    private MouseState _prevInputMs;
    private Microsoft.Xna.Framework.Point _mousePos;

    // 3 image slots: [0]=READY, [1]=SET, [2]=GO!
    private readonly string?[] _imgPaths = new string?[3];
    private readonly Texture2D?[] _imgThumbs = new Texture2D?[3];

    // 4 sound slots: [0]=three ("3"), [1]=two ("2"), [2]=one ("1"), [3]=go ("GO!")
    private readonly string?[] _sndPaths = new string?[4];
    private readonly SoundEffect?[] _sndCustom = new SoundEffect?[4];
    private readonly SoundEffect?[] _sndDefault = new SoundEffect?[4];

    // Live 4-beat preview state
    private const float BeatDuration = 0.55f;
    private float _previewCycleTimer = 0f;
    private bool _previewAudioRun = false;
    private int _lastPlayedBeat = -1;

    private Texture2D? _playIcon;
    private Texture2D? _clearIcon;
    private bool _iconsLoaded = false;

    private Rectangle _creatorBackRect, _creatorCreateRect;
    private Rectangle _nameBoxRect, _zipBtnRect, _folderBtnRect;
    private readonly List<HitBox> _creatorHits = new();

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
    private string? _pendingAndroidName;
#endif

    public CountdownMenu(Texture2D pixel, SpriteFont font, FontRenderer? fontRenderer = null)
    {
        _pixel = pixel;
        _font = font;
        _fontRenderer = fontRenderer;
    }

    public void Open(GraphicsDevice graphicsDevice)
    {
        _graphicsDevice = graphicsDevice;
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        ClearCreatorSlots();

        ScanAvailablePacks();
        Selection = _packs.IndexOf(Game1.SelectedCountdown);
        if (Selection < 0) Selection = 0;
        _scrollOffset = 0;
        EnsureSelectionVisible();

        LoadPreview(_packs[Selection], graphicsDevice);
        SelectionConfirmed = false;
        _statusMessage = "";
        _statusTimer = 0f;
        SyncAllInput();
        IsActive = true;
    }

#if !ANDROID
    /// <summary>Dev-only hook for FMP_OPEN=countdowns[:add|demo] screenshot verification.</summary>
    public void DevOpen(string sub)
    {
        if (_graphicsDevice == null) return;
        string s = (sub ?? "").Trim().ToLowerInvariant();
        if (s is "add" or "create" or "demo")
        {
            OpenCreator(_graphicsDevice);
            if (s == "demo")
            {
                _packName = "Countdown Demo";
                string? defDir = Directory.Exists(DefaultMods.CountdownDir)
                    ? DefaultMods.CountdownDir
                    : DefaultMods.Bundled("countdowns", DefaultMods.CountdownName);
                if (!string.IsNullOrEmpty(defDir) && Directory.Exists(defDir))
                {
                    TryAssignImageSlot(0, CaseInsensitivePaths.Find(defDir, "ready.png"), _graphicsDevice);
                    TryAssignImageSlot(1, CaseInsensitivePaths.Find(defDir, "set.png"), _graphicsDevice);
                    TryAssignImageSlot(2, CaseInsensitivePaths.Find(defDir, "go.png"), _graphicsDevice);
                    TryAssignAudioSlot(0, SoundFiles.Find(defDir, "three", "intro3"));
                    TryAssignAudioSlot(2, SoundFiles.Find(defDir, "one", "intro1"));
                }
                _previewCycleTimer = BeatDuration * 1.35f; // show READY sprite clearly on screenshot
            }
        }
    }
#endif

    public void Close()
    {
        if (_creatorOpen)
            CloseCreator();

        IsActive = false;
        _editingName = false;
        TextEntry.Capturing = false;
        DisposeSelectorPreview();
    }

    private void DisposeSelectorPreview()
    {
        try { _previewReady?.Dispose(); } catch { }
        try { _previewSet?.Dispose(); } catch { }
        try { _previewGo?.Dispose(); } catch { }
        _previewReady = null;
        _previewSet = null;
        _previewGo = null;
    }

    private void ScanAvailablePacks()
    {
        _packs.Clear();
        _packs.Add("default");

        try
        {
            string countdownsDir = PlatformPaths.GetCountdownsPath();
            if (Directory.Exists(countdownsDir))
            {
                foreach (string dir in Directory.GetDirectories(countdownsDir))
                {
                    string name = Path.GetFileName(dir);
                    if (!string.IsNullOrEmpty(name) && !DefaultMods.IsDefaultCountdown(name))
                    {
                        string readyPath = CaseInsensitivePaths.Find(dir, "ready.png");
                        string setPath = CaseInsensitivePaths.Find(dir, "set.png");
                        string goPath = CaseInsensitivePaths.Find(dir, "go.png");

                        if (File.Exists(readyPath) && File.Exists(setPath) && File.Exists(goPath))
                            _packs.Add(name);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CountdownMenu] Error scanning packs: {ex.Message}");
        }
    }

    private void EnsureSelectionVisible()
    {
        if (Selection < _scrollOffset) _scrollOffset = Selection;
        if (Selection >= _scrollOffset + _visibleRows)
            _scrollOffset = Math.Max(0, Selection - _visibleRows + 1);
    }

    private void LoadPreview(string packName, GraphicsDevice graphicsDevice)
    {
        DisposeSelectorPreview();
        try
        {
            _previewReady = LoadPreviewImage(packName, "ready.png", graphicsDevice);
            _previewSet = LoadPreviewImage(packName, "set.png", graphicsDevice);
            _previewGo = LoadPreviewImage(packName, "go.png", graphicsDevice);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CountdownMenu] Error loading preview for '{packName}': {ex.Message}");
        }
    }

    private static Texture2D? LoadPreviewImage(string packName, string fileName, GraphicsDevice graphicsDevice)
    {
        foreach (string path in CountdownOverlay.CandidatePaths(packName, fileName))
        {
            if (!File.Exists(path)) continue;
            return LoadTextureSafe(graphicsDevice, path);
        }
        return null;
    }

    private static Texture2D? LoadTextureSafe(GraphicsDevice gd, string path)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            using var ms = new MemoryStream(bytes);
            using var img = SixLabors.ImageSharp.Image.Load<Rgba32>(ms);
            if (img.Width <= 0 || img.Height <= 0) return null;
            var pixels = new Microsoft.Xna.Framework.Color[img.Width * img.Height];
            img.ProcessPixelRows(acc =>
            {
                for (int y = 0; y < img.Height; y++)
                {
                    var row = acc.GetRowSpan(y);
                    int b = y * img.Width;
                    for (int x = 0; x < img.Width; x++)
                    {
                        var p = row[x];
                        pixels[b + x] = Microsoft.Xna.Framework.Color.FromNonPremultiplied(p.R, p.G, p.B, p.A);
                    }
                }
            });
            var tex = new Texture2D(gd, img.Width, img.Height);
            tex.SetData(pixels);
            return tex;
        }
        catch
        {
            return null;
        }
    }

    public void Update(KeyboardState kb, KeyboardState prevKb, GraphicsDevice graphicsDevice)
    {
        if (!IsActive) return;
        _graphicsDevice = graphicsDevice;

        float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, 0f, 0.2f);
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
            if (readyName.Length > 0) _packName = readyName.Trim();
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
            AdvanceCreatorPreview(dt);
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

        if (wheelDelta != 0 && _packs.Count > 0)
        {
            int step = wheelDelta > 0 ? -1 : 1;
            int next = Math.Clamp(Selection + step, 0, _packs.Count - 1);
            if (next != Selection)
            {
                Selection = next;
                EnsureSelectionVisible();
                LoadPreview(_packs[Selection], graphicsDevice);
            }
        }

        var tap = _touch.Poll(Selection);
        if (tap.Select is int pick && pick >= 0 && pick < _packs.Count && pick != Selection)
        {
            Selection = pick;
            EnsureSelectionVisible();
            LoadPreview(_packs[Selection], graphicsDevice);
        }

        if (kb.IsKeyDown(Keys.Up) && !prevKb.IsKeyDown(Keys.Up) && _packs.Count > 0)
        {
            Selection = (Selection - 1 + _packs.Count) % _packs.Count;
            EnsureSelectionVisible();
            LoadPreview(_packs[Selection], graphicsDevice);
        }

        if (kb.IsKeyDown(Keys.Down) && !prevKb.IsKeyDown(Keys.Down) && _packs.Count > 0)
        {
            Selection = (Selection + 1) % _packs.Count;
            EnsureSelectionVisible();
            LoadPreview(_packs[Selection], graphicsDevice);
        }

        if (tap.Confirm ||
            (kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
            (kb.IsKeyDown(Keys.Space) && !prevKb.IsKeyDown(Keys.Space)))
        {
            if (_packs.Count > 0)
            {
                Game1.SelectedCountdown = _packs[Selection];
                SelectionConfirmed = true;
            }
            Close();
            return;
        }

        if (tap.Cancel || (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            Close();
    }

    // ── Creator Lifecycle & Audio ────────────────────────────────────────────

    private void OpenCreator(GraphicsDevice gd)
    {
        _creatorOpen = true;
        _editingName = false;
        _previewCycleTimer = 0f;
        _previewAudioRun = false;
        _lastPlayedBeat = -1;
        EnsureCreatorIconsLoaded(gd);
        LoadDefaultFallbackSounds();
        TextEntry.Capturing = false;
        TextEntry.Clear();
        _statusMessage = "";
        _statusTimer = 0f;
        SyncAllInput();
    }

    private void CloseCreator()
    {
        _creatorOpen = false;
        _editingName = false;
        _previewAudioRun = false;
        TextEntry.Capturing = false;
        TextEntry.Clear();
        ClearCreatorSlots();
        DisposeDefaultFallbackSounds();
        SyncAllInput();
    }

    private void EnsureCreatorIconsLoaded(GraphicsDevice gd)
    {
        if (_iconsLoaded) return;
        _iconsLoaded = true;
        _playIcon = LoadEditorIcon(gd, "play");
        _clearIcon = LoadEditorIcon(gd, "close");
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

    private void LoadDefaultFallbackSounds()
    {
        DisposeDefaultFallbackSounds();
        var dirs = new List<string> { DefaultMods.CountdownDir };
        string? bundled = DefaultMods.Bundled("countdowns", DefaultMods.CountdownName);
        if (bundled != null) dirs.Add(bundled);

        string[][] names =
        {
            new[] { "three", "intro3" },
            new[] { "two",   "intro2" },
            new[] { "one",   "intro1" },
            new[] { "go",    "introGo" },
        };

        for (int i = 0; i < 4; i++)
        {
            foreach (string d in dirs)
            {
                string? p = SoundFiles.Find(d, names[i]);
                if (p == null) continue;
                _sndDefault[i] = SoundFiles.Load(p);
                if (_sndDefault[i] != null) break;
            }
        }
    }

    private void DisposeDefaultFallbackSounds()
    {
        for (int i = 0; i < 4; i++)
        {
            try { _sndDefault[i]?.Dispose(); } catch { }
            _sndDefault[i] = null;
        }
    }

    private void PlayBeatSound(int beatIndex)
    {
        if (beatIndex < 0 || beatIndex >= 4) return;
        SoundEffect? sfx = _sndCustom[beatIndex] ?? _sndDefault[beatIndex];
        SoundFiles.Play(sfx);
    }

    private void StartPreviewAudioRun()
    {
        _previewCycleTimer = 0f;
        _previewAudioRun = true;
        _lastPlayedBeat = 0;
        PlayBeatSound(0);
    }

    private void AdvanceCreatorPreview(float dt)
    {
        float totalLen = BeatDuration * 4f;
        float next = _previewCycleTimer + dt;
        if (next >= totalLen)
        {
            next %= totalLen;
            if (_previewAudioRun)
            {
                _previewAudioRun = false;
                _lastPlayedBeat = -1;
            }
        }
        _previewCycleTimer = next;

        if (_previewAudioRun)
        {
            int curBeat = Math.Clamp((int)(_previewCycleTimer / BeatDuration), 0, 3);
            if (curBeat != _lastPlayedBeat)
            {
                _lastPlayedBeat = curBeat;
                PlayBeatSound(curBeat);
            }
        }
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
                    if (_packName.Length < 36 && c >= ' ')
                        _packName += c;
                }
            }
            if (kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back) && _packName.Length > 0)
                _packName = _packName[..^1];
            if ((kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
                (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            {
                _editingName = false;
                TextEntry.Capturing = false;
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

        if (!justClicked) return;

        if (_creatorBackRect.Contains(_mousePos)) { CloseCreator(); return; }
        if (_creatorCreateRect.Contains(_mousePos)) { SubmitCreate(gd); return; }
        if (_zipBtnRect.Contains(_mousePos)) { StartPickFile(PickTarget.ZipArchive, gd); return; }
        if (_folderBtnRect.Contains(_mousePos)) { StartPickFolder(gd); return; }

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
        string cur = _packName;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            string? entered = await TextEntry.PromptAsync("Countdown Name", "Name for the new countdown pack:", cur, password: false);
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
            PickTarget.ZipArchive => ("Countdown Archive (*.zip;*.rar)\0*.ZIP;*.zip;*.RAR;*.rar\0All Files (*.*)\0*.*\0\0", "Select Countdown Archive (.zip / .rar)"),
            PickTarget.SndThree or PickTarget.SndTwo or PickTarget.SndOne or PickTarget.SndGo
                => ("Audio Files (*.ogg;*.wav;*.mp3)\0*.OGG;*.ogg;*.WAV;*.wav;*.MP3;*.mp3\0All Files (*.*)\0*.*\0\0", "Select Countdown Sound (.ogg / .wav / .mp3)"),
            _ => ("PNG Image (*.png)\0*.PNG;*.png\0All Files (*.*)\0*.*\0\0", "Select Countdown PNG Image")
        };

#if ANDROID
        _androidPickerBusy = true;
        _androidStagingDir ??= Path.Combine(Path.GetTempPath(), "fmp_cd_ui_" + Guid.NewGuid().ToString("N")[..8]);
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
        string? dir = PlatformPaths.PickDesktopFolder("Select Countdown Folder (ready / set / go)");
        SyncAllInput();
        if (!string.IsNullOrEmpty(dir))
            HandlePickedFolder(dir, Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), gd);
#endif
    }

    private void HandlePickedFolder(string folderPath, string displayName, GraphicsDevice gd)
    {
        try
        {
            string? preferred = !string.IsNullOrWhiteSpace(_packName)
                ? _packName
                : (!string.IsNullOrWhiteSpace(displayName) ? displayName : null);
            var res = CountdownImporter.ImportFromFolder(folderPath, preferred);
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
            string? preferred = string.IsNullOrWhiteSpace(_packName) ? null : _packName;
            var res = CountdownImporter.ImportFromArchive(path, preferred);
            ApplyFinishedImport(res, gd);
            return;
        }

        string ext = Path.GetExtension(displayName);
        if (target is PickTarget.ImgReady or PickTarget.ImgSet or PickTarget.ImgGo)
        {
            if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .png image.", isError: true, duration: 4.0f);
                return;
            }
            int slot = target switch { PickTarget.ImgReady => 0, PickTarget.ImgSet => 1, _ => 2 };
            if (!TryAssignImageSlot(slot, path, gd))
            {
                SetStatus("Invalid or unreadable PNG image.", isError: true, duration: 4.0f);
                return;
            }
            // Jump live preview to the newly picked image beat
            _previewCycleTimer = (slot + 1) * BeatDuration + BeatDuration * 0.35f;
#if !ANDROID
            AutoFillSiblingsFromDirectory(Path.GetDirectoryName(path), gd);
#endif
            return;
        }

        if (target is PickTarget.SndThree or PickTarget.SndTwo or PickTarget.SndOne or PickTarget.SndGo)
        {
            if (Array.FindIndex(SoundFiles.Extensions, e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)) < 0)
            {
                SetStatus("Please select an .ogg, .wav, or .mp3 audio file.", isError: true, duration: 4.0f);
                return;
            }
            int sIdx = target switch
            {
                PickTarget.SndThree => 0,
                PickTarget.SndTwo   => 1,
                PickTarget.SndOne   => 2,
                _                   => 3
            };
            if (!TryAssignAudioSlot(sIdx, path))
            {
                SetStatus("Could not decode audio file.", isError: true, duration: 4.0f);
                return;
            }
            PlayBeatSound(sIdx);
        }
    }

    private bool TryAssignImageSlot(int slot, string? path, GraphicsDevice gd)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        var tex = LoadTextureSafe(gd, path);
        if (tex == null) return false;
        try { _imgThumbs[slot]?.Dispose(); } catch { }
        _imgThumbs[slot] = tex;
        _imgPaths[slot] = path;
        return true;
    }

    private bool TryAssignAudioSlot(int slot, string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return false;
        var sfx = SoundFiles.Load(path);
        if (sfx == null) return false;
        try { _sndCustom[slot]?.Dispose(); } catch { }
        _sndCustom[slot] = sfx;
        _sndPaths[slot] = path;
        return true;
    }

    private void ClearAudioSlot(int slot)
    {
        try { _sndCustom[slot]?.Dispose(); } catch { }
        _sndCustom[slot] = null;
        _sndPaths[slot] = null;
    }

#if !ANDROID
    private void AutoFillSiblingsFromDirectory(string? dir, GraphicsDevice gd)
    {
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return;

        string[] reqFiles = { "ready.png", "set.png", "go.png" };
        for (int i = 0; i < 3; i++)
        {
            if (!string.IsNullOrEmpty(_imgPaths[i])) continue;
            string cand = CaseInsensitivePaths.Find(dir, reqFiles[i]);
            if (File.Exists(cand))
                TryAssignImageSlot(i, cand, gd);
        }

        string[][] sndNames =
        {
            new[] { "three", "intro3" },
            new[] { "two",   "intro2" },
            new[] { "one",   "intro1" },
            new[] { "go",    "introGo" },
        };
        for (int i = 0; i < 4; i++)
        {
            if (!string.IsNullOrEmpty(_sndPaths[i])) continue;
            string? cand = SoundFiles.Find(dir, sndNames[i]);
            if (cand != null)
                TryAssignAudioSlot(i, cand);
        }

        if (string.IsNullOrWhiteSpace(_packName))
        {
            string folder = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrWhiteSpace(folder) &&
                !folder.Equals("images", StringComparison.OrdinalIgnoreCase) &&
                !folder.Equals("countdown", StringComparison.OrdinalIgnoreCase) &&
                !folder.Equals("countdowns", StringComparison.OrdinalIgnoreCase) &&
                !folder.Equals("Downloads", StringComparison.OrdinalIgnoreCase) &&
                !folder.Equals("Desktop", StringComparison.OrdinalIgnoreCase) &&
                !DefaultMods.IsDefaultCountdown(folder))
            {
                _packName = folder;
            }
        }
    }
#endif

    private void SubmitCreate(GraphicsDevice gd)
    {
        var res = CountdownImporter.CreateFromSlots(
            _packName,
            _imgPaths[0], _imgPaths[1], _imgPaths[2],
            _sndPaths[0], _sndPaths[1], _sndPaths[2], _sndPaths[3]);
        ApplyFinishedImport(res, gd);
    }

    private void ApplyFinishedImport(CountdownImporter.ImportResult res, GraphicsDevice gd)
    {
        if (!res.Success || string.IsNullOrEmpty(res.PackName))
        {
            SetStatus(res.Message, isError: true, duration: 5.0f);
            return;
        }

        CloseCreator();
        ScanAvailablePacks();
        int idx = _packs.IndexOf(res.PackName);
        if (idx >= 0)
        {
            Selection = idx;
            EnsureSelectionVisible();
            LoadPreview(_packs[Selection], gd);
        }
        SetStatus(res.Message, isError: false, duration: 4.5f);
    }

    private void ClearCreatorSlots()
    {
        for (int i = 0; i < 3; i++)
        {
            try { _imgThumbs[i]?.Dispose(); } catch { }
            _imgThumbs[i] = null;
            _imgPaths[i] = null;
        }
        for (int i = 0; i < 4; i++)
        {
            try { _sndCustom[i]?.Dispose(); } catch { }
            _sndCustom[i] = null;
            _sndPaths[i] = null;
        }
        _packName = "";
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
        Color accent = new Color(0xFF, 0x44, 0x88);

        DrawRect(spriteBatch, 0, 0, sw, sh, Color.Black * 0.92f);

        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        _touch.BeginRows();
        DrawRect(spriteBatch, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(spriteBatch, 0, hh - 2, sw, 3, accent * 0.8f);
        DrawRect(spriteBatch, 0, 0, 4, hh, accent);

        DrawText(spriteBatch, "SELECT COUNTDOWN PACK", new Vector2(20 * u, 6 * u), accent,
            Math.Clamp((int)(sh * 0.055f), 32, 64), 1.1f);

        _touch.DrawHeaderButtons(spriteBatch, _pixel, _font, _fontRenderer, sw, sh, accent);

        // Left panel: scrollable pack list + Add button
        float listX = 20f * u;
        float listW = sw * 0.37f;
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

        int endIdx = Math.Min(_packs.Count, _scrollOffset + _visibleRows);
        for (int i = _scrollOffset; i < endIdx; i++)
        {
            int rowIdx = i - _scrollOffset;
            float y = listY + rowIdx * itemH;
            bool sel = i == Selection;
            bool cur = string.Equals(_packs[i], Game1.SelectedCountdown, StringComparison.Ordinal);

            _touch.AddRow(i, new Rectangle((int)listX, (int)y - 2, (int)listW, (int)itemH - 4));
            if (sel)
            {
                DrawRect(spriteBatch, (int)listX, (int)y - 2, (int)listW, (int)itemH - 4, accent * 0.25f);
                DrawRect(spriteBatch, (int)listX, (int)y - 2, 4, (int)itemH - 4, accent);
            }

            string displayName = DefaultMods.CountdownLabel(_packs[i]);
            if (cur) displayName += "  [ACTIVE]";
            Color textColor = sel ? Color.White : (cur ? accent : Color.White * 0.7f);
            int textSize = Math.Clamp((int)(itemH * 0.46f), 16, 34);
            DrawText(spriteBatch, displayName, new Vector2(listX + 12 * u, y + 7 * u), textColor, textSize, 0.68f);
        }

        bool addHover = _addBtnRect.Contains(_mousePos);
        DrawButton(spriteBatch, _addBtnRect, "+ ADD COUNTDOWN", addHover, new Color(0x44, 0xEE, 0x88), u);

        // Right panel: READY / SET / GO! preview
        float previewX = listX + listW + 28f * u;
        float previewW = sw - previewX - 24f * u;
        float previewY = listY - 6f;
        float previewH = addBtnY + addBtnH - previewY;

        DrawBoxOutline(spriteBatch, new Rectangle((int)previewX, (int)previewY, (int)previewW, (int)previewH),
            new Color(15, 15, 25) * 0.9f, Color.White * 0.12f);

        float slotGap = 12f * u;
        float slotH = (previewH - slotGap * 4f) / 3f;
        DrawCountdownImage(spriteBatch, _previewReady, "READY?", previewX + 10 * u, previewY + slotGap, previewW - 20 * u, slotH);
        DrawCountdownImage(spriteBatch, _previewSet, "SET", previewX + 10 * u, previewY + slotGap * 2f + slotH, previewW - 20 * u, slotH);
        DrawCountdownImage(spriteBatch, _previewGo, "GO!", previewX + 10 * u, previewY + slotGap * 3f + slotH * 2f, previewW - 20 * u, slotH);

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stCol = _statusIsError ? new Color(0xFF, 0x55, 0x66) : new Color(0x44, 0xEE, 0x88);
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

    private void DrawCountdownImage(SpriteBatch sb, Texture2D? texture, string label, float x, float y, float w, float h)
    {
        Color labelColor = new Color(0xFF, 0x88, 0xCC);
        int labelSize = Math.Clamp((int)(h * 0.16f), 14, 22);
        DrawText(sb, label, new Vector2(x + 6, y), labelColor, labelSize, 0.55f);

        float imgY = y + labelSize + 4;
        float imgH = Math.Max(20f, h - labelSize - 6);

        if (texture != null && !texture.IsDisposed)
        {
            float scale = Math.Min(w / texture.Width, imgH / texture.Height) * 0.85f;
            float imgW = texture.Width * scale;
            float imgHScaled = texture.Height * scale;
            sb.Draw(texture, new Vector2(x + (w - imgW) / 2f, imgY + (imgH - imgHScaled) / 2f),
                null, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }
        else
        {
            int size = Math.Clamp((int)(imgH * 0.22f), 13, 18);
            Vector2 m = MeasureText("No Preview", size, 0.5f);
            DrawText(sb, "No Preview", new Vector2(x + (w - m.X) / 2f, imgY + (imgH - m.Y) / 2f), Color.White * 0.3f, size, 0.5f);
        }
    }

    // ── Countdown Creator UI ─────────────────────────────────────────────────

    private void DrawCreator(SpriteBatch sb, int sw, int sh)
    {
        _creatorHits.Clear();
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
        DrawText(sb, "ADD COUNTDOWN", new Vector2(20 * u, 6 * u), pink,
            Math.Clamp((int)(sh * 0.052f), 28, Sc(56, u)), 1.2f);

        int bh = (int)(hh * 0.72f);
        int bw = (int)(bh * 2.8f);
        int bgap = Math.Max(8, bh / 3);
        int by = (hh - bh) / 2;
        bool readyToCreate = _imgThumbs[0] != null && _imgThumbs[1] != null && _imgThumbs[2] != null;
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
        int rowGap = Math.Clamp(Sc(10, u), 6, Sc(14, u));

        // Row 1: Pack Name + .ZIP/.RAR + FOLDER
        int nameH = Math.Clamp(Sc(36, u), 32, Sc(44, u));
        int quickW = Math.Clamp((int)(contentW * 0.145f), Sc(126, u), Sc(185, u));
        int folderW = Math.Clamp((int)(contentW * 0.135f), Sc(116, u), Sc(170, u));
        _nameBoxRect = new Rectangle(layoutX, y, contentW - quickW - folderW - rowGap * 2, nameH);
        _zipBtnRect = new Rectangle(_nameBoxRect.Right + rowGap, y, quickW, nameH);
        _folderBtnRect = new Rectangle(_zipBtnRect.Right + rowGap, y, folderW, nameH);

        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Y, _nameBoxRect.Width, _nameBoxRect.Height, new Color(20, 22, 36));
        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Bottom - 2, _nameBoxRect.Width, 2,
            _editingName ? pink : Color.White * 0.35f);
        int nf = Math.Clamp((int)(sh * 0.024f), 14, Sc(22, u));
        string caret = _editingName && ((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "";
        string shownName = string.IsNullOrEmpty(_packName) && !_editingName
            ? "Countdown Name (tap/click to rename)"
            : $"Name: {_packName}{caret}";
        DrawText(sb, shownName, new Vector2(_nameBoxRect.X + 12 * u, _nameBoxRect.Y + (nameH - nf) * 0.45f),
            string.IsNullOrEmpty(_packName) && !_editingName ? Color.White * 0.45f : Color.White, nf, 0.65f);

        DrawButton(sb, _zipBtnRect, ".ZIP / .RAR", _zipBtnRect.Contains(_mousePos), amber, u);
        DrawButton(sb, _folderBtnRect, "FOLDER", _folderBtnRect.Contains(_mousePos), cyan * 0.85f, u);
        y += nameH + rowGap;

        // Row 2: Left Pane (Images + Optional Sounds) + Right Pane (Live 4-Beat Preview)
        int footerH = Math.Clamp(Sc(24, u), 20, Sc(32, u));
        int bodyBottom = sh - footerH - Math.Max(4, Sc(4, u));
        int bodyH = Math.Max(220, bodyBottom - y);
        int paneGap = Math.Clamp(Sc(12, u), 10, Sc(16, u));
        int rightW = Math.Clamp((int)(contentW * 0.34f), Sc(280, u), Sc(430, u));
        int leftW = contentW - rightW - paneGap;

        int imgsH = Math.Clamp((int)(bodyH * 0.58f), 140, bodyH - 110);
        DrawCreatorImagesCard(sb, new Rectangle(layoutX, y, leftW, imgsH), u, sh, pink, green, amber);

        int sndY = y + imgsH + rowGap;
        int sndH = Math.Max(96, bodyH - imgsH - rowGap);
        DrawCreatorSoundsCard(sb, new Rectangle(layoutX, sndY, leftW, sndH), u, sh, cyan, green, amber);

        DrawCreatorPreviewPane(sb, new Rectangle(layoutX + leftW + paneGap, y, rightW, bodyH), pink, readyToCreate, u, sh);

        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stColor = _statusIsError ? new Color(0xFF, 0x55, 0x66) : green;
            int sf = Math.Clamp((int)(sh * 0.021f), 12, Sc(20, u));
            Vector2 ssz = MeasureText(_statusMessage, sf, 0.58f);
            DrawText(sb, _statusMessage, new Vector2((sw - ssz.X) / 2f, sh - ssz.Y - 4 * u), stColor, sf, 0.58f);
        }
        else
        {
            string cHint = "Pick READY, SET, and GO images (sounds are optional), or import a .ZIP / Folder.";
            int hf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
            Vector2 hsz = MeasureText(cHint, hf, 0.54f);
            DrawText(sb, cHint, new Vector2((sw - hsz.X) / 2f, sh - hsz.Y - 4 * u), Color.White * 0.45f, hf, 0.54f);
        }
    }

    private void DrawCreatorImagesCard(SpriteBatch sb, Rectangle r, float u, int sh, Color pink, Color green, Color amber)
    {
        DrawBoxOutline(sb, r, new Color(16, 18, 30), pink * 0.5f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int hdrF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        DrawText(sb, "Countdown Images", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.6f);

        int pickedCount = (_imgThumbs[0] != null ? 1 : 0) + (_imgThumbs[1] != null ? 1 : 0) + (_imgThumbs[2] != null ? 1 : 0);
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, pickedCount == 3 ? "READY" : "REQUIRED",
            pickedCount == 3 ? green : amber, Math.Max(11, hdrF - Sc(4, u)));

        int gap = Math.Clamp(Sc(10, u), 6, Sc(14, u));
        int slotY = r.Y + pad + hdrF + Sc(8, u);
        int slotH = Math.Max(80, r.Bottom - pad - slotY);
        int slotW = (r.Width - pad * 2 - gap * 2) / 3;

        string[] titles = { "READY", "SET", "GO!" };
        PickTarget[] targets = { PickTarget.ImgReady, PickTarget.ImgSet, PickTarget.ImgGo };
        Color[] slotCols = { new(0xFF, 0xAA, 0x33), new(0xFF, 0x55, 0x88), new(0x44, 0xEE, 0x88) };

        for (int i = 0; i < 3; i++)
        {
            int sx = r.X + pad + i * (slotW + gap);
            int swSlot = i == 2 ? (r.Right - pad - sx) : slotW;
            var card = new Rectangle(sx, slotY, swSlot, slotH);
            bool has = _imgThumbs[i] != null && !_imgThumbs[i]!.IsDisposed;
            DrawBoxOutline(sb, card, new Color(11, 13, 22), has ? green * 0.55f : Color.White * 0.14f);

            int cPad = Math.Clamp(Sc(8, u), 6, Sc(10, u));
            int tf = Math.Clamp((int)(sh * 0.020f), 12, Sc(17, u));
            DrawText(sb, titles[i], new Vector2(card.X + cPad, card.Y + cPad - 1), slotCols[i], tf, 0.56f);
            DrawBadgeRight(sb, card.Right - cPad, card.Y + cPad - 1, has ? "OK" : "REQ", has ? green : amber, Math.Max(10, tf - Sc(3, u)));

            int btnH = Math.Clamp(Sc(32, u), 26, Sc(38, u));
            var btnR = new Rectangle(card.X + cPad, card.Bottom - cPad - btnH, card.Width - cPad * 2, btnH);
            var thumbBox = new Rectangle(card.X + cPad, card.Y + cPad + tf + Sc(5, u),
                card.Width - cPad * 2, Math.Max(28, btnR.Y - Sc(6, u) - (card.Y + cPad + tf + Sc(5, u))));
            DrawBoxOutline(sb, thumbBox, Color.Black * 0.45f, Color.White * 0.08f);

            if (has)
            {
                var tex = _imgThumbs[i]!;
                float s = Math.Min((thumbBox.Width - 8f) / Math.Max(1, tex.Width), (thumbBox.Height - 8f) / Math.Max(1, tex.Height));
                float dw = tex.Width * s;
                float dh = tex.Height * s;
                sb.Draw(tex, new Rectangle((int)(thumbBox.Center.X - dw / 2f), (int)(thumbBox.Center.Y - dh / 2f), (int)dw, (int)dh), Color.White);
            }
            else
            {
                int pf = Math.Clamp(Sc(14, u), 11, Sc(17, u));
                Vector2 pm = MeasureText("PNG", pf, 0.5f);
                DrawText(sb, "PNG", new Vector2(thumbBox.Center.X - pm.X / 2f, thumbBox.Center.Y - pm.Y / 2f), Color.White * 0.22f, pf, 0.5f);
            }

            DrawButton(sb, btnR, has ? "CHANGE" : "PICK PNG", btnR.Contains(_mousePos), has ? green : pink, u);
            PickTarget capT = targets[i];
            _creatorHits.Add(new HitBox { Rect = btnR, OnActivate = () => StartPickFile(capT, _graphicsDevice!) });
            _creatorHits.Add(new HitBox { Rect = thumbBox, OnActivate = () => StartPickFile(capT, _graphicsDevice!) });
        }
    }

    private void DrawCreatorSoundsCard(SpriteBatch sb, Rectangle r, float u, int sh, Color cyan, Color green, Color amber)
    {
        DrawBoxOutline(sb, r, new Color(16, 18, 30), cyan * 0.4f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int hdrF = Math.Clamp((int)(sh * 0.021f), 12, Sc(19, u));
        DrawText(sb, "Countdown Sounds", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.58f);
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, "OPTIONAL", cyan * 0.85f, Math.Max(10, hdrF - Sc(4, u)));

        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int slotY = r.Y + pad + hdrF + Sc(7, u);
        int slotH = Math.Max(58, r.Bottom - pad - slotY);
        int slotW = (r.Width - pad * 2 - gap * 3) / 4;

        string[] beatTitles = { "3", "2", "1", "GO!" };
        PickTarget[] targets = { PickTarget.SndThree, PickTarget.SndTwo, PickTarget.SndOne, PickTarget.SndGo };

        for (int i = 0; i < 4; i++)
        {
            int sx = r.X + pad + i * (slotW + gap);
            int swSlot = i == 3 ? (r.Right - pad - sx) : slotW;
            var card = new Rectangle(sx, slotY, swSlot, slotH);
            bool hasCustom = _sndCustom[i] != null;
            DrawBoxOutline(sb, card, new Color(11, 13, 22), hasCustom ? green * 0.55f : Color.White * 0.14f);

            int cPad = Math.Clamp(Sc(7, u), 5, Sc(10, u));
            int tf = Math.Clamp((int)(sh * 0.020f), 12, Sc(17, u));
            DrawText(sb, beatTitles[i], new Vector2(card.X + cPad, card.Y + cPad - 1),
                hasCustom ? green : Color.White * 0.9f, tf, 0.58f);

            // Small Play icon button at top-right of sound card
            int playSz = Math.Clamp(Sc(24, u), 20, Sc(30, u));
            var playR = new Rectangle(card.Right - cPad - playSz, card.Y + cPad - 1, playSz, playSz);
            bool playHover = playR.Contains(_mousePos);
            DrawBoxOutline(sb, playR, playHover ? cyan * 0.25f : new Color(18, 22, 34), playHover ? cyan : cyan * 0.55f);
            DrawIconFit(sb, _playIcon, playR, playHover ? Color.White : cyan, ">", u);
            int capBeat = i;
            _creatorHits.Add(new HitBox { Rect = playR, OnActivate = () => PlayBeatSound(capBeat) });

            int btnH = Math.Clamp(Sc(28, u), 24, Sc(34, u));
            int midY = card.Y + cPad + playSz + ((card.Bottom - cPad - btnH) - (card.Y + cPad + playSz)) / 2;
            int stF = Math.Clamp((int)(sh * 0.017f), 11, Sc(14, u));
            string stateLabel = hasCustom ? "Custom Audio" : "Default Audio";
            Vector2 sm = MeasureText(stateLabel, stF, 0.48f);
            DrawText(sb, stateLabel, new Vector2(card.Center.X - sm.X / 2f, midY - sm.Y / 2f),
                hasCustom ? green * 0.9f : Color.White * 0.45f, stF, 0.48f);

            if (hasCustom)
            {
                int clrW = btnH;
                var pickR = new Rectangle(card.X + cPad, card.Bottom - cPad - btnH, Math.Max(40, card.Width - cPad * 2 - clrW - 4), btnH);
                var clrR = new Rectangle(pickR.Right + 4, pickR.Y, card.Right - cPad - (pickR.Right + 4), btnH);
                DrawButton(sb, pickR, "CHANGE", pickR.Contains(_mousePos), green, u);
                bool clrHover = clrR.Contains(_mousePos);
                DrawBoxOutline(sb, clrR, clrHover ? new Color(0xFF, 0x55, 0x66) * 0.25f : new Color(22, 18, 28),
                    clrHover ? new Color(0xFF, 0x55, 0x66) : new Color(0xFF, 0x55, 0x66) * 0.6f);
                DrawIconFit(sb, _clearIcon, clrR, new Color(0xFF, 0x77, 0x88), "X", u);
                PickTarget capT = targets[i];
                _creatorHits.Add(new HitBox { Rect = pickR, OnActivate = () => StartPickFile(capT, _graphicsDevice!) });
                _creatorHits.Add(new HitBox { Rect = clrR, OnActivate = () => ClearAudioSlot(capBeat) });
            }
            else
            {
                var pickR = new Rectangle(card.X + cPad, card.Bottom - cPad - btnH, card.Width - cPad * 2, btnH);
                DrawButton(sb, pickR, "PICK AUDIO", pickR.Contains(_mousePos), cyan * 0.85f, u);
                PickTarget capT = targets[i];
                _creatorHits.Add(new HitBox { Rect = pickR, OnActivate = () => StartPickFile(capT, _graphicsDevice!) });
            }
        }
    }

    private void DrawCreatorPreviewPane(SpriteBatch sb, Rectangle r, Color accent, bool ready, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(14, 16, 26), accent * 0.55f);
        int pad = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int hdrF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        DrawText(sb, "LIVE PREVIEW", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.58f);

        Color readyCol = ready ? new Color(0x44, 0xEE, 0x88) : new Color(0xFF, 0xBB, 0x44);
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, ready ? "READY" : "NEEDS 3 PNGS", readyCol, Math.Max(11, hdrF - Sc(4, u)));

        int playBtnH = Math.Clamp(Sc(38, u), 32, Sc(46, u));
        var playBtnR = new Rectangle(r.X + pad, r.Bottom - pad - playBtnH, r.Width - pad * 2, playBtnH);

        int topY = r.Y + pad + hdrF + Sc(8, u);
        int canvasH = Math.Max(140, playBtnR.Y - Sc(8, u) - topY);
        var canvas = new Rectangle(r.X + pad, topY, r.Width - pad * 2, canvasH);
        DrawBoxOutline(sb, canvas, new Color(8, 10, 17), Color.White * 0.12f);

        int curBeat = Math.Clamp((int)(_previewCycleTimer / BeatDuration), 0, 3);
        float beatT = (_previewCycleTimer % BeatDuration) / BeatDuration;
        float alpha = beatT < 0.15f ? beatT / 0.15f : (beatT > 0.75f ? 1f - (beatT - 0.75f) / 0.25f : 1f);
        alpha = MathHelper.Clamp(alpha, 0f, 1f);
        float pop = 1.0f + (1f - Math.Min(1f, beatT * 3.2f)) * 0.08f;

        // Beat pills at bottom of canvas (3 | 2 | 1 | GO!)
        int pillH = Math.Clamp(Sc(26, u), 22, Sc(32, u));
        int pillPad = Sc(8, u);
        int pillGap = Sc(6, u);
        int pillW = (canvas.Width - pillPad * 2 - pillGap * 3) / 4;
        int pillY = canvas.Bottom - pillPad - pillH;
        string[] beatLabels = { "3", "2", "1", "GO!" };
        Color[] beatCols = { new(0x00, 0xEE, 0xFF), new(0xFF, 0xAA, 0x33), new(0xFF, 0x55, 0x88), new(0x44, 0xEE, 0x88) };

        for (int i = 0; i < 4; i++)
        {
            int px = canvas.X + pillPad + i * (pillW + pillGap);
            int pw = i == 3 ? (canvas.Right - pillPad - px) : pillW;
            var pr = new Rectangle(px, pillY, pw, pillH);
            bool active = curBeat == i;
            bool hover = pr.Contains(_mousePos);
            DrawBoxOutline(sb, pr, active ? beatCols[i] * 0.24f : new Color(16, 18, 28),
                (active || hover) ? beatCols[i] : Color.White * 0.16f);
            int pf = Math.Clamp((int)(pillH * 0.48f), 11, Sc(15, u));
            Vector2 pm = MeasureText(beatLabels[i], pf, 0.52f);
            DrawText(sb, beatLabels[i], new Vector2(pr.Center.X - pm.X / 2f, pr.Center.Y - pm.Y / 2f),
                active ? Color.White : beatCols[i] * 0.75f, pf, 0.52f);

            int cap = i;
            _creatorHits.Add(new HitBox
            {
                Rect = pr,
                OnActivate = () =>
                {
                    _previewAudioRun = false;
                    _previewCycleTimer = cap * BeatDuration + BeatDuration * 0.25f;
                    PlayBeatSound(cap);
                }
            });
        }

        // Stage area above beat pills
        var stage = new Rectangle(canvas.X + Sc(10, u), canvas.Y + Sc(10, u),
            canvas.Width - Sc(20, u), Math.Max(60, pillY - Sc(10, u) - (canvas.Y + Sc(10, u))));

        if (curBeat == 0)
        {
            int bigF = Math.Clamp((int)(stage.Height * 0.34f), 28, Sc(72, u));
            Vector2 bm = MeasureText("3", bigF, 1.2f);
            DrawText(sb, "3", new Vector2(stage.Center.X - bm.X / 2f, stage.Center.Y - bm.Y / 2f),
                beatCols[0] * (0.35f + 0.55f * alpha), bigF, 1.2f);
        }
        else
        {
            int imgSlot = curBeat - 1; // 0=READY, 1=SET, 2=GO!
            Texture2D? tex = _imgThumbs[imgSlot];
            if (tex != null && !tex.IsDisposed)
            {
                float s = Math.Min((float)stage.Width / Math.Max(1, tex.Width), (float)stage.Height / Math.Max(1, tex.Height)) * 0.86f * pop;
                float dw = tex.Width * s;
                float dh = tex.Height * s;
                sb.Draw(tex, new Rectangle((int)(stage.Center.X - dw / 2f), (int)(stage.Center.Y - dh / 2f), (int)dw, (int)dh),
                    Color.White * alpha);
            }
            else
            {
                string[] fallbacks = { "READY?", "SET", "GO!" };
                int bigF = Math.Clamp((int)(stage.Height * 0.22f), 20, Sc(48, u));
                Vector2 fm = MeasureText(fallbacks[imgSlot], bigF, 0.9f);
                DrawText(sb, fallbacks[imgSlot], new Vector2(stage.Center.X - fm.X / 2f, stage.Center.Y - fm.Y / 2f),
                    beatCols[curBeat] * (0.4f + 0.5f * alpha), bigF, 0.9f);
            }
        }

        bool playBtnHover = playBtnR.Contains(_mousePos);
        Color playCol = _previewAudioRun ? new Color(0x44, 0xEE, 0x88) : accent;
        DrawButton(sb, playBtnR, _previewAudioRun ? "PLAYING..." : "TEST WITH SOUND", playBtnHover, playCol, u);
        _creatorHits.Add(new HitBox { Rect = playBtnR, OnActivate = StartPreviewAudioRun });
    }

    // ── Shared UI Primitives ─────────────────────────────────────────────────

    private void DrawIconFit(SpriteBatch sb, Texture2D? tex, Rectangle r, Color tint, string fallback, float u)
    {
        if (tex != null && !tex.IsDisposed)
        {
            int pad = Math.Clamp(Sc(4, u, 3), 3, Sc(7, u));
            float maxW = Math.Max(6, r.Width - pad * 2);
            float maxH = Math.Max(6, r.Height - pad * 2);
            float s = Math.Min(maxW / Math.Max(1, tex.Width), maxH / Math.Max(1, tex.Height));
            float dw = tex.Width * s;
            float dh = tex.Height * s;
            sb.Draw(tex, new Rectangle((int)(r.Center.X - dw / 2f), (int)(r.Center.Y - dh / 2f), (int)dw, (int)dh), tint);
        }
        else
        {
            int tf = Math.Clamp((int)(r.Height * 0.48f), 11, Sc(16, u));
            Vector2 sz = MeasureText(fallback, tf, 0.55f);
            DrawText(sb, fallback, new Vector2(r.Center.X - sz.X / 2f, r.Center.Y - sz.Y / 2f), tint, tf, 0.55f);
        }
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
