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
/// Arrows/NoteStyle selector menu with live preview and a 2-section skin creator
/// (Codename Atlas XML with Normal / Negative X / Positive O slots + Funky Maker FMM slots).
/// Works identically with mouse/keyboard on Desktop and touch on Android.
/// </summary>
public class ArrowsMenu : IScreenOverlay
{
    private readonly Texture2D _pixel;
    private readonly SpriteFont _font;
    private readonly FontRenderer? _fontRenderer;

    public bool IsActive { get; set; } = false;
    public int Selection { get; set; } = 0;
    public bool SelectionConfirmed { get; private set; } = false;
    private readonly PickerTouch _touch = new();

    private List<string> _styles = new();
    private NoteStyle? _previewStyle = null;
    private int _scrollOffset = 0;
    private int _visibleRows = 10;

    // ── Skin creator sub-screen state ────────────────────────────────────────
    private enum CreatorTab { AtlasXml = 0, Fmm = 1, Osu = 2 }

    private enum PickTarget
    {
        None,
        ZipArchive,
        Folder,
        XmlMainPng, XmlMainXml,
        XmlNegPng, XmlNegXml,
        XmlPosPng, XmlPosXml,
        XmlMissAudio,
        FmmNotePng, FmmGoodPng, FmmBadPng, FmmHoldTrailPng, FmmHoldEndPng, FmmMissAudio,
        OsuArchive, OsuFolder, OsuMissAudio
    }

    private sealed class AtlasSlotCache
    {
        public int FrameCount;
        public readonly AtlasFrame?[] StrumFrames = new AtlasFrame?[4];
        public readonly AtlasFrame?[] PressFrames = new AtlasFrame?[4];
        public readonly AtlasFrame?[] ConfirmFrames = new AtlasFrame?[4];
        public readonly AtlasFrame?[] NoteFrames = new AtlasFrame?[4];
        public readonly AtlasFrame?[] HoldPieceFrames = new AtlasFrame?[4];
        public readonly AtlasFrame?[] HoldEndFrames = new AtlasFrame?[4];
        public string? Error;
    }

    private sealed class SlotFile
    {
        public string? Path;
        public string DisplayName = "";
        public Texture2D? Preview;

        public bool HasFile => !string.IsNullOrEmpty(Path) && File.Exists(Path);

        public void Clear()
        {
            Path = null;
            DisplayName = "";
            DisposePreview();
        }

        public void DisposePreview()
        {
            if (Preview != null)
            {
                try { if (!Preview.IsDisposed) Preview.Dispose(); } catch { }
                Preview = null;
            }
        }
    }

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

    private enum CreatorSubView { Files = 0, Properties = 1 }

    private bool _creatorOpen = false;
    private CreatorTab _creatorTab = CreatorTab.AtlasXml;
    private CreatorSubView _creatorSubView = CreatorSubView.Files;
    private int _selectedColorSlot = 0; // 0..3: L/D/U/R, 4: Strum, 5: Bad X, 6: Good O
    private string _skinName = "";
    private bool _editingName = false;
    private float _cursorBlink = 0f;
    private float _previewTime = 0f;
    private readonly Stopwatch _frameClock = new();
    private MouseState _prevInputMs;

    private Rectangle _addBtnRect;
    private Rectangle _creatorBackRect, _creatorCreateRect;
    private Rectangle _tabXmlRect, _tabFmmRect, _tabOsuRect;
    private Rectangle _subFilesRect, _subPropsRect;
    private Rectangle _nameBoxRect, _zipBtnRect, _folderBtnRect;
    private readonly List<HitBox> _creatorHits = new();
    private readonly List<SliderBar> _creatorSliders = new();
    private SliderBar? _activeSlider = null;
    private Point _mousePos;
    private bool _hoverAddBtn;

    // Atlas XML (3 slots + multiple miss sounds + skin.json options) + cached Sparrow preview frames
    private readonly SlotFile _xmlMainPng = new(), _xmlMainXml = new();
    private readonly SlotFile _xmlNegPng = new(), _xmlNegXml = new();
    private readonly SlotFile _xmlPosPng = new(), _xmlPosXml = new();
    private readonly List<SlotFile> _xmlMissList = new();
    private AtlasSlotCache? _xmlMainCache, _xmlNegCache, _xmlPosCache;
    private NoteStyleImporter.SkinOptions _xmlOpts = NoteStyleImporter.SkinOptions.DefaultForAtlas();

    // FMM (5 image slots + multiple miss sounds + skin.json options)
    private readonly SlotFile _fmmNote = new(), _fmmGood = new(), _fmmBad = new();
    private readonly SlotFile _fmmTrail = new(), _fmmEnd = new();
    private readonly List<SlotFile> _fmmMissList = new();
    private NoteStyleImporter.SkinOptions _fmmOpts = NoteStyleImporter.SkinOptions.DefaultForFmm();

    // osu!mania (.osk / skin folder + optional miss sounds)
    private string? _osuStagingDir;
    private string _osuSourceDisplay = "";
    private string _osuInfoLine = "";
    private NoteStyle? _osuPreviewStyle;
    private readonly List<SlotFile> _osuMissList = new();
    private readonly NoteStyleImporter.SkinOptions _osuOpts = NoteStyleImporter.SkinOptions.DefaultForAtlas();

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
        public List<string>? MultiPaths;
    }
    private PendingAndroidPick? _pendingPick;
    private string? _pendingAndroidName;
    private volatile bool _androidPickerBusy;
#endif

    public ArrowsMenu(Texture2D pixel, SpriteFont font, FontRenderer? fontRenderer = null)
    {
        _pixel = pixel;
        _font = font;
        _fontRenderer = fontRenderer;
    }

    public void Open(GraphicsDevice graphicsDevice)
    {
        _styles = NoteStyle.GetAvailableStyles();
        Selection = _styles.IndexOf(Game1.NoteStyleName);
        if (Selection < 0) Selection = 0;
        _scrollOffset = 0;
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        _statusMessage = "";
        _statusTimer = 0f;
        _frameClock.Restart();

        LoadPreview(_styles[Selection], graphicsDevice);
        SelectionConfirmed = false;
        SyncAllInput();
        IsActive = true;
    }

    public void Close()
    {
        IsActive = false;
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        _previewStyle = null;
        ClearAllCreatorSlots();
    }

#if !ANDROID
    internal void DevOpen(string mode)
    {
        string m = (mode ?? "").ToLowerInvariant();
        if (m.StartsWith("xml"))
        {
            OpenCreator();
            _creatorTab = CreatorTab.AtlasXml;
            if (m.Contains("props")) _creatorSubView = CreatorSubView.Properties;
            if (m.Contains("demo")) DevLoadDemo(fmm: false);
        }
        else if (m.StartsWith("fmm") || m == "addfmm")
        {
            OpenCreator();
            _creatorTab = CreatorTab.Fmm;
            if (m.Contains("props")) _creatorSubView = CreatorSubView.Properties;
            if (m.Contains("demo")) DevLoadDemo(fmm: true);
        }
        else if (m.StartsWith("osk") || m.StartsWith("osu") || m == "addosk")
        {
            OpenCreator();
            _creatorTab = CreatorTab.Osu;
        }
        else if (m == "add" || m == "addxml")
        {
            OpenCreator();
        }
    }

    private void DevLoadDemo(bool fmm)
    {
        var gd = _pixel.GraphicsDevice;
        string root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "DefaultMods", "notestyles");
        if (fmm)
        {
            string dir = Path.Combine(root, "FMM (Default)");
            if (!Directory.Exists(dir)) return;
            TryDevAssign(_fmmNote, Path.Combine(dir, "note.png"), true, gd);
            TryDevAssign(_fmmGood, Path.Combine(dir, "goodnote.png"), true, gd);
            TryDevAssign(_fmmBad, Path.Combine(dir, "badnote.png"), true, gd);
            TryDevAssign(_fmmTrail, Path.Combine(dir, "holdtrail.png"), true, gd);
            TryDevAssign(_fmmEnd, Path.Combine(dir, "holdend.png"), true, gd);
            string miss = Path.Combine(dir, "miss.wav");
            if (File.Exists(miss)) _fmmMissList.Add(new SlotFile { Path = miss, DisplayName = "miss.wav" });
            _skinName = "FMM Demo";
        }
        else
        {
            string dir = Path.Combine(root, "FMM (XML)");
            if (!Directory.Exists(dir)) return;
            foreach (string png in Directory.GetFiles(dir, "*.png"))
            {
                string xml = Path.ChangeExtension(png, ".xml");
                if (File.Exists(xml))
                {
                    TryDevAssign(_xmlMainPng, png, true, gd);
                    TryDevAssign(_xmlMainXml, xml, false, gd);
                    break;
                }
            }
            string miss = Path.Combine(dir, "miss.wav");
            if (File.Exists(miss)) _xmlMissList.Add(new SlotFile { Path = miss, DisplayName = "miss.wav" });
            _skinName = "Atlas Demo";
            RebuildXmlCaches();
        }
        _previewTime = 0.72f;
    }

    private void TryDevAssign(SlotFile slot, string path, bool isImage, GraphicsDevice gd)
    {
        if (File.Exists(path))
            AssignSlot(slot, path, Path.GetFileName(path), isImage, gd);
    }
#endif

    private void LoadPreview(string styleName, GraphicsDevice graphicsDevice)
    {
        _previewStyle = NoteStyle.LoadByName(styleName, graphicsDevice);
    }

    public void Update(KeyboardState kb, KeyboardState prevKb, GraphicsDevice graphicsDevice)
    {
        if (!IsActive) return;

        float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, 0f, 0.2f);
        _frameClock.Restart();
        _cursorBlink += dt;
        _previewTime = (_previewTime + dt) % 4.8f;
        if (_statusTimer > 0f)
            _statusTimer = Math.Max(0f, _statusTimer - dt);

#if ANDROID
        var readyPick = Interlocked.Exchange(ref _pendingPick, null);
        if (readyPick != null)
        {
            _androidPickerBusy = false;
            if (readyPick.Target is PickTarget.XmlMissAudio or PickTarget.FmmMissAudio or PickTarget.OsuMissAudio && readyPick.MultiPaths != null)
                HandlePickedMissAudios(readyPick.Target, readyPick.MultiPaths);
            else if (!string.IsNullOrEmpty(readyPick.Path))
            {
                if (readyPick.Target == PickTarget.Folder || readyPick.Target == PickTarget.OsuFolder)
                    HandlePickedFolder(readyPick.Path, readyPick.DisplayName, graphicsDevice, readyPick.Target == PickTarget.OsuFolder || _creatorTab == CreatorTab.Osu);
                else
                    HandlePickedFile(readyPick.Target, readyPick.Path, readyPick.DisplayName, graphicsDevice);
            }
            SyncAllInput();
            return;
        }

        var readyName = Interlocked.Exchange(ref _pendingAndroidName, null);
        if (readyName != null)
        {
            if (readyName.Length > 0) _skinName = readyName.Trim();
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

        var tap = _touch.Poll(Selection);
        if (tap.Select is int pick && pick >= 0 && pick < _styles.Count && pick != Selection)
        {
            Selection = pick;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
        }

        if (kb.IsKeyDown(Keys.Up) && !prevKb.IsKeyDown(Keys.Up))
        {
            Selection = (Selection - 1 + _styles.Count) % _styles.Count;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
        }
        if (kb.IsKeyDown(Keys.Down) && !prevKb.IsKeyDown(Keys.Down))
        {
            Selection = (Selection + 1) % _styles.Count;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], graphicsDevice);
        }

        if (tap.Confirm ||
            (kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter)) ||
            (kb.IsKeyDown(Keys.Space) && !prevKb.IsKeyDown(Keys.Space)))
        {
            Game1.NoteStyleName = _styles[Selection];
            SelectionConfirmed = true;
            Close();
        }

        if (tap.Cancel || (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)))
            Close();
    }

    private void OpenCreator()
    {
        _creatorOpen = true;
        _creatorSubView = CreatorSubView.Files;
        _editingName = false;
        _activeSlider = null;
        _previewTime = 0f;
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
        TextEntry.Capturing = false;
        TextEntry.Clear();
        ClearAllCreatorSlots();
        SyncAllInput();
    }

    private void UpdateCreator(KeyboardState kb, KeyboardState prevKb, bool justClicked, GraphicsDevice graphicsDevice)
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
                    if (_skinName.Length < 36 && c >= ' ')
                        _skinName += c;
                }
            }
            if (kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back) && _skinName.Length > 0)
                _skinName = _skinName[..^1];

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
                // Fall through so the same click triggers the button the user tapped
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
        if (kb.IsKeyDown(Keys.Tab) && !prevKb.IsKeyDown(Keys.Tab))
        {
            _creatorTab = (CreatorTab)(((int)_creatorTab + 1) % 3);
            return;
        }

        // Continuous slider dragging for skin.json sliders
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
        if (_creatorCreateRect.Contains(_mousePos)) { SubmitCreate(graphicsDevice); return; }
        if (_tabXmlRect.Contains(_mousePos)) { _creatorTab = CreatorTab.AtlasXml; return; }
        if (_tabFmmRect.Contains(_mousePos)) { _creatorTab = CreatorTab.Fmm; return; }
        if (_tabOsuRect.Contains(_mousePos)) { _creatorTab = CreatorTab.Osu; return; }
        if (_subFilesRect.Contains(_mousePos)) { _creatorSubView = CreatorSubView.Files; return; }
        if (_subPropsRect.Contains(_mousePos)) { _creatorSubView = CreatorSubView.Properties; return; }
        if (_zipBtnRect.Contains(_mousePos))
        {
            StartPickFile(_creatorTab == CreatorTab.Osu ? PickTarget.OsuArchive : PickTarget.ZipArchive, graphicsDevice);
            return;
        }
        if (_folderBtnRect.Contains(_mousePos))
        {
            StartPickFolder(graphicsDevice, forOsu: _creatorTab == CreatorTab.Osu);
            return;
        }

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
        string cur = _skinName;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            string? entered = await TextEntry.PromptAsync("Note Style Name", "Name for the new arrows folder:", cur, password: false);
            _androidPickerBusy = false;
            if (entered != null)
                Interlocked.Exchange(ref _pendingAndroidName, entered.Length == 0 ? " " : entered);
        });
    }
#endif

    private void StartPickFile(PickTarget target, GraphicsDevice gd)
    {
        if (target is PickTarget.XmlMissAudio or PickTarget.FmmMissAudio or PickTarget.OsuMissAudio)
        {
            StartPickMissAudios(target);
            return;
        }
        var (filter, title) = FilterForTarget(target);
#if ANDROID
        _androidPickerBusy = true;
        _androidStagingDir ??= Path.Combine(Path.GetTempPath(), "fmp_ns_ui_" + Guid.NewGuid().ToString("N")[..8]);
        string staging = _androidStagingDir;
        SetStatus("Opening file picker...", isError: false, duration: 60f);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var (path, display) = await PlatformPaths.OpenSingleFileToStagingAsync(staging);
            Interlocked.Exchange(ref _pendingPick, new PendingAndroidPick
            {
                Target = target, Path = path, DisplayName = display
            });
        });
#elif !BLAZORGL
        var files = PlatformPaths.PickDesktopFiles(filter, title, allowMultiSelect: false);
        SyncAllInput();
        if (files.Count == 0) return;
        HandlePickedFile(target, files[0], Path.GetFileName(files[0]), gd);
#endif
    }

    private void StartPickMissAudios(PickTarget target)
    {
        var (filter, title) = FilterForTarget(target);
#if ANDROID
        _androidPickerBusy = true;
        SetStatus("Select miss audio file(s)...", isError: false, duration: 60f);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var (stagingDir, filePaths) = await PlatformPaths.OpenMultiFilePickerToStagingAsync();
            if (!string.IsNullOrEmpty(stagingDir))
                _androidStagingDir ??= stagingDir;
            Interlocked.Exchange(ref _pendingPick, new PendingAndroidPick
            {
                Target = target, MultiPaths = filePaths
            });
        });
#elif !BLAZORGL
        var files = PlatformPaths.PickDesktopFiles(filter, title + " (select 1 or more)", allowMultiSelect: true);
        SyncAllInput();
        if (files.Count > 0)
            HandlePickedMissAudios(target, files);
#endif
    }

    private void HandlePickedMissAudios(PickTarget target, IReadOnlyList<string> paths)
    {
        var list = target switch
        {
            PickTarget.XmlMissAudio => _xmlMissList,
            PickTarget.OsuMissAudio => _osuMissList,
            _ => _fmmMissList
        };
        int added = 0;
        foreach (string path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
            string ext = Path.GetExtension(path);
            if (!string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string name = Path.GetFileName(path);
            if (list.Exists(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
                continue;
            list.Add(new SlotFile { Path = path, DisplayName = name });
            added++;
        }
        if (added == 0)
            SetStatus("Please select .ogg, .wav, or .mp3 audio files.", isError: true, duration: 4.0f);
        else
            SetStatus($"Added {added} miss sound(s) (total: {list.Count})", isError: false, duration: 3.0f);
    }

    private void StartPickFolder(GraphicsDevice gd, bool forOsu = false)
    {
#if ANDROID
        _androidPickerBusy = true;
        SetStatus("Opening folder picker...", isError: false, duration: 60f);
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            var (stagingDir, folderName) = await PlatformPaths.OpenDirectoryPickerToStagingAsync();
            Interlocked.Exchange(ref _pendingPick, new PendingAndroidPick
            {
                Target = forOsu ? PickTarget.OsuFolder : PickTarget.Folder, Path = stagingDir, DisplayName = folderName
            });
        });
#elif !BLAZORGL
        string? dir = PlatformPaths.PickDesktopFolder(forOsu
            ? "Select osu!mania Skin Folder"
            : "Select Note Style Folder (FMM or Codename Atlas)");
        SyncAllInput();
        if (!string.IsNullOrEmpty(dir))
            HandlePickedFolder(dir, Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)), gd, forOsu);
#endif
    }

    private void HandlePickedFolder(string folderPath, string displayName, GraphicsDevice gd, bool forOsu = false)
    {
        try
        {
            if (forOsu || Osu.OsuManiaSkin.IsSkinFolder(folderPath))
            {
                LoadOsuPreviewFromPath(folderPath, displayName, gd);
                return;
            }
            string? preferred = !string.IsNullOrWhiteSpace(_skinName)
                ? _skinName
                : (!string.IsNullOrWhiteSpace(displayName) ? displayName : null);
            var res = NoteStyleImporter.ImportFromFolder(folderPath, gd, preferred);
            ApplyFinishedImport(res, gd);
        }
        finally
        {
#if ANDROID
            try { if (Directory.Exists(folderPath)) Directory.Delete(folderPath, true); } catch { }
#endif
        }
    }

    private static (string Filter, string Title) FilterForTarget(PickTarget target) => target switch
    {
        PickTarget.OsuArchive => ("osu! Skin (*.osk;*.zip;*.rar)\0*.OSK;*.osk;*.ZIP;*.zip;*.RAR;*.rar\0All Files (*.*)\0*.*\0\0", "Select osu!mania Skin (.osk / .zip)"),
        PickTarget.ZipArchive => ("Skin Archive (*.zip;*.rar;*.osk)\0*.ZIP;*.zip;*.RAR;*.rar;*.OSK;*.osk\0All Files (*.*)\0*.*\0\0", "Select Note Style Archive (.zip / .rar / .osk)"),
        PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml =>
            ("Sparrow XML (*.xml)\0*.XML;*.xml\0All Files (*.*)\0*.*\0\0", "Select Sparrow Atlas XML (.xml)"),
        PickTarget.XmlMissAudio or PickTarget.FmmMissAudio or PickTarget.OsuMissAudio =>
            ("Audio (*.ogg;*.wav;*.mp3)\0*.OGG;*.ogg;*.WAV;*.wav;*.MP3;*.mp3\0All Files (*.*)\0*.*\0\0", "Select Miss Sound"),
        _ => ("PNG Image (*.png)\0*.PNG;*.png\0All Files (*.*)\0*.*\0\0", "Select Arrow PNG Image")
    };

    private void LoadOsuPreviewFromPath(string pathOrFolder, string displayName, GraphicsDevice gd)
    {
        var prep = NoteStyleImporter.PrepareOsuPreview(pathOrFolder, gd);
        if (!prep.Success || string.IsNullOrEmpty(prep.StagingDir) || prep.PreviewStyle == null)
        {
            SetStatus(prep.Error, isError: true, duration: 4.5f);
            return;
        }

        ClearOsuCreatorSlot();
        _osuStagingDir = prep.StagingDir;
        _osuPreviewStyle = prep.PreviewStyle;
        _osuSourceDisplay = string.IsNullOrWhiteSpace(displayName) ? Path.GetFileName(pathOrFolder) : displayName;
        _osuInfoLine = prep.InfoLine;
        _creatorTab = CreatorTab.Osu;
        if (string.IsNullOrWhiteSpace(_skinName))
            _skinName = prep.SuggestedName;
        SetStatus($"Loaded osu! skin preview: {_osuSourceDisplay}", isError: false, duration: 3.0f);
    }

    private void HandlePickedFile(PickTarget target, string path, string displayName, GraphicsDevice gd)
    {
        if (target == PickTarget.OsuArchive)
        {
            LoadOsuPreviewFromPath(path, displayName, gd);
            return;
        }
        if (target == PickTarget.ZipArchive)
        {
            if (Osu.OsuLibrary.IsSkinArchive(displayName) || Osu.OsuLibrary.IsSkinArchive(path))
            {
                LoadOsuPreviewFromPath(path, displayName, gd);
                return;
            }
            var res = NoteStyleImporter.ImportFromFiles(new[] { path }, gd);
            ApplyFinishedImport(res, gd);
            return;
        }

        string ext = Path.GetExtension(displayName);
        if (target is PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml)
        {
            if (!string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .xml file.", isError: true, duration: 4.0f);
                return;
            }
        }
        else if (target is PickTarget.XmlMissAudio or PickTarget.FmmMissAudio or PickTarget.OsuMissAudio)
        {
            if (!string.Equals(ext, ".ogg", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".wav", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".mp3", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select an .ogg, .wav, or .mp3 audio file.", isError: true, duration: 4.0f);
                return;
            }
        }
        else
        {
            if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .png image.", isError: true, duration: 4.0f);
                return;
            }
        }

        SlotFile slot = SlotFor(target);
        AssignSlot(slot, path, displayName, isImage: target is not (PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml or PickTarget.XmlMissAudio or PickTarget.FmmMissAudio), gd);

        // Desktop convenience: auto-pair sibling .xml / .png if the paired slot is still empty.
        AutoPairDesktopSibling(target, path, gd);

        // Suggest a sensible skin name if still blank
        if (string.IsNullOrWhiteSpace(_skinName))
        {
            string stem = Path.GetFileNameWithoutExtension(displayName);
            if (!string.IsNullOrWhiteSpace(stem) &&
                !string.Equals(stem, "note", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(stem, "notes", StringComparison.OrdinalIgnoreCase))
            {
                _skinName = stem;
            }
        }
        RebuildXmlCaches();
        SetStatus($"Loaded {displayName}", isError: false, duration: 2.5f);
    }

    private void RebuildXmlCaches()
    {
        _xmlMainCache = BuildAtlasCache(_xmlMainPng, _xmlMainXml);
        _xmlNegCache = BuildAtlasCache(_xmlNegPng, _xmlNegXml);
        _xmlPosCache = BuildAtlasCache(_xmlPosPng, _xmlPosXml);
    }

    private static AtlasSlotCache? BuildAtlasCache(SlotFile png, SlotFile xml)
    {
        if (png.Preview == null || png.Preview.IsDisposed || !xml.HasFile) return null;
        var cache = new AtlasSlotCache();
        try
        {
            var atlas = new TextureAtlas(png.Preview, File.ReadAllText(xml.Path!));
            var allNames = atlas.GetAllFrameNames();
            cache.FrameCount = allNames.Count;
            string[] dirs = { "left", "down", "up", "right" };
            string[] dirsUp = { "LEFT", "DOWN", "UP", "RIGHT" };
            string[] dirsCap = { "Left", "Down", "Up", "Right" };
            string[] colors = { "purple", "blue", "green", "red" };
            for (int lane = 0; lane < 4; lane++)
            {
                AtlasFrame? note =
                    atlas.GetFirstFrame(colors[lane] + "0") ??
                    atlas.GetFirstFrame(colors[lane]) ??
                    atlas.GetFirstFrame(dirs[lane] + " note") ??
                    atlas.GetFirstFrame("arrow" + dirsUp[lane]) ??
                    atlas.GetFirstFrame("arrow" + dirsCap[lane]) ??
                    atlas.GetFirstFrame(dirs[lane] + "0") ??
                    atlas.GetFirstFrame(dirs[lane]);
                if (note == null)
                {
                    foreach (string fn in allNames)
                    {
                        if (fn.Contains(colors[lane], StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("hold", StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("end", StringComparison.OrdinalIgnoreCase))
                        {
                            note = atlas.GetFirstFrame(fn);
                            break;
                        }
                    }
                }
                if (note == null)
                {
                    foreach (string fn in allNames)
                    {
                        if (fn.Contains(dirs[lane], StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("hold", StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("end", StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("confirm", StringComparison.OrdinalIgnoreCase) &&
                            !fn.Contains("press", StringComparison.OrdinalIgnoreCase))
                        {
                            note = atlas.GetFirstFrame(fn);
                            break;
                        }
                    }
                }
                AtlasFrame? strum =
                    atlas.GetFirstFrame("arrow" + dirsUp[lane]) ??
                    atlas.GetFirstFrame("arrow" + dirsCap[lane]) ??
                    atlas.GetFirstFrame(dirs[lane] + " static") ??
                    atlas.GetFirstFrame(dirs[lane] + "0") ??
                    note;
                cache.NoteFrames[lane] = note;
                cache.StrumFrames[lane] = strum;
                cache.PressFrames[lane] = atlas.GetFirstFrame(dirs[lane] + " press") ?? atlas.GetFirstFrame(dirsCap[lane] + "Press") ?? strum;
                cache.ConfirmFrames[lane] = atlas.GetFirstFrame(dirs[lane] + " confirm") ?? atlas.GetFirstFrame(dirsCap[lane] + "Confirm") ?? note;
                cache.HoldPieceFrames[lane] = atlas.GetFirstFrame(colors[lane] + " hold piece") ?? atlas.GetFirstFrame(colors[lane] + " hold");
                cache.HoldEndFrames[lane] = atlas.GetFirstFrame(colors[lane] + " hold end") ?? atlas.GetFirstFrame(colors[lane] + " end hold");
            }

            // Fill missing lanes for partial / single-sprite variant atlases (e.g. BulletNote0000 / AxeNote0000)
            AtlasFrame? firstNote = null;
            for (int l = 0; l < 4; l++)
                firstNote ??= cache.NoteFrames[l];
            if (firstNote == null)
            {
                foreach (string fn in allNames)
                {
                    if (!fn.Contains("hold", StringComparison.OrdinalIgnoreCase) &&
                        !fn.Contains("end", StringComparison.OrdinalIgnoreCase))
                    {
                        firstNote = atlas.GetFirstFrame(fn);
                        if (firstNote != null) break;
                    }
                }
                if (firstNote == null && allNames.Count > 0)
                    firstNote = atlas.GetFirstFrame(allNames[0]);
            }
            if (firstNote != null)
            {
                for (int l = 0; l < 4; l++)
                    cache.NoteFrames[l] ??= firstNote;
            }
        }
        catch (Exception ex)
        {
            cache.Error = ex.Message;
        }
        return cache;
    }

    private void AutoPairDesktopSibling(PickTarget target, string path, GraphicsDevice gd)
    {
        PickTarget? mateTarget = target switch
        {
            PickTarget.XmlMainPng => PickTarget.XmlMainXml,
            PickTarget.XmlMainXml => PickTarget.XmlMainPng,
            PickTarget.XmlNegPng => PickTarget.XmlNegXml,
            PickTarget.XmlNegXml => PickTarget.XmlNegPng,
            PickTarget.XmlPosPng => PickTarget.XmlPosXml,
            PickTarget.XmlPosXml => PickTarget.XmlPosPng,
            _ => null
        };
        if (mateTarget == null) return;

        SlotFile mate = SlotFor(mateTarget.Value);
        if (mate.HasFile) return;

        bool wantXml = mateTarget.Value is PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml;
        string sibling = Path.ChangeExtension(path, wantXml ? ".xml" : ".png");
        if (File.Exists(sibling))
            AssignSlot(mate, sibling, Path.GetFileName(sibling), isImage: !wantXml, gd);
    }

    private SlotFile SlotFor(PickTarget t) => t switch
    {
        PickTarget.XmlMainPng => _xmlMainPng,
        PickTarget.XmlMainXml => _xmlMainXml,
        PickTarget.XmlNegPng => _xmlNegPng,
        PickTarget.XmlNegXml => _xmlNegXml,
        PickTarget.XmlPosPng => _xmlPosPng,
        PickTarget.XmlPosXml => _xmlPosXml,
        PickTarget.FmmNotePng => _fmmNote,
        PickTarget.FmmGoodPng => _fmmGood,
        PickTarget.FmmBadPng => _fmmBad,
        PickTarget.FmmHoldTrailPng => _fmmTrail,
        PickTarget.FmmHoldEndPng => _fmmEnd,
        _ => _fmmNote
    };

    private void AssignSlot(SlotFile slot, string path, string displayName, bool isImage, GraphicsDevice gd)
    {
        slot.DisposePreview();
        slot.Path = path;
        slot.DisplayName = displayName;
        if (isImage)
        {
            try
            {
                using var fs = File.OpenRead(path);
                slot.Preview = Texture2D.FromStream(gd, fs);
            }
            catch
            {
                slot.Preview = null;
            }
        }
    }

    private void SubmitCreate(GraphicsDevice gd)
    {
        NoteStyleImporter.ImportResult res;
        if (_creatorTab == CreatorTab.AtlasXml)
        {
            var slots = new NoteStyleImporter.AtlasSlots
            {
                SkinName = _skinName,
                MainPng = _xmlMainPng.Path,
                MainXml = _xmlMainXml.Path,
                NegativePng = _xmlNegPng.Path,
                NegativeXml = _xmlNegXml.Path,
                PositivePng = _xmlPosPng.Path,
                PositiveXml = _xmlPosXml.Path,
                Options = _xmlOpts,
            };
            foreach (var sf in _xmlMissList)
                if (sf.HasFile) slots.MissSounds.Add(sf.Path!);
            res = NoteStyleImporter.CreateAtlasFromSlots(slots, gd);
        }
        else if (_creatorTab == CreatorTab.Osu)
        {
            var missPaths = new List<string>();
            foreach (var sf in _osuMissList)
                if (sf.HasFile) missPaths.Add(sf.Path!);
            res = NoteStyleImporter.CreateOsuFromStaging(_osuStagingDir ?? "", _skinName, missPaths, gd);
        }
        else
        {
            var slots = new NoteStyleImporter.FmmSlots
            {
                SkinName = _skinName,
                NotePng = _fmmNote.Path,
                GoodNotePng = _fmmGood.Path,
                BadNotePng = _fmmBad.Path,
                HoldTrailPng = _fmmTrail.Path,
                HoldEndPng = _fmmEnd.Path,
                Options = _fmmOpts,
            };
            foreach (var sf in _fmmMissList)
                if (sf.HasFile) slots.MissSounds.Add(sf.Path!);
            res = NoteStyleImporter.CreateFmmFromSlots(slots, gd);
        }

        ApplyFinishedImport(res, gd);
    }

    private void ApplyFinishedImport(NoteStyleImporter.ImportResult res, GraphicsDevice gd)
    {
        if (!res.Success || string.IsNullOrEmpty(res.StyleName))
        {
            SetStatus(res.Message, isError: true, duration: 5.0f);
            return;
        }

        CloseCreator();
        _styles = NoteStyle.GetAvailableStyles();
        int idx = _styles.IndexOf(res.StyleName);
        if (idx >= 0)
        {
            Selection = idx;
            EnsureSelectionVisible();
            LoadPreview(_styles[Selection], gd);
        }
        SetStatus(res.Message, isError: false, duration: 4.5f);
    }

    private void ClearAllCreatorSlots()
    {
        _xmlMainPng.Clear(); _xmlMainXml.Clear();
        _xmlNegPng.Clear(); _xmlNegXml.Clear();
        _xmlPosPng.Clear(); _xmlPosXml.Clear();
        _xmlMissList.Clear();
        _xmlMainCache = null; _xmlNegCache = null; _xmlPosCache = null;
        _xmlOpts = NoteStyleImporter.SkinOptions.DefaultForAtlas();
        _fmmNote.Clear(); _fmmGood.Clear(); _fmmBad.Clear();
        _fmmTrail.Clear(); _fmmEnd.Clear();
        _fmmMissList.Clear();
        _fmmOpts = NoteStyleImporter.SkinOptions.DefaultForFmm();
        ClearOsuCreatorSlot();
        _osuMissList.Clear();
        _skinName = "";
#if ANDROID
        if (!string.IsNullOrEmpty(_androidStagingDir))
        {
            try { if (Directory.Exists(_androidStagingDir)) Directory.Delete(_androidStagingDir, true); } catch { }
            _androidStagingDir = null;
        }
#endif
    }

    private void ClearOsuCreatorSlot()
    {
        _osuPreviewStyle = null;
        _osuSourceDisplay = "";
        _osuInfoLine = "";
        if (!string.IsNullOrEmpty(_osuStagingDir))
        {
            try { if (Directory.Exists(_osuStagingDir)) Directory.Delete(_osuStagingDir, true); } catch { }
            _osuStagingDir = null;
        }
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

        DrawRect(spriteBatch, 0, 0, sw, sh, Color.Black * 0.92f);

        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        _touch.BeginRows();
        Color accent = new Color(0xFF, 0x44, 0x88);
        DrawRect(spriteBatch, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(spriteBatch, 0, hh - 2, sw, 2, accent * 0.7f);
        DrawRect(spriteBatch, 0, 0, 4, hh, accent);

        DrawText(spriteBatch, "ARROWS", new Vector2(20 * u, 6 * u), accent,
            Math.Clamp((int)(sh * 0.055f), 32, 64), 1.3f);

        _touch.DrawHeaderButtons(spriteBatch, _pixel, _font, _fontRenderer, sw, sh, accent);

        // ── Left panel: skin list + Add button ───────────────────────────────
        float listX = 16f * u;
        float listW = sw * 0.38f;
        float listY = hh + 10f * u;
        float itemH = 38f * u;

        DrawText(spriteBatch, "SKINS", new Vector2(listX + 8, listY), accent * 0.6f,
            Math.Clamp((int)(sh * 0.028f), 16, 28), 0.65f);
        listY += 22f * u;

        int footerReserve = Math.Clamp((int)(34 * u), 28, 48);
        int addBtnH = Math.Clamp((int)(42 * u), 36, 54);
        int addBtnY = sh - footerReserve - addBtnH - (int)(6 * u);
        _addBtnRect = new Rectangle((int)listX, addBtnY, (int)listW, addBtnH);

        float maxListHeight = Math.Max(itemH, addBtnY - 10f * u - listY);
        _visibleRows = Math.Max(1, (int)(maxListHeight / itemH));
        _scrollOffset = Math.Clamp(_scrollOffset, 0, Math.Max(0, _styles.Count - _visibleRows));
        int drawEnd = Math.Min(_styles.Count, _scrollOffset + _visibleRows);

        for (int i = _scrollOffset; i < drawEnd; i++)
        {
            float iy = listY + (i - _scrollOffset) * itemH;
            bool sel = i == Selection;
            bool cur = _styles[i] == Game1.NoteStyleName;

            _touch.AddRow(i, new Rectangle((int)listX, (int)(iy - 2), (int)listW, (int)(itemH - 2)));
            if (sel)
            {
                DrawRect(spriteBatch, (int)listX, (int)(iy - 2), (int)listW, (int)(itemH - 2), accent * 0.18f);
                DrawRect(spriteBatch, (int)listX, (int)(iy - 2), 3, (int)(itemH - 2), accent);
            }

            Color textColor = sel ? Color.White : (cur ? new Color(0xFF, 0xCC, 0x44) : Color.White * 0.6f);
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
            DrawRect(spriteBatch, sbX, thumbY, 4, thumbH, accent * 0.7f);
        }

        DrawButton(spriteBatch, _addBtnRect, "+ ADD ARROWS (FMM / XML)", _hoverAddBtn, accent, u);

        // ── Right panel: info + preview ──────────────────────────────────────
        float previewX = sw * 0.42f;
        float previewW = sw - previewX - 16f;
        float previewCx = previewX + previewW / 2f;

        DrawText(spriteBatch, "PREVIEW", new Vector2(previewX + 8, hh + 10f * u), accent * 0.6f,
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
        int descSize = (int)(infoSize * 0.85f);
        foreach (var (text, dim) in DescribeStyle(style))
        {
            DrawText(spriteBatch, text, new Vector2(previewX + 8, infoY),
                dim ? infoColor * 0.6f : infoColor, dim ? descSize : infoSize, dim ? 0.65f : 0.7f);
            infoY += dim ? 20f : 24f;
        }

        float laneW = NoteRenderer.LANE_WIDTH * 0.85f;
        float totalW = laneW * 4f;
        float startRX = previewCx - totalW / 2f + 40f;
        float firstRowY = Math.Max(infoY + 60f, sh * 0.40f);
        float rowGap = Math.Min(laneW, (sh - 40f - firstRowY) / 3.5f);

        float refH = style?.GetNoteFrame(0, 0) is AtlasFrame rf ? Math.Max(1f, rf.FrameH) * style.NoteScale : 100f;
        float fit = Math.Min(0.85f, rowGap * 0.95f / Math.Max(1f, refH));

        string[] rowNames = { "STRUMS", "NORMAL", "NEGATIVE (X)", "POSITIVE (O)" };
        int rowLabelSize = Math.Clamp((int)(sh * 0.024f), 12, 22);
        for (int row = 0; row < 4; row++)
        {
            float rowY = firstRowY + row * rowGap;
            Vector2 labelSz = MeasureText(rowNames[row], rowLabelSize, 0.6f);
            DrawText(spriteBatch, rowNames[row],
                new Vector2(startRX - 14f - labelSz.X, rowY - labelSz.Y / 2f),
                Color.White * 0.45f, rowLabelSize, 0.6f);

            for (int lane = 0; lane < 4; lane++)
            {
                float cx = startRX + lane * laneW + laneW / 2f;
                if (row == 0) DrawPreviewStrum(spriteBatch, style, lane, cx, rowY, fit);
                else DrawPreviewNote(spriteBatch, style, lane, row - 1, cx, rowY, fit);
            }
        }

        string hint = PickerTouch.HintText + (PointerInput.IsTouch ? "" : "   |   I: add");
        int hintSize = Math.Clamp((int)(sh * 0.023f), 12, 22);
        Vector2 hintMeasure = MeasureText(hint, hintSize, 0.55f);
        DrawText(spriteBatch, hint, new Vector2(sw / 2f - hintMeasure.X / 2f, sh - hintMeasure.Y - 8 * u),
            Color.White * 0.4f, hintSize, 0.55f);
    }

    // ── 2-Section Skin Creator UI ────────────────────────────────────────────

    private static int Sc(float base720, float u, int minPx = 8)
        => Math.Max(minPx, (int)MathF.Round(base720 * u));

    private void DrawCreator(SpriteBatch sb, int sw, int sh)
    {
        _creatorHits.Clear();
        _creatorSliders.Clear();
        float u = PickerTouch.Scale(sh);
        int hh = PickerTouch.HeaderHeight(sh);
        Color pink = new Color(0xFF, 0x44, 0x88);
        Color cyan = new Color(0x44, 0xCC, 0xFF);
        Color green = new Color(0x44, 0xEE, 0x88);
        Color amber = new Color(0xFF, 0xBB, 0x44);
        Color osuOrange = new Color(0xFF, 0x88, 0x44);
        Color activeTabColor = _creatorTab switch
        {
            CreatorTab.AtlasXml => cyan,
            CreatorTab.Fmm => pink,
            _ => osuOrange
        };

        // Opaque dark canvas so underlying menu letters do not bleed through
        DrawRect(sb, 0, 0, sw, sh, new Color(10, 10, 18));

        // Header bar (title + BACK + CREATE)
        DrawRect(sb, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(sb, 0, hh - 2, sw, 2, activeTabColor * 0.7f);
        DrawRect(sb, 0, 0, 4, hh, activeTabColor);
        DrawText(sb, "ADD ARROWS", new Vector2(20 * u, 6 * u), activeTabColor,
            Math.Clamp((int)(sh * 0.052f), 28, Sc(56, u)), 1.2f);

        int bh = (int)(hh * 0.72f);
        int bw = (int)(bh * 2.8f);
        int bgap = Math.Max(8, bh / 3);
        int by = (hh - bh) / 2;
        bool readyToCreate = _creatorTab switch
        {
            CreatorTab.AtlasXml => _xmlMainPng.HasFile && _xmlMainXml.HasFile,
            CreatorTab.Fmm => _fmmNote.HasFile,
            _ => _osuPreviewStyle != null && !string.IsNullOrEmpty(_osuStagingDir)
        };
        _creatorCreateRect = new Rectangle(sw - bgap - bw, by, bw, bh);
        _creatorBackRect = new Rectangle(_creatorCreateRect.X - bgap - bw, by, bw, bh);
        DrawButton(sb, _creatorBackRect, "BACK", _creatorBackRect.Contains(_mousePos), Color.White * 0.45f, u);
        DrawButton(sb, _creatorCreateRect, "CREATE", _creatorCreateRect.Contains(_mousePos),
            readyToCreate ? green : green * 0.45f, u);

        int pad = Math.Clamp(Sc(16, u), 12, Sc(28, u));
        int rawW = sw - pad * 2;
        int contentW = Math.Min(rawW, Sc(1340, u));
        int layoutX = pad + (rawW - contentW) / 2;
        int y = hh + Math.Clamp(Sc(8, u), 6, Sc(14, u));
        int rowGap = Math.Clamp(Sc(8, u), 6, Sc(12, u));

        // Row 1: 3 Mode Tabs (Codename XML | Funky Maker FMM | osu!mania .osk)
        int tabH = Math.Clamp(Sc(36, u), 32, Sc(44, u));
        int tabW = (contentW - rowGap * 2) / 3;
        _tabXmlRect = new Rectangle(layoutX, y, tabW, tabH);
        _tabFmmRect = new Rectangle(layoutX + tabW + rowGap, y, tabW, tabH);
        _tabOsuRect = new Rectangle(_tabFmmRect.Right + rowGap, y, contentW - tabW * 2 - rowGap * 2, tabH);
        DrawTabButton(sb, _tabXmlRect, "1. CODENAME (ATLAS XML)", _creatorTab == CreatorTab.AtlasXml, cyan, u);
        DrawTabButton(sb, _tabFmmRect, "2. FUNKY MAKER (FMM)", _creatorTab == CreatorTab.Fmm, pink, u);
        DrawTabButton(sb, _tabOsuRect, "3. OSU!MANIA (.OSK)", _creatorTab == CreatorTab.Osu, osuOrange, u);
        y += tabH + rowGap;

        // Row 2: Skin Name + .ZIP/.RAR + FOLDER quick import
        int nameH = Math.Clamp(Sc(35, u), 31, Sc(42, u));
        int quickW = Math.Clamp((int)(contentW * 0.145f), Sc(126, u), Sc(185, u));
        int folderW = Math.Clamp((int)(contentW * 0.135f), Sc(116, u), Sc(170, u));
        _nameBoxRect = new Rectangle(layoutX, y, contentW - quickW - folderW - rowGap * 2, nameH);
        _zipBtnRect = new Rectangle(_nameBoxRect.Right + rowGap, y, quickW, nameH);
        _folderBtnRect = new Rectangle(_zipBtnRect.Right + rowGap, y, folderW, nameH);

        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Y, _nameBoxRect.Width, _nameBoxRect.Height, new Color(20, 22, 36));
        DrawRect(sb, _nameBoxRect.X, _nameBoxRect.Bottom - 2, _nameBoxRect.Width, 2,
            _editingName ? activeTabColor : Color.White * 0.35f);
        int nf = Math.Clamp((int)(sh * 0.024f), 14, Sc(22, u));
        string caret = _editingName && ((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "";
        string shownName = string.IsNullOrEmpty(_skinName) && !_editingName
            ? "Skin Name (tap/click to rename)"
            : $"Name: {_skinName}{caret}";
        Color nameCol = string.IsNullOrEmpty(_skinName) && !_editingName ? Color.White * 0.45f : Color.White;
        DrawText(sb, shownName, new Vector2(_nameBoxRect.X + 12 * u, _nameBoxRect.Y + (nameH - nf) * 0.45f), nameCol, nf, 0.65f);

        DrawButton(sb, _zipBtnRect, ".ZIP / .RAR", _zipBtnRect.Contains(_mousePos), amber, u);
        DrawButton(sb, _folderBtnRect, "FOLDER", _folderBtnRect.Contains(_mousePos), cyan * 0.85f, u);
        y += nameH + rowGap;

        // Row 3: Left Pane (Files / Properties) + Right Pane (Tight In-Game Falling Notes Preview)
        int footerH = Math.Clamp(Sc(24, u), 20, Sc(32, u));
        int bodyBottom = sh - footerH - Math.Max(4, Sc(4, u));
        int bodyH = Math.Max(180, bodyBottom - y);
        int paneGap = Math.Clamp(Sc(12, u), 10, Sc(16, u));
        int rightW = Math.Clamp((int)(contentW * 0.255f), Sc(240, u), Sc(320, u));
        int leftW = contentW - rightW - paneGap;

        // Left Pane Sub-Tabs: [FILES] | [PROPERTIES]
        int subH = Math.Clamp(Sc(32, u), 28, Sc(38, u));
        int subGap = Math.Clamp(Sc(8, u), 6, Sc(10, u));
        int subW = (leftW - subGap) / 2;
        _subFilesRect = new Rectangle(layoutX, y, subW, subH);
        _subPropsRect = new Rectangle(layoutX + subW + subGap, y, leftW - subW - subGap, subH);
        DrawTabButton(sb, _subFilesRect, "FILES", _creatorSubView == CreatorSubView.Files, activeTabColor, u);
        DrawTabButton(sb, _subPropsRect, "PROPERTIES", _creatorSubView == CreatorSubView.Properties, amber, u);

        int leftBodyY = y + subH + subGap;
        int leftBodyH = Math.Max(140, bodyH - subH - subGap);

        if (_creatorSubView == CreatorSubView.Properties)
        {
            if (_creatorTab == CreatorTab.Osu)
                DrawOsuPropertiesInfo(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, osuOrange);
            else
                DrawSkinPropertiesSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, activeTabColor);
        }
        else
        {
            if (_creatorTab == CreatorTab.AtlasXml)
                DrawAtlasXmlSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, cyan);
            else if (_creatorTab == CreatorTab.Fmm)
                DrawFmmSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, pink);
            else
                DrawOsuSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, osuOrange);
        }

        DrawCreatorPreviewPane(sb, new Rectangle(layoutX + leftW + paneGap, y, rightW, bodyH), activeTabColor, readyToCreate, u, sh);

        // Status / footer bar
        if (_statusTimer > 0f && !string.IsNullOrEmpty(_statusMessage))
        {
            Color stColor = _statusIsError ? new Color(0xFF, 0x55, 0x66) : green;
            int sf = Math.Clamp((int)(sh * 0.021f), 12, Sc(20, u));
            Vector2 ssz = MeasureText(_statusMessage, sf, 0.58f);
            DrawText(sb, _statusMessage, new Vector2((sw - ssz.X) / 2f, sh - ssz.Y - 4 * u), stColor, sf, 0.58f);
        }
        else
        {
            string cHint = _creatorSubView == CreatorSubView.Properties
                ? (_creatorTab == CreatorTab.Osu
                    ? "osu!mania skins auto-scale 4K lanes from skin.ini (no skin.json needed)."
                    : "Adjust sizes, opacity, shadow, lane colors, and Bad/Good note colors with live preview.")
                : _creatorTab switch
                {
                    CreatorTab.AtlasXml => "Slot 1 (PNG+XML) required. Damage (X) & Good (O) slots support multi-lane or single-sprite XMLs.",
                    CreatorTab.Fmm => "note.png required (auto-rotated). Optional holds, Bad/Good PNGs, and multiple Miss SFX.",
                    _ => "Select a .osk archive (or osu!mania skin folder). Optional custom Miss SFX can also be added."
                };
            int hf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
            Vector2 hsz = MeasureText(cHint, hf, 0.54f);
            DrawText(sb, cHint, new Vector2((sw - hsz.X) / 2f, sh - hsz.Y - 4 * u), Color.White * 0.45f, hf, 0.54f);
        }
    }

    private void DrawOsuSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int colW = (w - gap) / 2;
        int rw = w - colW - gap;
        int rowH = Math.Min(Sc(220, u), Math.Max(120, h));

        var card = new Rectangle(x, y, colW, rowH);
        DrawBoxOutline(sb, card, new Color(18, 20, 32), accent * 0.55f);

        int pad = Math.Clamp(Sc(12, u), 8, Sc(16, u));
        int titleF = Math.Clamp((int)(sh * 0.025f), 14, Sc(21, u));
        int subF = Math.Clamp((int)(sh * 0.019f), 12, Sc(16, u));
        int btnH = Math.Clamp((int)(rowH * 0.22f), 30, Sc(40, u));

        bool hasOsu = _osuPreviewStyle != null && !string.IsNullOrEmpty(_osuStagingDir);
        Color green = new Color(0x44, 0xEE, 0x88);

        DrawText(sb, "osu!mania Skin (.osk)", new Vector2(card.X + pad, card.Y + pad), Color.White, titleF, 0.62f);
        DrawBadgeRight(sb, card.Right - pad, card.Y + pad + 1, "REQ",
            hasOsu ? green : new Color(0xFF, 0xBB, 0x44), Math.Max(11, subF - 1));

        string srcLine = hasOsu
            ? $"Loaded: {ShortName(_osuSourceDisplay, 26)}"
            : "Source: not selected (.osk / .zip / folder)";
        string infoLine = hasOsu
            ? _osuInfoLine
            : "Supports skin.ini [Mania] 4K, @2x & hold trails";

        int infoY = card.Y + pad + titleF + Sc(10, u);
        DrawText(sb, srcLine, new Vector2(card.X + pad, infoY),
            hasOsu ? green * 0.92f : Color.White * 0.6f, subF, 0.52f);
        DrawText(sb, infoLine, new Vector2(card.X + pad, infoY + subF + 6),
            Color.White * (hasOsu ? 0.72f : 0.45f), subF, 0.50f);

        // Mini 4-lane note thumbnail preview inside the card
        int thumbRowY = infoY + subF * 2 + Sc(16, u);
        int thumbRowH = Math.Max(0, card.Bottom - pad - btnH - Sc(10, u) - thumbRowY);
        if (hasOsu && _osuPreviewStyle != null && thumbRowH >= 28)
        {
            int sq = Math.Min(thumbRowH, Sc(48, u));
            for (int lane = 0; lane < 4; lane++)
            {
                var box = new Rectangle(card.X + pad + lane * (sq + Sc(8, u)), thumbRowY, sq, sq);
                DrawBoxOutline(sb, box, Color.Black * 0.45f, accent * 0.35f);
                if (_osuPreviewStyle.GetNoteFrame(lane, 0) is AtlasFrame nf)
                    DrawAtlasFrameFit(sb, nf, box.Center.X, box.Center.Y, sq - 6, Color.White);
            }
        }

        int btnY = card.Bottom - pad - btnH;
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int clearW = hasOsu ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int availW = card.Width - pad * 2 - (clearW > 0 ? clearW + btnGap : 0);
        int pickW = Math.Max(80, (availW - btnGap) / 2);

        if (clearW > 0)
        {
            var clearRect = new Rectangle(card.Right - pad - clearW, btnY, clearW, btnH);
            DrawButton(sb, clearRect, "X", clearRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
            _creatorHits.Add(new HitBox { Rect = clearRect, OnActivate = ClearOsuCreatorSlot });
        }

        var oskRect = new Rectangle(card.X + pad, btnY, pickW, btnH);
        var dirRect = new Rectangle(oskRect.Right + btnGap, btnY, availW - pickW - btnGap, btnH);
        DrawButton(sb, oskRect, hasOsu ? "CHANGE .OSK" : "PICK .OSK", oskRect.Contains(_mousePos), hasOsu ? green : accent, u);
        DrawButton(sb, dirRect, "PICK FOLDER", dirRect.Contains(_mousePos), accent * 0.85f, u);
        _creatorHits.Add(new HitBox { Rect = oskRect, OnActivate = () => StartPickFile(PickTarget.OsuArchive, _pixel.GraphicsDevice) });
        _creatorHits.Add(new HitBox { Rect = dirRect, OnActivate = () => StartPickFolder(_pixel.GraphicsDevice, forOsu: true) });

        DrawFmmMissCard(sb, new Rectangle(x + colW + gap, y, rw, rowH),
            _osuMissList, PickTarget.OsuMissAudio, accent, u, sh);
    }

    private void DrawOsuPropertiesInfo(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        var box = new Rectangle(x, y, w, Math.Min(Sc(200, u), h));
        DrawBoxOutline(sb, box, new Color(18, 20, 32), accent * 0.45f);
        int pad = Math.Clamp(Sc(14, u), 10, Sc(18, u));
        int titleF = Math.Clamp((int)(sh * 0.025f), 14, Sc(22, u));
        int subF = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        DrawText(sb, "OSU!MANIA SKIN PROPERTIES", new Vector2(box.X + pad, box.Y + pad), accent, titleF, 0.62f);
        DrawText(sb, "osu!mania skins are configured by skin.ini ([Mania] Keys: 4) and auto-scaled to fit 4K lanes.",
            new Vector2(box.X + pad, box.Y + pad + titleF + Sc(10, u)), Color.White * 0.8f, subF, 0.52f);
        DrawText(sb, "Receptors, hold trails and @2x sprites are converted automatically on import (no skin.json used).",
            new Vector2(box.X + pad, box.Y + pad + titleF + subF + Sc(16, u)), Color.White * 0.58f, subF, 0.50f);
        if (!string.IsNullOrEmpty(_osuInfoLine))
            DrawText(sb, $"Detected: {_osuInfoLine}", new Vector2(box.X + pad, box.Y + pad + titleF + subF * 2 + Sc(24, u)),
                new Color(0x44, 0xEE, 0x88) * 0.9f, subF, 0.52f);
    }

    private void DrawAtlasXmlSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int colW = (w - gap) / 2;
        int rw = w - colW - gap;
        int rowH = Math.Min(Sc(196, u), Math.Max(92, (h - gap) / 2));

        DrawXmlSlotCard(sb, new Rectangle(x, y, colW, rowH),
            "Normal Notes & Strums",
            "Required PNG + XML spritesheet",
            _xmlMainPng, _xmlMainXml, _xmlMainCache, PickTarget.XmlMainPng, PickTarget.XmlMainXml,
            optional: false, accent, u, sh);

        DrawXmlSlotCard(sb, new Rectangle(x + colW + gap, y, rw, rowH),
            "Damage Notes (X)",
            "Custom PNG+XML (or tinted normal)",
            _xmlNegPng, _xmlNegXml, _xmlNegCache, PickTarget.XmlNegPng, PickTarget.XmlNegXml,
            optional: true, new Color(0xFF, 0x55, 0x66), u, sh);

        DrawXmlSlotCard(sb, new Rectangle(x, y + rowH + gap, colW, rowH),
            "Good / Heal Notes (O)",
            "Custom PNG+XML (or tinted normal)",
            _xmlPosPng, _xmlPosXml, _xmlPosCache, PickTarget.XmlPosPng, PickTarget.XmlPosXml,
            optional: true, new Color(0x44, 0xEE, 0x99), u, sh);

        DrawFmmMissCard(sb, new Rectangle(x + colW + gap, y + rowH + gap, rw, rowH),
            _xmlMissList, PickTarget.XmlMissAudio, accent, u, sh);
    }

    private void DrawXmlSlotCard(SpriteBatch sb, Rectangle r, string title, string emptyNote,
        SlotFile pngSlot, SlotFile xmlSlot, AtlasSlotCache? cache, PickTarget pngTarget, PickTarget xmlTarget,
        bool optional, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.45f);

        int pad = Math.Clamp(Sc(10, u), 6, Sc(14, u));
        int thumbSz = Math.Clamp((int)(r.Height * 0.62f), 50, Sc(104, u));
        var thumbRect = new Rectangle(r.X + pad, r.Y + (r.Height - thumbSz) / 2, thumbSz, thumbSz);
        DrawThumbnail(sb, thumbRect, pngSlot.Preview, accent, u);

        int textX = thumbRect.Right + pad;
        int rightW = r.Right - pad - textX;
        int titleF = Math.Clamp((int)(sh * 0.024f), 14, Sc(20, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 12, Sc(16, u));
        int btnH = Math.Clamp((int)(r.Height * 0.24f), 28, Sc(36, u));
        int textBtnGap = Math.Clamp(Sc(10, u), 6, Sc(16, u));

        int totalContentH = titleF + 4 + subF * 2 + 3 + textBtnGap + btnH;
        int topY = r.Y + Math.Max(pad, (r.Height - totalContentH) / 2);
        DrawText(sb, title, new Vector2(textX, topY), Color.White, titleF, 0.6f);
        DrawBadgeRight(sb, r.Right - pad, topY + 1, optional ? "OPT" : "REQ",
            optional ? accent * 0.85f : new Color(0xFF, 0xBB, 0x44), Math.Max(11, subF - 1));

        Color green = new Color(0x44, 0xEE, 0x88);
        string pngInfo = pngSlot.HasFile
            ? $"PNG: {ShortName(pngSlot.DisplayName, 18)}" + (pngSlot.Preview != null ? $" ({pngSlot.Preview.Width}x{pngSlot.Preview.Height})" : "")
            : "PNG: not selected";
        string xmlInfo = xmlSlot.HasFile
            ? $"XML: {ShortName(xmlSlot.DisplayName, 18)}" + (cache != null && cache.Error == null ? $" ({cache.FrameCount}f)" : "")
            : (pngSlot.HasFile ? "XML: pick matching .xml" : emptyNote);
        DrawText(sb, pngInfo, new Vector2(textX, topY + titleF + 4),
            pngSlot.HasFile ? green * 0.9f : Color.White * 0.55f, subF, 0.52f);
        DrawText(sb, xmlInfo, new Vector2(textX, topY + titleF + subF + 7),
            xmlSlot.HasFile ? green * 0.9f : Color.White * 0.45f, subF, 0.52f);

        int btnY = topY + titleF + 4 + subF * 2 + 3 + textBtnGap;
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int clearW = optional && (pngSlot.HasFile || xmlSlot.HasFile) ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int availW = rightW - (clearW > 0 ? clearW + btnGap : 0);
        int pickW = Math.Max(70, (availW - btnGap) / 2);

        if (clearW > 0)
        {
            var clearRect = new Rectangle(r.Right - pad - clearW, btnY, clearW, btnH);
            DrawButton(sb, clearRect, "X", clearRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
            _creatorHits.Add(new HitBox
            {
                Rect = clearRect,
                OnActivate = () => { pngSlot.Clear(); xmlSlot.Clear(); RebuildXmlCaches(); }
            });
        }

        var pngRect = new Rectangle(textX, btnY, pickW, btnH);
        var xmlRect = new Rectangle(pngRect.Right + btnGap, btnY, availW - pickW - btnGap, btnH);
        DrawButton(sb, pngRect, pngSlot.HasFile ? "CHANGE PNG" : "PICK PNG", pngRect.Contains(_mousePos), pngSlot.HasFile ? green : accent, u);
        DrawButton(sb, xmlRect, xmlSlot.HasFile ? "CHANGE XML" : "PICK XML", xmlRect.Contains(_mousePos), xmlSlot.HasFile ? green : accent, u);
        _creatorHits.Add(new HitBox { Rect = pngRect, OnActivate = () => StartPickFile(pngTarget, _pixel.GraphicsDevice) });
        _creatorHits.Add(new HitBox { Rect = xmlRect, OnActivate = () => StartPickFile(xmlTarget, _pixel.GraphicsDevice) });
    }

    private void DrawFmmSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int colW = (w - gap) / 2;
        int rowH = Math.Min(Sc(145, u), Math.Max(82, (h - gap * 2) / 3));

        DrawFmmSlotCard(sb, new Rectangle(x, y, colW, rowH),
            "note.png", "Up arrow (rotated per lane)",
            _fmmNote, PickTarget.FmmNotePng, optional: false, accent, u, sh);

        DrawFmmSlotCard(sb, new Rectangle(x, y + rowH + gap, colW, rowH),
            "goodnote.png", "Positive (O) arrow PNG",
            _fmmGood, PickTarget.FmmGoodPng, optional: true, new Color(0x44, 0xEE, 0x99), u, sh);

        DrawFmmSlotCard(sb, new Rectangle(x, y + (rowH + gap) * 2, colW, rowH),
            "badnote.png", "Negative (X) arrow PNG",
            _fmmBad, PickTarget.FmmBadPng, optional: true, new Color(0xFF, 0x55, 0x66), u, sh);

        int rx = x + colW + gap;
        int rw = w - colW - gap;
        DrawFmmSlotCard(sb, new Rectangle(rx, y, rw, rowH),
            "holdtrail.png", "Hold trail body strip",
            _fmmTrail, PickTarget.FmmHoldTrailPng, optional: true, new Color(0x44, 0xCC, 0xFF), u, sh);

        DrawFmmSlotCard(sb, new Rectangle(rx, y + rowH + gap, rw, rowH),
            "holdend.png", "Hold tail end cap",
            _fmmEnd, PickTarget.FmmHoldEndPng, optional: true, new Color(0x44, 0xCC, 0xFF), u, sh);

        DrawFmmMissCard(sb, new Rectangle(rx, y + (rowH + gap) * 2, rw, rowH),
            _fmmMissList, PickTarget.FmmMissAudio, accent, u, sh);
    }

    private void DrawFmmSlotCard(SpriteBatch sb, Rectangle r, string title, string subtitle,
        SlotFile slot, PickTarget target, bool optional, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.45f);

        int pad = Math.Clamp(Sc(10, u), 6, Sc(12, u));
        int thumbSz = Math.Clamp((int)(r.Height * 0.66f), 48, Sc(88, u));
        var thumbRect = new Rectangle(r.X + pad + 2, r.Y + (r.Height - thumbSz) / 2, thumbSz, thumbSz);
        DrawThumbnail(sb, thumbRect, slot.Preview, accent, u);

        int textX = thumbRect.Right + pad;
        int rightW = r.Right - pad - textX;
        int titleF = Math.Clamp((int)(sh * 0.024f), 14, Sc(21, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 12, Sc(16, u));
        int btnH = Math.Clamp((int)(r.Height * 0.29f), 28, Sc(38, u));
        int gapY = Math.Clamp(Sc(8, u), 5, Sc(12, u));

        int topY = r.Y + Math.Max(6, (r.Height - (titleF + subF + 3 + gapY + btnH)) / 2);
        DrawText(sb, title, new Vector2(textX, topY), Color.White, titleF, 0.62f);

        string badge = optional ? "OPT" : "REQ";
        Color badgeCol = optional ? accent * 0.85f : new Color(0xFF, 0xBB, 0x44);
        int badgeF = Math.Max(11, subF - 1);
        DrawBadgeRight(sb, r.Right - pad, topY + 1, badge, badgeCol, badgeF);

        string line2 = slot.HasFile && slot.Preview != null
            ? $"{slot.Preview.Width}x{slot.Preview.Height}  •  {ShortName(slot.DisplayName, 18)}"
            : subtitle;
        DrawText(sb, line2, new Vector2(textX, topY + titleF + 3),
            slot.HasFile ? new Color(0x44, 0xEE, 0x88) * 0.9f : Color.White * 0.52f, subF, 0.52f);

        int btnY = topY + titleF + 3 + subF + gapY;
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int clearW = optional && slot.HasFile ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int pickW = Math.Max(80, rightW - (clearW > 0 ? clearW + btnGap : 0));

        if (clearW > 0)
        {
            var clearRect = new Rectangle(r.Right - pad - clearW, btnY, clearW, btnH);
            DrawButton(sb, clearRect, "X", clearRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
            _creatorHits.Add(new HitBox { Rect = clearRect, OnActivate = () => slot.Clear() });
        }

        var pickRect = new Rectangle(textX, btnY, pickW, btnH);
        string lbl = slot.HasFile ? "CHANGE PNG" : "PICK PNG";
        DrawButton(sb, pickRect, lbl, pickRect.Contains(_mousePos),
            slot.HasFile ? new Color(0x44, 0xEE, 0x88) : accent, u);
        _creatorHits.Add(new HitBox { Rect = pickRect, OnActivate = () => StartPickFile(target, _pixel.GraphicsDevice) });
    }

    private void DrawFmmMissCard(SpriteBatch sb, Rectangle r, List<SlotFile> audioList, PickTarget target, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), Color.White * 0.22f);

        int pad = Math.Clamp(Sc(10, u), 6, Sc(12, u));
        int titleF = Math.Clamp((int)(sh * 0.024f), 14, Sc(20, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 12, Sc(16, u));
        int btnH = Math.Clamp((int)(r.Height * 0.28f), 26, Sc(38, u));
        int gapY = Math.Clamp(Sc(8, u), 5, Sc(12, u));
        int topY = r.Y + Math.Max(6, (r.Height - (titleF + subF + 3 + gapY + btnH)) / 2);

        DrawText(sb, "miss sounds", new Vector2(r.X + pad + 4, topY), Color.White, titleF, 0.62f);
        string badgeTxt = audioList.Count > 0 ? $"{audioList.Count} SFX" : "MULTI";
        DrawBadgeRight(sb, r.Right - pad, topY + 1, badgeTxt,
            audioList.Count > 0 ? new Color(0x44, 0xEE, 0x88) : Color.White * 0.5f, Math.Max(11, subF - 1));

        string desc = audioList.Count > 0
            ? ShortName(string.Join(", ", audioList.ConvertAll(s => s.DisplayName)), 30)
            : "Add 1+ SFX (miss, miss1, miss2...)";
        DrawText(sb, desc, new Vector2(r.X + pad + 4, topY + titleF + 3),
            audioList.Count > 0 ? new Color(0x44, 0xEE, 0x88) * 0.9f : Color.White * 0.52f, subF, 0.52f);

        int btnY = topY + titleF + 3 + subF + gapY;
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int clearW = audioList.Count > 0 ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int popW = audioList.Count > 0 ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int innerW = r.Width - pad * 2 - 4;
        int extraW = (clearW > 0 ? clearW + btnGap : 0) + (popW > 0 ? popW + btnGap : 0);
        int pickW = Math.Max(90, innerW - extraW);

        if (clearW > 0)
        {
            var clearRect = new Rectangle(r.Right - pad - clearW, btnY, clearW, btnH);
            DrawButton(sb, clearRect, "X", clearRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
            _creatorHits.Add(new HitBox { Rect = clearRect, OnActivate = () => audioList.Clear() });

            var popRect = new Rectangle(clearRect.X - btnGap - popW, btnY, popW, btnH);
            DrawButton(sb, popRect, "-", popRect.Contains(_mousePos), new Color(0xFF, 0xBB, 0x44), u);
            _creatorHits.Add(new HitBox { Rect = popRect, OnActivate = () => { if (audioList.Count > 0) audioList.RemoveAt(audioList.Count - 1); } });
        }

        var pickRect = new Rectangle(r.X + pad + 4, btnY, pickW, btnH);
        DrawButton(sb, pickRect, audioList.Count > 0 ? "+ ADD SFX" : "ADD AUDIO(S)",
            pickRect.Contains(_mousePos), audioList.Count > 0 ? new Color(0x44, 0xEE, 0x88) : accent * 0.85f, u);
        _creatorHits.Add(new HitBox { Rect = pickRect, OnActivate = () => StartPickFile(target, _pixel.GraphicsDevice) });
    }

    // ── Properties Editor (FMM & Atlas XML) ──────────────────────────────────

    private NoteStyleImporter.SkinOptions ActiveOptions => _creatorTab switch
    {
        CreatorTab.AtlasXml => _xmlOpts,
        CreatorTab.Osu => _osuOpts,
        _ => _fmmOpts
    };

    private float ResolveEffectiveNoteScale()
    {
        if (ActiveOptions.NoteScale is float ns) return ns;
        if (_creatorTab == CreatorTab.Fmm && _fmmNote.Preview != null && !_fmmNote.Preview.IsDisposed)
            return Math.Clamp(102f / Math.Max(1, _fmmNote.Preview.Width), 0.15f, 2.0f);
        return 0.65f;
    }

    private float ResolveEffectiveStrumScale()
    {
        if (ActiveOptions.ReceptorScale is float rs) return rs;
        return ResolveEffectiveNoteScale();
    }

    private void DrawSkinPropertiesSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        var opts = ActiveOptions;
        int gap = Math.Clamp(Sc(6, u), 5, Sc(10, u));
        int colW = (w - gap) / 2;
        int rx = x + colW + gap;
        int rw = w - colW - gap;

        int colorBoxH = Math.Clamp((int)(h * 0.40f), 110, Sc(170, u));
        int topAvail = Math.Max(120, h - colorBoxH - gap);
        int rowH = Math.Min(Sc(110, u), Math.Max(42, (topAvail - gap * 2) / 3));

        // Row 0: Note Size | Strum Size
        float curNoteScale = ResolveEffectiveNoteScale();
        DrawSliderCard(sb, new Rectangle(x, y, colW, rowH),
            "Note Size",
            opts.NoteScale == null ? $"Auto ({curNoteScale:0.00}x)" : $"{curNoteScale:0.00}x",
            curNoteScale, 0.20f, 1.30f, 0.03f,
            v => { opts.NoteScale = MathF.Round(v, 2); },
            hasAuto: true, isAuto: opts.NoteScale == null, onAuto: () => opts.NoteScale = null,
            accent, u, sh);

        float curStrumScale = ResolveEffectiveStrumScale();
        DrawSliderCard(sb, new Rectangle(rx, y, rw, rowH),
            "Strum Size",
            opts.ReceptorScale == null ? $"Follow ({curStrumScale:0.00}x)" : $"{curStrumScale:0.00}x",
            curStrumScale, 0.20f, 1.30f, 0.03f,
            v => { opts.ReceptorScale = MathF.Round(v, 2); },
            hasAuto: true, isAuto: opts.ReceptorScale == null, onAuto: () => opts.ReceptorScale = null,
            accent, u, sh);

        // Row 1: Note Opacity | Strum Opacity
        int r1Y = y + rowH + gap;
        DrawSliderCard(sb, new Rectangle(x, r1Y, colW, rowH),
            "Note Opacity",
            $"{(int)MathF.Round(opts.NoteAlpha * 100f)}%",
            opts.NoteAlpha, 0.10f, 1.00f, 0.05f,
            v => { opts.NoteAlpha = MathF.Round(v, 2); },
            hasAuto: false, isAuto: false, onAuto: null,
            accent, u, sh);

        DrawSliderCard(sb, new Rectangle(rx, r1Y, rw, rowH),
            "Strum Opacity",
            $"{(int)MathF.Round(opts.StrumAlpha * 100f)}%",
            opts.StrumAlpha, 0.10f, 1.00f, 0.05f,
            v => { opts.StrumAlpha = MathF.Round(v, 2); },
            hasAuto: false, isAuto: false, onAuto: null,
            accent, u, sh);

        // Row 2: Hold Opacity | Mode Specific (Drop Shadow or Colorize + Anim Speed)
        int r2Y = y + (rowH + gap) * 2;
        DrawSliderCard(sb, new Rectangle(x, r2Y, colW, rowH),
            "Hold Opacity",
            $"{(int)MathF.Round(opts.HoldAlpha * 100f)}%",
            opts.HoldAlpha, 0.10f, 1.00f, 0.05f,
            v => { opts.HoldAlpha = MathF.Round(v, 2); },
            hasAuto: false, isAuto: false, onAuto: null,
            new Color(0x44, 0xCC, 0xFF), u, sh);

        if (_creatorTab == CreatorTab.Fmm)
        {
            DrawToggleCard(sb, new Rectangle(rx, r2Y, rw, rowH),
                "Drop Shadow",
                "Draw dark shadow behind arrows & strums",
                opts.DropShadow, () => opts.DropShadow = !opts.DropShadow,
                accent, u, sh);
        }
        else
        {
            DrawAtlasModeRow(sb, new Rectangle(rx, r2Y, rw, rowH), opts, accent, u, sh);
        }

        // Bottom unified Colors Editor (Lanes L/D/U/R, Strum Color, Damage X, Good O)
        int cY = r2Y + rowH + gap;
        DrawColorsEditorBox(sb, new Rectangle(x, cY, w, Math.Max(98, Math.Min(Sc(210, u), y + h - cY))), opts, accent, u, sh);
    }

    private void DrawSliderCard(SpriteBatch sb, Rectangle r, string title, string valLabel,
        float value, float min, float max, float step, Action<float> setter,
        bool hasAuto, bool isAuto, Action? onAuto, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);

        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.020f), 13, Sc(18, u));
        int vf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        int ctrlH = Math.Clamp((int)(r.Height * 0.40f), 22, Sc(34, u));
        int gapY = Math.Clamp(Sc(6, u), 4, Sc(10, u));
        int topY = r.Y + Math.Max(4, (r.Height - (tf + gapY + ctrlH)) / 2);

        DrawText(sb, title, new Vector2(r.X + pad, topY), Color.White * 0.92f, tf, 0.56f);
        Vector2 vsz = MeasureText(valLabel, vf, 0.54f);
        DrawText(sb, valLabel, new Vector2(r.Right - pad - vsz.X, topY),
            isAuto ? new Color(0xFF, 0xBB, 0x44) : new Color(0x44, 0xEE, 0x88), vf, 0.54f);

        int ctrlY = topY + tf + gapY;
        int btnW = Math.Clamp(Sc(28, u), 24, Sc(36, u));
        int autoW = hasAuto ? Math.Clamp(Sc(48, u), 42, Sc(62, u)) : 0;
        int gap = Math.Clamp(Sc(5, u), 4, Sc(8, u));

        int xCursor = r.X + pad;
        var minusRect = new Rectangle(xCursor, ctrlY, btnW, ctrlH);
        DrawButton(sb, minusRect, "-", minusRect.Contains(_mousePos), accent, u);
        _creatorHits.Add(new HitBox { Rect = minusRect, OnActivate = () => setter(Math.Clamp(value - step, min, max)) });
        xCursor += btnW + gap;

        int rightEdge = r.Right - pad;
        if (hasAuto && onAuto != null)
        {
            var autoRect = new Rectangle(rightEdge - autoW, ctrlY, autoW, ctrlH);
            DrawButton(sb, autoRect, "AUTO", autoRect.Contains(_mousePos),
                isAuto ? new Color(0x44, 0xEE, 0x88) : Color.White * 0.45f, u);
            _creatorHits.Add(new HitBox { Rect = autoRect, OnActivate = onAuto });
            rightEdge -= autoW + gap;
        }

        var plusRect = new Rectangle(rightEdge - btnW, ctrlY, btnW, ctrlH);
        DrawButton(sb, plusRect, "+", plusRect.Contains(_mousePos), accent, u);
        _creatorHits.Add(new HitBox { Rect = plusRect, OnActivate = () => setter(Math.Clamp(value + step, min, max)) });
        rightEdge -= btnW + gap;

        int trackH = Math.Clamp(Sc(10, u), 8, Sc(14, u));
        int trackW = Math.Max(40, rightEdge - xCursor);
        var trackRect = new Rectangle(xCursor, ctrlY + (ctrlH - trackH) / 2, trackW, trackH);
        float t = Math.Clamp((value - min) / Math.Max(0.001f, max - min), 0f, 1f);
        DrawRect(sb, trackRect.X, trackRect.Y, trackRect.Width, trackRect.Height, Color.Black * 0.6f);
        DrawRect(sb, trackRect.X, trackRect.Y, (int)(trackRect.Width * t), trackRect.Height, accent * 0.85f);
        DrawRect(sb, trackRect.X + (int)(trackRect.Width * t) - 2, ctrlY + 2, Math.Max(4, Sc(4, u)), ctrlH - 4, Color.White);

        _creatorSliders.Add(new SliderBar
        {
            TrackRect = trackRect,
            OnValueRatio = ratio => setter(min + ratio * (max - min))
        });
    }

    private void DrawToggleCard(SpriteBatch sb, Rectangle r, string title, string subtitle,
        bool isOn, Action onToggle, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), isOn ? new Color(0x44, 0xEE, 0x88) * 0.45f : accent * 0.35f);

        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.020f), 13, Sc(18, u));
        int sf = Math.Clamp((int)(sh * 0.016f), 11, Sc(15, u));
        int btnW = Math.Clamp((int)(r.Width * 0.24f), Sc(68, u), Sc(104, u));
        int btnH = Math.Clamp((int)(r.Height * 0.56f), 26, Sc(40, u));
        var toggleRect = new Rectangle(r.Right - pad - btnW, r.Y + (r.Height - btnH) / 2, btnW, btnH);

        Color stCol = isOn ? new Color(0x44, 0xEE, 0x88) : new Color(0xFF, 0x55, 0x66);
        DrawButton(sb, toggleRect, isOn ? "ON" : "OFF", toggleRect.Contains(_mousePos), stCol, u);
        _creatorHits.Add(new HitBox { Rect = toggleRect, OnActivate = onToggle });

        int topY = r.Y + Math.Max(4, (r.Height - (tf + sf + 4)) / 2);
        DrawText(sb, title, new Vector2(r.X + pad, topY), Color.White * 0.92f, tf, 0.56f);
        DrawText(sb, subtitle, new Vector2(r.X + pad, topY + tf + 3), Color.White * 0.5f, sf, 0.48f);
    }

    private void DrawAtlasModeRow(SpriteBatch sb, Rectangle r, NoteStyleImporter.SkinOptions opts, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);

        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int gap = Math.Clamp(Sc(6, u), 4, Sc(9, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));

        int halfW = (r.Width - pad * 2 - gap) / 2;
        int btnH = Math.Clamp((int)(r.Height * 0.42f), 22, Sc(34, u));
        int gapY = Math.Clamp(Sc(5, u), 3, Sc(8, u));
        int topY = r.Y + Math.Max(4, (r.Height - (tf + gapY + btnH)) / 2);
        int btnY = topY + tf + gapY;

        DrawText(sb, "Colorize Lanes", new Vector2(r.X + pad, topY), Color.White * 0.9f, tf, 0.52f);
        var colBtn = new Rectangle(r.X + pad, btnY, halfW, btnH);
        DrawButton(sb, colBtn, opts.ColorizeByLane ? "ON" : "OFF", colBtn.Contains(_mousePos),
            opts.ColorizeByLane ? new Color(0x44, 0xEE, 0x88) : Color.White * 0.45f, u);
        _creatorHits.Add(new HitBox { Rect = colBtn, OnActivate = () => opts.ColorizeByLane = !opts.ColorizeByLane });

        int fx = r.X + pad + halfW + gap;
        DrawText(sb, $"Anim Speed: {(int)opts.AnimFps} FPS", new Vector2(fx, topY), Color.White * 0.9f, tf, 0.52f);
        int stepW = Math.Clamp((halfW - gap) / 2, 32, Sc(90, u));
        var mRect = new Rectangle(fx, btnY, stepW, btnH);
        var pRect = new Rectangle(fx + stepW + gap, btnY, halfW - stepW - gap, btnH);
        DrawButton(sb, mRect, "-", mRect.Contains(_mousePos), accent, u);
        DrawButton(sb, pRect, "+", pRect.Contains(_mousePos), accent, u);
        _creatorHits.Add(new HitBox { Rect = mRect, OnActivate = () => opts.AnimFps = Math.Max(6f, opts.AnimFps - 6f) });
        _creatorHits.Add(new HitBox { Rect = pRect, OnActivate = () => opts.AnimFps = Math.Min(60f, opts.AnimFps + 6f) });
    }

    private int[] GetSelectedColorArray(NoteStyleImporter.SkinOptions opts) => _selectedColorSlot switch
    {
        0 => opts.NoteColors[0],
        1 => opts.NoteColors[1],
        2 => opts.NoteColors[2],
        3 => opts.NoteColors[3],
        4 => opts.StrumColor,
        5 => opts.TintNegative,
        _ => opts.TintPositive,
    };

    private void DrawColorsEditorBox(SpriteBatch sb, Rectangle r, NoteStyleImporter.SkinOptions opts, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.45f);

        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int gap = Math.Clamp(Sc(6, u), 4, Sc(9, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));

        // Row 1: 7 clickable color chips (L, D, U, R, STRUM, BAD X, GOOD O) + RESET ALL
        int chipH = Math.Clamp((int)(r.Height * 0.28f), 26, Sc(38, u));
        int btnH2 = Math.Clamp((int)(r.Height * 0.24f), 22, Sc(32, u));
        int rgbH = Math.Clamp((int)(r.Height * 0.28f), 24, Sc(36, u));
        int totalInnerH = chipH + gap + btnH2 + gap + rgbH;
        int chipY = r.Y + Math.Max(pad, (r.Height - totalInnerH) / 2);

        string[] chipLabels = { "L", "D", "U", "R", "STRUM", "BAD (X)", "GOOD (O)" };
        int resetW = Math.Clamp((int)(r.Width * 0.13f), Sc(78, u), Sc(120, u));
        int chipsAreaW = r.Width - pad * 2 - resetW - gap;

        var resetRect = new Rectangle(r.Right - pad - resetW, chipY, resetW, chipH);
        DrawButton(sb, resetRect, "RESET ALL", resetRect.Contains(_mousePos), new Color(0xFF, 0xBB, 0x44), u);
        _creatorHits.Add(new HitBox
        {
            Rect = resetRect,
            OnActivate = () =>
            {
                if (_creatorTab == CreatorTab.Fmm) _fmmOpts = NoteStyleImporter.SkinOptions.DefaultForFmm();
                else _xmlOpts = NoteStyleImporter.SkinOptions.DefaultForAtlas();
            }
        });

        int chipX = r.X + pad;
        int narrowW = (int)(chipsAreaW * 0.105f);
        int wideW = (chipsAreaW - narrowW * 4 - gap * 6) / 3;
        for (int i = 0; i < 7; i++)
        {
            int cw = i < 4 ? narrowW : wideW;
            var cr = new Rectangle(chipX, chipY, cw, chipH);
            int[] rgb = i switch
            {
                < 4 => opts.NoteColors[i],
                4 => opts.StrumColor,
                5 => opts.TintNegative,
                _ => opts.TintPositive,
            };
            Color col = new Color(rgb[0], rgb[1], rgb[2]);
            bool sel = _selectedColorSlot == i;
            bool hov = cr.Contains(_mousePos);

            DrawBoxOutline(sb, cr, sel ? Color.White * 0.14f : (hov ? Color.White * 0.08f : new Color(12, 14, 24)),
                sel ? Color.White : accent * 0.45f);
            int swSz = Math.Max(10, chipH - Sc(12, u));
            DrawBoxOutline(sb, new Rectangle(cr.X + 5, cr.Y + (chipH - swSz) / 2, swSz, swSz), col, Color.Black * 0.7f);

            Vector2 lsz = MeasureText(chipLabels[i], tf - 1, 0.5f);
            DrawText(sb, chipLabels[i], new Vector2(cr.X + swSz + Sc(9, u), cr.Y + (chipH - lsz.Y) / 2f),
                sel ? Color.White : Color.White * 0.75f, tf - 1, 0.5f);

            int captured = i;
            _creatorHits.Add(new HitBox { Rect = cr, OnActivate = () => _selectedColorSlot = captured });
            chipX += cw + gap;
        }

        // Row 2: Active color label + Hex + Quick Presets
        int[] targetRgb = GetSelectedColorArray(opts);
        string[] targetNames =
        {
            "Left Arrow Color", "Down Arrow Color", "Up Arrow Color", "Right Arrow Color",
            "Strum Color", "Damage Note (X) Color", "Good Note (O) Color"
        };
        int row2Y = chipY + chipH + gap;
        string hexStr = $"#{targetRgb[0]:X2}{targetRgb[1]:X2}{targetRgb[2]:X2}";
        DrawText(sb, $"{targetNames[_selectedColorSlot]}:  {hexStr}",
            new Vector2(r.X + pad, row2Y + (btnH2 - tf) * 0.4f), Color.White * 0.92f, tf, 0.54f);

        int qBtnW = Math.Clamp((int)(r.Width * 0.13f), Sc(74, u), Sc(112, u));
        var qDefault = new Rectangle(r.Right - pad - qBtnW, row2Y, qBtnW, btnH2);
        var qWhite = new Rectangle(qDefault.X - gap - qBtnW, row2Y, qBtnW, btnH2);
        var qAllWhite = new Rectangle(qWhite.X - gap - qBtnW - Sc(14, u), row2Y, qBtnW + Sc(14, u), btnH2);

        DrawButton(sb, qAllWhite, "ALL WHITE", qAllWhite.Contains(_mousePos), Color.White * 0.7f, u);
        DrawButton(sb, qWhite, "WHITE #FFF", qWhite.Contains(_mousePos), Color.White * 0.85f, u);
        DrawButton(sb, qDefault, "DEFAULT", qDefault.Contains(_mousePos), accent, u);

        _creatorHits.Add(new HitBox
        {
            Rect = qAllWhite,
            OnActivate = () =>
            {
                for (int l = 0; l < 4; l++)
                {
                    opts.NoteColors[l][0] = 255;
                    opts.NoteColors[l][1] = 255;
                    opts.NoteColors[l][2] = 255;
                }
                opts.StrumColor[0] = 255; opts.StrumColor[1] = 255; opts.StrumColor[2] = 255;
            }
        });
        _creatorHits.Add(new HitBox
        {
            Rect = qWhite,
            OnActivate = () => { targetRgb[0] = 255; targetRgb[1] = 255; targetRgb[2] = 255; }
        });
        _creatorHits.Add(new HitBox
        {
            Rect = qDefault,
            OnActivate = () =>
            {
                var def = _creatorTab == CreatorTab.Fmm
                    ? NoteStyleImporter.SkinOptions.DefaultForFmm()
                    : NoteStyleImporter.SkinOptions.DefaultForAtlas();
                int[] src = _selectedColorSlot switch
                {
                    < 4 => def.NoteColors[_selectedColorSlot],
                    4 => def.StrumColor,
                    5 => def.TintNegative,
                    _ => def.TintPositive,
                };
                targetRgb[0] = src[0]; targetRgb[1] = src[1]; targetRgb[2] = src[2];
            }
        });

        // Row 3: 3 side-by-side live R / G / B sliders
        int rgbY = row2Y + btnH2 + gap;
        int slW = (r.Width - pad * 2 - gap * 2) / 3;
        Color[] chanCols = { new(0xFF, 0x55, 0x66), new(0x44, 0xEE, 0x88), new(0x44, 0xAA, 0xFF) };
        string[] chanTags = { "R", "G", "B" };
        for (int ch = 0; ch < 3; ch++)
        {
            var sr = new Rectangle(r.X + pad + ch * (slW + gap), rgbY, slW, rgbH);
            DrawBoxOutline(sb, sr, new Color(12, 14, 22), Color.White * 0.14f);
            string chLbl = $"{chanTags[ch]}:{targetRgb[ch]}";
            DrawText(sb, chLbl, new Vector2(sr.X + Sc(6, u), sr.Y + (sr.Height - tf) * 0.45f), chanCols[ch], tf - 1, 0.5f);

            int trackX = sr.X + Math.Clamp(Sc(54, u), 48, Sc(68, u));
            int trackH = Math.Clamp(Sc(10, u), 8, Sc(14, u));
            int trackW = Math.Max(32, sr.Right - Sc(8, u) - trackX);
            var trackRect = new Rectangle(trackX, sr.Y + (sr.Height - trackH) / 2, trackW, trackH);
            float t = targetRgb[ch] / 255f;
            DrawRect(sb, trackRect.X, trackRect.Y, trackRect.Width, trackRect.Height, Color.Black * 0.65f);
            DrawRect(sb, trackRect.X, trackRect.Y, (int)(trackRect.Width * t), trackRect.Height, chanCols[ch] * 0.85f);
            DrawRect(sb, trackRect.X + (int)(trackRect.Width * t) - 2, sr.Y + 3, Math.Max(4, Sc(4, u)), sr.Height - 6, Color.White);

            int chan = ch;
            _creatorSliders.Add(new SliderBar
            {
                TrackRect = trackRect,
                OnValueRatio = ratio => targetRgb[chan] = Math.Clamp((int)MathF.Round(ratio * 255f), 0, 255)
            });
        }
    }

    private static readonly (float HitTime, int Lane, int Kind, float HoldSec)[] PreviewDemoNotes =
    {
        (0.55f, 0, 0, 0.42f),
        (1.10f, 1, 0, 0.00f),
        (1.65f, 2, 2, 0.00f),
        (2.20f, 3, 0, 0.42f),
        (2.80f, 1, 1, 0.00f),
        (3.35f, 2, 0, 0.00f),
        (3.90f, 0, 0, 0.00f),
        (3.90f, 3, 0, 0.00f),
        (4.40f, 2, 1, 0.00f),
    };

    private void DrawCreatorPreviewPane(SpriteBatch sb, Rectangle r, Color accent, bool ready, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(14, 16, 26), accent * 0.55f);

        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int hdrF = Math.Clamp((int)(sh * 0.022f), 13, Sc(20, u));
        DrawText(sb, "LIVE PREVIEW", new Vector2(r.X + pad, r.Y + pad - 1), Color.White, hdrF, 0.58f);

        Color readyCol = ready ? new Color(0x44, 0xEE, 0x88) : new Color(0xFF, 0xBB, 0x44);
        string readyText = ready ? "READY" : _creatorTab switch
        {
            CreatorTab.AtlasXml => "NEEDS PNG+XML",
            CreatorTab.Fmm => "NEEDS note.png",
            _ => "NEEDS .OSK"
        };
        DrawBadgeRight(sb, r.Right - pad, r.Y + pad - 1, readyText, readyCol, Math.Max(11, hdrF - Sc(4, u)));

        int topY = r.Y + pad + hdrF + Sc(6, u);
        int summaryH = Math.Clamp((int)(r.Height * 0.17f), 54, Sc(82, u));
        int canvasH = Math.Max(140, r.Bottom - pad - summaryH - Sc(6, u) - topY);
        var canvas = new Rectangle(r.X + pad, topY, r.Width - pad * 2, canvasH);
        DrawBoxOutline(sb, canvas, new Color(8, 10, 17), Color.White * 0.12f);

        DrawGameplayStrumlinePreview(sb, canvas, u, sh);

        // Compact output / settings summary box at bottom of preview pane
        var sumBox = new Rectangle(r.X + pad, canvas.Bottom + Sc(6, u), r.Width - pad * 2, summaryH);
        DrawBoxOutline(sb, sumBox, new Color(18, 21, 34), Color.White * 0.14f);

        var opts = ActiveOptions;
        int lf = Math.Clamp((int)(sh * 0.018f), 11, Sc(15, u));
        int lineStep = Math.Max(lf + 2, (sumBox.Height - 10) / 3);
        string folderGuess = string.IsNullOrWhiteSpace(_skinName) ? "<auto>" : _skinName.Trim();
        int missCount = _creatorTab switch
        {
            CreatorTab.AtlasXml => _xmlMissList.Count,
            CreatorTab.Osu => _osuMissList.Count,
            _ => _fmmMissList.Count
        };
        DrawText(sb, $"Folder: {ShortName(folderGuess, 15)} | {missCount} SFX",
            new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4), Color.White * 0.9f, lf, 0.5f);

        if (_creatorTab == CreatorTab.Osu)
        {
            DrawText(sb, string.IsNullOrEmpty(_osuSourceDisplay) ? "Source: none" : $"Source: {ShortName(_osuSourceDisplay, 22)}",
                new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4 + lineStep), Color.White * 0.68f, lf, 0.48f);
            DrawText(sb, string.IsNullOrEmpty(_osuInfoLine) ? "osu!mania 4K auto-scale" : ShortName(_osuInfoLine, 30),
                new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4 + lineStep * 2), Color.White * 0.58f, lf, 0.48f);
            return;
        }

        float effNs = ResolveEffectiveNoteScale();
        float effRs = ResolveEffectiveStrumScale();
        string scaleStr = opts.NoteScale == null ? $"Auto({effNs:0.00}x)" : $"{effNs:0.00}x";
        string rsStr = opts.ReceptorScale == null ? "" : $"/{effRs:0.00}x";
        DrawText(sb, $"Size: {scaleStr}{rsStr} | Opac: {opts.NoteAlpha:0.#}/{opts.StrumAlpha:0.#}/{opts.HoldAlpha:0.#}",
            new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4 + lineStep), Color.White * 0.68f, lf, 0.48f);

        string line3 = _creatorTab == CreatorTab.Fmm
            ? $"Shadow: {(opts.DropShadow ? "ON" : "OFF")} | Holds: {(_fmmTrail.HasFile || _fmmEnd.HasFile ? "Custom" : "None")}"
            : $"Colorize: {(opts.ColorizeByLane ? "ON" : "OFF")} | FPS: {(int)opts.AnimFps}";
        DrawText(sb, line3, new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4 + lineStep * 2), Color.White * 0.58f, lf, 0.48f);
    }

    private void DrawGameplayStrumlinePreview(SpriteBatch sb, Rectangle canvas, float u, int sh)
    {
        var opts = ActiveOptions;
        bool isFmm = _creatorTab == CreatorTab.Fmm;
        float defaultScale = isFmm && _fmmNote.Preview != null && !_fmmNote.Preview.IsDisposed
            ? Math.Clamp(102f / Math.Max(1, _fmmNote.Preview.Width), 0.15f, 2.0f)
            : 0.65f;
        float noteRatio = Math.Clamp(ResolveEffectiveNoteScale() / Math.Max(0.1f, defaultScale), 0.45f, 1.50f);
        float strumRatio = Math.Clamp(ResolveEffectiveStrumScale() / Math.Max(0.1f, defaultScale), 0.45f, 1.50f);

        int lanePad = Sc(6, u);
        int innerW = canvas.Width - lanePad * 2;
        float laneW = innerW / 4f;
        // Real in-game tight spacing: arrows occupy ~88% of lane width at any resolution
        float basePx = Math.Clamp(laneW * 0.88f, Sc(32, u), Sc(82, u));
        float notePx = basePx * noteRatio;
        float strumPx = basePx * strumRatio;

        int colHdrF = Math.Max(11, Math.Clamp((int)(sh * 0.017f), 11, Sc(15, u)));
        for (int lane = 1; lane < 4; lane++)
        {
            int gx = (int)(canvas.X + lanePad + lane * laneW);
            DrawRect(sb, gx, canvas.Y + 4, 1, canvas.Height - 8, Color.White * 0.04f);
        }

        float receptorY = canvas.Y + Math.Clamp(strumPx * 0.60f + 8f, 28f, canvas.Height * 0.22f);
        float scrollSpeed = Math.Max(110f, canvas.Height * 0.68f); // px per second upscroll
        float travelMax = canvas.Bottom - receptorY - 10f;
        float cycle = 4.8f;

        // If Atlas PNG was picked without XML yet, draw info + thumbnail cleanly inside playfield
        if (!isFmm && _xmlMainPng.Preview != null && !_xmlMainPng.Preview.IsDisposed && _xmlMainCache == null)
        {
            var area = new Rectangle(canvas.X + 10, canvas.Y + 26, canvas.Width - 20, canvas.Height - 36);
            DrawThumbnail(sb, area, _xmlMainPng.Preview, new Color(0x44, 0xCC, 0xFF), u);
            DrawText(sb, "Pick .xml to animate",
                new Vector2(canvas.X + 10, canvas.Y + 6), new Color(0xFF, 0xBB, 0x44), colHdrF, 0.5f);
            return;
        }

        // Compute receptor hit flash state from demo loop
        float[] hitFlash = new float[4];
        bool[] holdingLane = new bool[4];
        foreach (var n in PreviewDemoNotes)
        {
            float since = (_previewTime - n.HitTime + cycle) % cycle;
            if (since >= 0f && since <= 0.16f)
                hitFlash[n.Lane] = Math.Max(hitFlash[n.Lane], 1f - since / 0.16f);
            if (n.HoldSec > 0f && since >= 0f && since <= n.HoldSec)
                holdingLane[n.Lane] = true;
        }

        Color[] laneColors = new Color[4];
        Color[] pressColors = new Color[4];
        for (int i = 0; i < 4; i++)
        {
            var c = opts.NoteColors[i];
            laneColors[i] = new Color(c[0], c[1], c[2]);
            pressColors[i] = Color.Lerp(laneColors[i], Color.White, 0.30f);
        }
        Color strumTint = new Color(opts.StrumColor[0], opts.StrumColor[1], opts.StrumColor[2]);
        int[] turns = FmmNoteSystem.LaneQuarterTurns;
        bool fmmShadow = isFmm && opts.DropShadow;

        // 1) Draw Receptors at top of highway (no L/D/U/R text labels)
        for (int lane = 0; lane < 4; lane++)
        {
            float cx = canvas.X + lanePad + lane * laneW + laneW / 2f;
            float flash = hitFlash[lane];
            bool lit = flash > 0.05f || holdingLane[lane];
            float pulse = lit ? 1f + 0.12f * flash : 1f;
            float drawSz = strumPx * pulse;
            float alpha = opts.StrumAlpha;

            if (_creatorTab == CreatorTab.Osu && _osuPreviewStyle != null)
            {
                var rfList = _osuPreviewStyle.ReceptorFrames[lane, lit ? 2 : 0];
                AtlasFrame? rf = rfList != null && rfList.Count > 0 ? rfList[0] : null;
                if (rf != null)
                    DrawAtlasFrameFit(sb, rf, cx, receptorY, drawSz, Color.White);
                else
                    DrawArrowGhost(sb, cx, receptorY, drawSz * 0.72f, (lit ? PreviewLaneColors[lane] : Color.White * 0.35f));
            }
            else if (isFmm)
            {
                Texture2D? tex = _fmmNote.Preview;
                float rot = turns[lane] * MathHelper.PiOver2;
                Color baseCol = (lit ? pressColors[lane] : strumTint) * alpha;
                if (tex != null && !tex.IsDisposed)
                {
                    if (fmmShadow)
                        DrawTextureFitRotated(sb, tex, cx, receptorY + Math.Max(3f, drawSz * 0.10f), drawSz, rot, Color.Black * (0.6f * alpha));
                    DrawTextureFitRotated(sb, tex, cx, receptorY, drawSz, rot, baseCol);
                }
                else
                {
                    DrawArrowGhost(sb, cx, receptorY, drawSz * 0.72f, (lit ? laneColors[lane] : strumTint * 0.5f) * alpha);
                }
            }
            else if (_xmlMainCache != null)
            {
                AtlasFrame? sf = lit
                    ? (_xmlMainCache.ConfirmFrames[lane] ?? _xmlMainCache.PressFrames[lane] ?? _xmlMainCache.StrumFrames[lane])
                    : _xmlMainCache.StrumFrames[lane];
                if (sf != null)
                    DrawAtlasFrameFit(sb, sf, cx, receptorY, drawSz, (lit ? Color.White : strumTint) * alpha);
                else
                    DrawArrowGhost(sb, cx, receptorY, drawSz * 0.72f, (lit ? PreviewLaneColors[lane] : strumTint * 0.5f) * alpha);
            }
            else
            {
                DrawArrowGhost(sb, cx, receptorY, drawSz * 0.72f, (lit ? PreviewLaneColors[lane] : Color.White * 0.3f) * alpha);
            }
        }

        // 2) Draw Hold Trails behind falling note heads
        foreach (var n in PreviewDemoNotes)
        {
            if (n.HoldSec <= 0f) continue;
            float dtToHit = (n.HitTime - _previewTime + cycle) % cycle;
            float endLeft = (n.HitTime + n.HoldSec - _previewTime + cycle) % cycle;
            float distHead = dtToHit * scrollSpeed;
            float distEnd = endLeft * scrollSpeed;

            bool headUpcoming = distHead <= travelMax;
            bool currentlyHolding = endLeft <= n.HoldSec * scrollSpeed + 2f && distHead > cycle * scrollSpeed - n.HoldSec * scrollSpeed;
            if (!headUpcoming && !currentlyHolding) continue;

            float topY = headUpcoming ? receptorY + distHead : receptorY;
            float botY = Math.Min(canvas.Bottom - 6f, receptorY + distEnd);
            if (botY <= topY + 2f) continue;

            float cx = canvas.X + lanePad + n.Lane * laneW + laneW / 2f;
            float trailW = Math.Max(8f, notePx * 0.34f);
            float hAlpha = opts.HoldAlpha;

            if (_creatorTab == CreatorTab.Osu && _osuPreviewStyle?.HoldTexture is Texture2D osuHold && !osuHold.IsDisposed)
            {
                int colW = Math.Max(1, osuHold.Width / 8);
                int h = Math.Max(1, osuHold.Height);
                var bodySrc = new Rectangle((n.Lane * 2) * colW, 0, colW, h);
                var endSrc = new Rectangle((n.Lane * 2 + 1) * colW, 0, colW, h);
                int capH = Math.Min((int)(trailW * 1.1f), (int)(botY - topY));
                int stripH = Math.Max(2, (int)(botY - topY) - capH);
                sb.Draw(osuHold, new Rectangle((int)(cx - trailW / 2f), (int)topY, (int)trailW, stripH), bodySrc, Color.White * 0.9f);
                if (capH > 0)
                    sb.Draw(osuHold, new Rectangle((int)(cx - trailW / 2f), (int)topY + stripH, (int)trailW, capH), endSrc, Color.White * 0.9f);
            }
            else if (isFmm)
            {
                Color hc = laneColors[n.Lane] * hAlpha;
                if (fmmShadow)
                    DrawRect(sb, (int)(cx - trailW / 2f), (int)(topY + 4f), (int)trailW, (int)(botY - topY), Color.Black * (0.5f * hAlpha));

                if (_fmmTrail.Preview != null && !_fmmTrail.Preview.IsDisposed)
                {
                    int capH = Math.Min((int)(trailW * 1.05f), (int)(botY - topY));
                    int stripH = Math.Max(2, (int)(botY - topY) - (_fmmEnd.Preview != null ? capH : 0));
                    sb.Draw(_fmmTrail.Preview, new Rectangle((int)(cx - trailW / 2f), (int)topY, (int)trailW, stripH), null, hc);
                    if (_fmmEnd.Preview != null && !_fmmEnd.Preview.IsDisposed)
                        sb.Draw(_fmmEnd.Preview, new Rectangle((int)(cx - trailW / 2f), (int)topY + stripH, (int)trailW, capH), null, hc);
                }
                else
                {
                    DrawRect(sb, (int)(cx - trailW / 2f), (int)topY, (int)trailW, (int)(botY - topY), hc * 0.72f);
                }
            }
            else if (_xmlMainCache?.HoldPieceFrames[n.Lane] is AtlasFrame hp)
            {
                Color baseC = laneColors[n.Lane] != Color.White
                    ? laneColors[n.Lane]
                    : (opts.ColorizeByLane ? PreviewLaneColors[n.Lane] : Color.White);
                Color hc = baseC * hAlpha;
                int capH = _xmlMainCache.HoldEndFrames[n.Lane] != null ? Math.Min((int)(trailW * 1.1f), (int)(botY - topY)) : 0;
                int stripH = Math.Max(2, (int)(botY - topY) - capH);
                sb.Draw(hp.Texture, new Rectangle((int)(cx - trailW / 2f), (int)topY, (int)trailW, stripH), hp.Source, hc);
                if (capH > 0 && _xmlMainCache.HoldEndFrames[n.Lane] is AtlasFrame he)
                    sb.Draw(he.Texture, new Rectangle((int)(cx - trailW / 2f), (int)topY + stripH, (int)trailW, capH), he.Source, hc);
            }
            else
            {
                DrawRect(sb, (int)(cx - trailW / 2f), (int)topY, (int)trailW, (int)(botY - topY), PreviewLaneColors[n.Lane] * (0.65f * hAlpha));
            }
        }

        // 3) Draw Falling Note Heads
        Color negTint = new Color(opts.TintNegative[0], opts.TintNegative[1], opts.TintNegative[2]);
        Color posTint = new Color(opts.TintPositive[0], opts.TintPositive[1], opts.TintPositive[2]);
        foreach (var n in PreviewDemoNotes)
        {
            float dtToHit = (n.HitTime - _previewTime + cycle) % cycle;
            float dist = dtToHit * scrollSpeed;
            if (dist < 0f || dist > travelMax) continue;

            float yPos = receptorY + dist;
            float edgeFade = Math.Clamp((travelMax - dist) / 22f, 0.18f, 1f);
            float alpha = opts.NoteAlpha * edgeFade;
            float cx = canvas.X + lanePad + n.Lane * laneW + laneW / 2f;

            if (_creatorTab == CreatorTab.Osu && _osuPreviewStyle != null)
            {
                AtlasFrame? mf = _osuPreviewStyle.GetNoteFrame(n.Lane, 0);
                if (mf != null)
                {
                    Color tint = n.Kind == 1 ? negTint : (n.Kind == 2 ? posTint : Color.White);
                    DrawAtlasFrameFit(sb, mf, cx, yPos, notePx, tint * edgeFade);
                    if (n.Kind != 0)
                        DrawSymbol(sb, n.Kind == 1 ? "X" : "O", cx, yPos, notePx, Color.White * edgeFade);
                }
                else
                {
                    DrawArrowGhost(sb, cx, yPos, notePx * 0.72f, PreviewLaneColors[n.Lane] * (0.75f * edgeFade));
                }
            }
            else if (isFmm)
            {
                Texture2D? tex = n.Kind switch
                {
                    1 => _fmmBad.Preview ?? _fmmNote.Preview,
                    2 => _fmmGood.Preview ?? _fmmNote.Preview,
                    _ => _fmmNote.Preview
                };
                bool customVariant = (n.Kind == 1 && _fmmBad.Preview != null) || (n.Kind == 2 && _fmmGood.Preview != null);
                Color col = n.Kind == 1 && !customVariant ? negTint
                    : (n.Kind == 2 && !customVariant ? posTint
                    : (customVariant ? Color.White : laneColors[n.Lane]));
                float rot = turns[n.Lane] * MathHelper.PiOver2;

                if (tex != null && !tex.IsDisposed)
                {
                    if (fmmShadow)
                        DrawTextureFitRotated(sb, tex, cx, yPos + Math.Max(3f, notePx * 0.10f), notePx, rot, Color.Black * (0.6f * alpha));
                    DrawTextureFitRotated(sb, tex, cx, yPos, notePx, rot, col * alpha);
                    if (n.Kind != 0 && !customVariant)
                        DrawSymbol(sb, n.Kind == 1 ? "X" : "O", cx, yPos, notePx, Color.White * alpha);
                }
                else
                {
                    DrawArrowGhost(sb, cx, yPos, notePx * 0.72f, col * (0.75f * alpha), n.Kind == 1 ? "X" : (n.Kind == 2 ? "O" : ""));
                }
            }
            else if (_xmlMainCache != null)
            {
                AtlasFrame? cf = n.Kind switch
                {
                    1 => _xmlNegCache?.NoteFrames[n.Lane],
                    2 => _xmlPosCache?.NoteFrames[n.Lane],
                    _ => _xmlMainCache.NoteFrames[n.Lane]
                };
                bool hasCustom = cf != null;
                AtlasFrame? mf = cf ?? _xmlMainCache.NoteFrames[n.Lane];
                if (mf != null)
                {
                    Color customOrLane = laneColors[n.Lane] != Color.White
                        ? laneColors[n.Lane]
                        : (opts.ColorizeByLane ? PreviewLaneColors[n.Lane] : Color.White);
                    Color tint = n.Kind == 1 && !hasCustom ? negTint
                        : (n.Kind == 2 && !hasCustom ? posTint
                        : (hasCustom ? Color.White : customOrLane));
                    DrawAtlasFrameFit(sb, mf, cx, yPos, notePx, tint * alpha);
                    if (n.Kind != 0 && !hasCustom)
                        DrawSymbol(sb, n.Kind == 1 ? "X" : "O", cx, yPos, notePx, Color.White * alpha);
                }
                else
                {
                    DrawArrowGhost(sb, cx, yPos, notePx * 0.72f, PreviewLaneColors[n.Lane] * (0.75f * alpha), n.Kind == 1 ? "X" : (n.Kind == 2 ? "O" : ""));
                }
            }
            else
            {
                Color gc = n.Kind == 1 ? negTint : (n.Kind == 2 ? posTint : laneColors[n.Lane]);
                DrawArrowGhost(sb, cx, yPos, notePx * 0.72f, gc * (0.85f * alpha), n.Kind == 1 ? "X" : (n.Kind == 2 ? "O" : ""));
            }
        }
    }

    private static void DrawTextureFitRotated(SpriteBatch sb, Texture2D tex, float cx, float cy, float targetPx, float rotRad, Color tint)
    {
        float maxSide = Math.Max(1f, Math.Max(tex.Width, tex.Height));
        float s = targetPx / maxSide;
        sb.Draw(tex, new Vector2(cx, cy), null, tint, rotRad, new Vector2(tex.Width / 2f, tex.Height / 2f), s, SpriteEffects.None, 0f);
    }

    private static void DrawAtlasFrameFit(SpriteBatch sb, AtlasFrame f, float cx, float cy, float targetPx, Color tint)
    {
        float maxSide = Math.Max(1f, Math.Max(f.FrameW, f.FrameH));
        float s = targetPx / maxSide;
        DrawFrameCentered(sb, f, cx, cy, s, tint);
    }

    private void DrawArrowGhost(SpriteBatch sb, float cx, float cy, float sz, Color color, string sym = "")
    {
        int x = (int)(cx - sz / 2f);
        int y = (int)(cy - sz / 2f);
        int w = (int)sz;
        DrawRect(sb, x, y, w, w, color * 0.25f);
        DrawRect(sb, x, y, w, 1, color);
        DrawRect(sb, x, y + w - 1, w, 1, color);
        DrawRect(sb, x, y, 1, w, color);
        DrawRect(sb, x + w - 1, y, 1, w, color);
        if (!string.IsNullOrEmpty(sym))
        {
            int fs = Math.Max(11, (int)(sz * 0.45f));
            Vector2 m = MeasureText(sym, fs, 0.55f);
            DrawText(sb, sym, new Vector2(cx - m.X / 2f, cy - m.Y / 2f), color * 2.2f, fs, 0.55f);
        }
    }

    private void DrawBadge(SpriteBatch sb, int x, int y, string text, Color color, int fontSize)
    {
        Vector2 sz = MeasureText(text, fontSize, 0.5f);
        int pw = (int)sz.X + 10;
        int ph = (int)sz.Y + 4;
        DrawBoxOutline(sb, new Rectangle(x, y, pw, ph), color * 0.18f, color * 0.65f);
        DrawText(sb, text, new Vector2(x + 5, y + 2), color, fontSize, 0.5f);
    }

    private void DrawBadgeRight(SpriteBatch sb, int rightEdge, int y, string text, Color color, int fontSize)
    {
        Vector2 sz = MeasureText(text, fontSize, 0.5f);
        int pw = (int)sz.X + 10;
        DrawBadge(sb, rightEdge - pw, y, text, color, fontSize);
    }

    private void DrawThumbnail(SpriteBatch sb, Rectangle box, Texture2D? tex, Color accent, float u)
    {
        DrawBoxOutline(sb, box, Color.Black * 0.55f, accent * 0.4f);
        if (tex != null && !tex.IsDisposed)
        {
            float scale = Math.Min((box.Width - 6f) / Math.Max(1, tex.Width), (box.Height - 6f) / Math.Max(1, tex.Height));
            float dw = tex.Width * scale;
            float dh = tex.Height * scale;
            sb.Draw(tex, new Vector2(box.X + (box.Width - dw) / 2f, box.Y + (box.Height - dh) / 2f),
                null, Color.White, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        }
        else
        {
            int fs = Math.Max(12, (int)(box.Height * 0.30f));
            Vector2 sz = MeasureText("PNG", fs, 0.5f);
            DrawText(sb, "PNG", new Vector2(box.X + (box.Width - sz.X) / 2f, box.Y + (box.Height - sz.Y) / 2f),
                Color.White * 0.25f, fs, 0.5f);
        }
    }

    private void DrawTabButton(SpriteBatch sb, Rectangle r, string label, bool active, Color accent, float u)
    {
        bool hov = r.Contains(_mousePos);
        DrawBoxOutline(sb, r, active ? accent * 0.28f : (hov ? accent * 0.14f : new Color(20, 20, 32)),
            active ? accent : Color.White * 0.16f);
        DrawRect(sb, r.X, r.Bottom - 2, r.Width, 2, active ? accent : Color.White * 0.15f);
        int size = Math.Clamp((int)(r.Height * 0.46f), 14, Sc(22, u));
        Vector2 sz = MeasureText(label, size, 0.62f);
        DrawText(sb, label, new Vector2(r.X + (r.Width - sz.X) / 2f, r.Y + (r.Height - sz.Y) / 2f),
            active ? Color.White : Color.White * 0.6f, size, 0.62f);
    }

    private void DrawButton(SpriteBatch sb, Rectangle r, string label, bool highlighted, Color accent, float u)
    {
        DrawBoxOutline(sb, r, highlighted ? accent * 0.30f : accent * 0.14f,
            accent * (highlighted ? 0.95f : 0.55f));

        int size = Math.Clamp((int)(r.Height * 0.42f), 12, Sc(20, u));
        Vector2 sz = MeasureText(label, size, 0.6f);
        while (size > 11 && sz.X > r.Width - 10 * u && _fontRenderer != null)
        {
            size--;
            sz = _fontRenderer.MeasureString(label, size);
        }
        DrawText(sb, label, new Vector2(r.X + (r.Width - sz.X) / 2f, r.Y + (r.Height - sz.Y) / 2f),
            Color.White * (highlighted ? 1f : 0.9f), size, 0.6f);
    }

    private void DrawBoxOutline(SpriteBatch sb, Rectangle r, Color fill, Color border)
    {
        DrawRect(sb, r.X, r.Y, r.Width, r.Height, fill);
        DrawRect(sb, r.X, r.Y, r.Width, 1, border);
        DrawRect(sb, r.X, r.Bottom - 1, r.Width, 1, border);
        DrawRect(sb, r.X, r.Y, 1, r.Height, border);
        DrawRect(sb, r.Right - 1, r.Y, 1, r.Height, border);
    }

    private static string ShortName(string s, int maxLen)
        => s.Length <= maxLen ? s : s[..Math.Max(3, maxLen - 2)] + "..";

    // Lane colours used for the X/O overlay and the no-style fallback
    private static readonly Color[] PreviewLaneColors =
    {
        new Color(0xC2, 0x4B, 0x99), new Color(0x00, 0xFF, 0xFF),
        new Color(0x12, 0xFA, 0x05), new Color(0xF9, 0x39, 0x3F),
    };

    /// <summary>Info lines for the selected style: (text, dimmed description?).</summary>
    private static List<(string, bool)> DescribeStyle(NoteStyle? style)
    {
        var lines = new List<(string, bool)>();
        if (style == null)
        {
            lines.Add(("Type: Failed to load", false));
            lines.Add(("Check the skin folder's files", true));
            return lines;
        }

        lines.Add((style.NoteSystem == NoteSystemKind.Fmm ? "Type: Funky Maker" : "Type: Codename", false));
        lines.Add(($"Scale: notes {style.NoteScale:0.##}x, strums {style.ReceptorScale:0.##}x", false));

        bool ownNeg = false, ownPos = false;
        for (int lane = 0; lane < 4; lane++)
        {
            ownNeg |= style.NoteFrames[lane, NoteSkins.Negative] != null;
            ownPos |= style.NoteFrames[lane, NoteSkins.Positive] != null;
        }
        string special = (ownNeg, ownPos) switch
        {
            (true, true) => "own images",
            (true, false) => "own negative, tinted positive",
            (false, true) => "tinted negative, own positive",
            _ => "tinted, with X / O overlay",
        };
        lines.Add(($"Negative / positive: {special}", false));

        bool holds = style.HoldTexture != null;
        for (int lane = 0; lane < 4 && !holds; lane++)
            holds = style.HoldPieceFrames[lane] != null;
        lines.Add(($"Holds: {(holds ? "included" : "none")}", false));
        return lines;
    }

    private void DrawPreviewStrum(SpriteBatch sb, NoteStyle? style, int lane, float cx, float cy, float fit)
    {
        if (style?.ReceptorFrames[lane, 0] is List<AtlasFrame> frames && frames.Count > 0)
        {
            float opacity = style.NoteSystem == NoteSystemKind.Fmm ? 0.85f : 0.7f;
            DrawFrameCentered(sb, frames[0], cx, cy, style.ReceptorScale * fit, Color.White * opacity);
            return;
        }
        float w = NoteRenderer.LANE_WIDTH * 0.85f;
        DrawRect(sb, (int)(cx - w * 0.4f), (int)(cy - 20), (int)(w * 0.8f), 40, PreviewLaneColors[lane] * 0.5f);
    }

    private void DrawPreviewNote(SpriteBatch sb, NoteStyle? style, int lane, int skinType, float cx, float cy, float fit)
    {
        if (style?.GetNoteFrame(lane, skinType) is not AtlasFrame f) return;

        bool dedicated = skinType == NoteSkins.Default || style.NoteFrames[lane, skinType] != null;
        Color tint = dedicated || style.NoteSystem == NoteSystemKind.Fmm ? Color.White : style.GetSkinTint(skinType);
        float s = style.NoteScale * fit;
        DrawFrameCentered(sb, f, cx, cy, s, tint);

        if (!dedicated)
            DrawSymbol(sb, skinType == NoteSkins.Negative ? "X" : "O", cx, cy, f.FrameW * s, PreviewLaneColors[lane]);
    }

    private static void DrawFrameCentered(SpriteBatch sb, AtlasFrame f, float cx, float cy, float s, Color color)
    {
        float drawX = cx - f.FrameW * s / 2f + (-f.OffsetX) * s;
        float drawY = cy - f.FrameH * s / 2f + (-f.OffsetY) * s;
        sb.Draw(f.Texture, new Vector2(drawX, drawY), f.Source, color, 0f, Vector2.Zero, s, SpriteEffects.None, 0f);
    }

    private void DrawSymbol(SpriteBatch sb, string symbol, float cx, float cy, float noteW, Color color)
    {
        var baseSize = _font.MeasureUi(symbol);
        float scale = baseSize.X > 0 ? noteW * 0.40f / baseSize.X : 1f;
        var size = baseSize * scale;
        var pos = new Vector2(cx - size.X / 2f, cy - size.Y / 2f);
        float off = scale * 1.5f;
        Color outline = Color.Black * 0.8f;
        foreach (var d in new[] { new Vector2(-off, -off), new Vector2(off, -off), new Vector2(-off, off), new Vector2(off, off) })
            sb.DrawUiString(_font, symbol, pos + d, outline, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
        sb.DrawUiString(_font, symbol, pos, color, 0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }

    private Vector2 MeasureText(string text, int fontSize, float fallbackScale)
        => _fontRenderer != null
            ? _fontRenderer.MeasureString(text, fontSize)
            : _font.MeasureUi(text) * fallbackScale;

    private void DrawText(SpriteBatch sb, string text, Vector2 pos, Color color, int fontSize, float fallbackScale)
    {
        if (_fontRenderer != null)
            _fontRenderer.DrawString(sb, text, pos, color, fontSize);
        else
            sb.DrawUiString(_font, text, pos, color, 0f, Vector2.Zero, fallbackScale, SpriteEffects.None, 0f);
    }

    private void DrawRect(SpriteBatch sb, int x, int y, int w, int h, Color c)
    {
        if (w <= 0 || h <= 0) return;
        sb.Draw(_pixel, new Rectangle(x, y, w, h), c);
    }
}
