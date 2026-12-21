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

    // EDIT / DELETE of the selected skin (player-installed skins only; NoteStyleImporter.Edit.cs).
    // _editCheck is the selected skin mapped to the creator (null = delete-only, _editBlockReason says why).
    /// <summary>The active style was deleted or edited here: Game1 reloads and saves it even without APPLY.</summary>
    public bool ActiveStyleChanged { get; private set; }
    private Rectangle _editBtnRect, _deleteBtnRect;
    private bool _canDelete;
    private NoteStyleImporter.EditSource? _editCheck;
    private string _editBlockReason = "";
    private bool _deleteConfirmOpen;
    private Rectangle _delYesRect, _delNoRect;
    // While the creator edits a skin: the temp copy it works on and the skin's folder name (SAVE replaces it)
    private NoteStyleImporter.EditSource? _editSource;
    private string? _editStyleName;
    private bool IsEditingStyle => _editStyleName != null;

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
        NmvJson,
        VsJson, VsStrumPng, VsStrumXml, VsHoldPng, EngineJson,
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
        /// <summary>Vertical track: the ratio comes from Y (top = 0).</summary>
        public bool Vertical;
        /// <summary>2D area (colour picker square): receives X and Y ratios instead of OnValueRatio.</summary>
        public Action<float, float>? OnValue2D;

        public void Apply(Point p)
        {
            float tx = Math.Clamp((p.X - TrackRect.X) / (float)Math.Max(1, TrackRect.Width), 0f, 1f);
            float ty = Math.Clamp((p.Y - TrackRect.Y) / (float)Math.Max(1, TrackRect.Height), 0f, 1f);
            if (OnValue2D != null) OnValue2D(tx, ty);
            else OnValueRatio(Vertical ? ty : tx);
        }
    }

    private enum CreatorSubView { Files = 0, Properties = 1 }

    private bool _creatorOpen = false;
    private CreatorTab _creatorTab = CreatorTab.AtlasXml;
    private CreatorSubView _creatorSubView = CreatorSubView.Files;
    private int _selectedColorSlot = 0; // 0..3: L/D/U/R, 4: Strum, 5: Bad X, 6: Good O

    // Colour picker (PROPERTIES): saturation/value square + hue bar + hex + quick colours, over the left pane
    // so the live preview stays visible. Edits the selected colour live; CANCEL / Esc restores it.
    private bool _colorPickerOpen;
    private int[]? _cpTarget;
    private readonly int[] _cpOriginal = new int[3];
    private float _cpHue, _cpSat, _cpVal;
    private bool _cpEditingHex;
    private string _cpHexText = "";
    private Rectangle _cpPanelRect, _cpHexRect, _leftPaneRect;
    private Texture2D? _cpSatTex, _cpValTex, _cpHueTex;
#if ANDROID
    private string? _pendingAndroidHex;
#endif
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

    // Atlas XML tab: one section with an engine selector. The slots follow the engine:
    //   Codename: atlas (+ X / O, miss) and skin.json, no JSON slot.
    //   Nightmare Vision: atlas + optional noteskin JSON (colours baked like NMV's RGB shader).
    //   Psych: NOTE_assets atlas, no JSON (arrowRGB / useRGBShader are written into skin.json).
    //   V-Slice: notes atlas + optional noteStrumline atlas, NOTE_hold_assets.png and NoteStyle JSON.
    private enum AtlasEngine { Codename = 0, Nmv = 1, Psych = 2, VSlice = 3 }
    private AtlasEngine _atlasEngine = AtlasEngine.Codename;
    // The engine is detected from the files (DetectAtlasFormat / ResolveAtlasEngine). Only when the atlas
    // format is not recognised does a window over the creator ask which engine it is for (_engineAskOpen);
    // the answer holds for those PNG + XML (_engineOverrideKey).
    private AtlasEngine? _engineOverride;
    private string _engineOverrideKey = "";
    private AtlasEngine _atlasFormatGuess = AtlasEngine.Codename;
    private bool _atlasFormatKnown = true;
    private bool _engineAskOpen;
    private string _engineAskedKey = "";
    private Rectangle _engineAskPanel;
    // WRONG ENGINE? (name row, only once an atlas is in): reopens the question to fix a wrong detection / answer
    private bool _engineAskManual;
    private Rectangle _wrongEngineRect;
    // V-Slice notes.xml: noteLeft / noteDown / … and no FNF-base names (purple0, "purple hold piece").
    // Some FNF-style sheets use staticLeft / pressLeft / confirmLeft for strums, so those don't count.
    private static readonly System.Text.RegularExpressions.Regex VSliceNoteName =
        new(@"name=""note(Left|Down|Up|Right)", System.Text.RegularExpressions.RegexOptions.Compiled);
    private static readonly System.Text.RegularExpressions.Regex FnfBaseName =
        new(@"name=""(purple|blue|green|red)( hold| ?\d)", System.Text.RegularExpressions.RegexOptions.Compiled);
    // FNF base / Codename / Psych sheet names: purple0, arrowLEFT, "left press", "left confirm"
    private static readonly System.Text.RegularExpressions.Regex FnfSheetName =
        new(@"name=""((purple|blue|green|red)( hold| ?\d)|arrow(LEFT|DOWN|UP|RIGHT)|(left|down|up|right) (press|confirm))",
            System.Text.RegularExpressions.RegexOptions.Compiled | System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    private readonly SlotFile _nmvJson = new();
    private NoteStyleImporter.SkinOptions _nmvOpts = NoteStyleImporter.SkinOptions.DefaultForNmv();
    private AtlasSlotCache? _nmvCache;
    private readonly List<Texture2D> _nmvBaked = new();
    private bool _nmvColoring = true;
    private float _nmvJsonNoteScale = 0.7f, _nmvJsonStrumScale = 0.7f;
    private string _nmvBuiltColors = "";
    private float _nmvRebuildWait;

    // Psych / V-Slice: the creator stages the skin folder exactly as CREATE would (StageEngineSkin) and loads
    // it with NoteStyle.LoadFromFolder, so the preview is drawn from what the game's loader produces.
    private NoteStyleImporter.SkinOptions _psychOpts = NoteStyleImporter.SkinOptions.DefaultForPsych();
    private NoteStyleImporter.SkinOptions _vsliceOpts = NoteStyleImporter.SkinOptions.DefaultForVSlice();
    private readonly SlotFile _vsJson = new();
    private readonly SlotFile _vsStrumPng = new(), _vsStrumXml = new();
    private readonly SlotFile _vsHoldPng = new();
    private AtlasSlotCache? _stagedCache;
    private NoteStyle? _stagedStyle;
    private string _stagedKey = "";
    private string _stagedInfo = "";
    private float _stagedWait;
    private float _stagedNoteScale = 0.7f, _stagedStrumScale = 0.7f;

    private bool IsAtlasTab => _creatorTab == CreatorTab.AtlasXml;
    private bool IsNmv => IsAtlasTab && _atlasEngine == AtlasEngine.Nmv;
    private bool IsPsych => IsAtlasTab && _atlasEngine == AtlasEngine.Psych;
    private bool IsVSliceEngine => IsAtlasTab && _atlasEngine == AtlasEngine.VSlice;
    /// <summary>Psych / V-Slice: previewed from a staged folder.</summary>
    private bool IsStagedEngine => IsPsych || IsVSliceEngine;
    /// <summary>Any engine skin created through NoteStyleImporter.CreateEngineSkin (not Codename).</summary>
    private bool IsEngineSkin => IsAtlasTab && _atlasEngine != AtlasEngine.Codename;
    private AtlasSlotCache? MainAtlasCache => IsNmv ? _nmvCache : IsStagedEngine ? _stagedCache : _xmlMainCache;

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
        _deleteConfirmOpen = false;
        ActiveStyleChanged = false;
        NoteStyleImporter.CleanStaleEditCopies();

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
        _deleteConfirmOpen = false;
        ClearAllCreatorSlots();
        EndStyleEdit();
    }

#if !ANDROID
    private bool _devClose;

    internal void DevOpen(string mode)
    {
        string m = (mode ?? "").ToLowerInvariant();
        if (m.StartsWith("skin="))
        {
            // arrows:skin=<name>[+edit][+props][+nearest][+name=<new>][+save][+delete][+deleteyes][+close]: selects a skin by name
            string[] parts = mode!.Substring(5).Split('+');
            int idx = _styles.FindIndex(n => string.Equals(n, parts[0], StringComparison.OrdinalIgnoreCase));
            if (idx < 0) return;
            Selection = idx;
            EnsureSelectionVisible();
            LoadPreview(_styles[idx], _pixel.GraphicsDevice);
            for (int pi = 1; pi < parts.Length; pi++)
            {
                string act = parts[pi].ToLowerInvariant();
                if (act == "edit") StartStyleEdit(_pixel.GraphicsDevice);
                else if (act == "props") _creatorSubView = CreatorSubView.Properties;
                else if (act == "nearest") ActiveOptions.Antialiasing = false;
                else if (act.StartsWith("name=")) _skinName = parts[pi].Substring(5);
                else if (act == "save") SubmitCreate(_pixel.GraphicsDevice);
                else if (act == "delete") AskDeleteStyle();
                else if (act == "deleteyes") DeleteSelectedStyle(_pixel.GraphicsDevice);
                else if (act == "close") _devClose = true; // leaves the menu on the next Update, like BACK
            }
            return;
        }
        if (m.StartsWith("xml"))
        {
            OpenCreator();
            _creatorTab = CreatorTab.AtlasXml;
            _atlasEngine = m.Contains("nmv") ? AtlasEngine.Nmv
                : m.Contains("psych") ? AtlasEngine.Psych
                : m.Contains("vslice") ? AtlasEngine.VSlice
                : AtlasEngine.Codename;
            if (m.Contains("props")) _creatorSubView = CreatorSubView.Properties;
            // xml-<nmv|psych|vslice>-demo + FMP_DEMO_DIR=<skin folder>: that engine's files from the folder
            string? demoDir = Environment.GetEnvironmentVariable("FMP_DEMO_DIR");
            if (m.Contains("demo") && _atlasEngine != AtlasEngine.Codename && !string.IsNullOrEmpty(demoDir)) DevLoadEngineDemo(demoDir);
            else if (m.Contains("demo")) DevLoadDemo(fmm: false);
            if (m.Contains("answer") && _engineAskOpen) AnswerEngineQuestion(AtlasEngine.Psych); // answers the engine question
            if (m.Contains("wrong")) OpenWrongEngineQuestion(); // presses WRONG ENGINE?
            if (m.Contains("nearest")) ActiveOptions.Antialiasing = false; // Arrow Filter = PIXEL
            else if (m.Contains("bilinear")) ActiveOptions.Antialiasing = true; // Arrow Filter = BILINEAR
            if (m.Contains("picker")) { _creatorSubView = CreatorSubView.Properties; OpenColorPicker(); }
            if (m.Contains("create")) SubmitCreate(_pixel.GraphicsDevice); // presses CREATE (check the import)
        }
        else if (m.StartsWith("fmm") || m == "addfmm")
        {
            OpenCreator();
            _creatorTab = CreatorTab.Fmm;
            if (m.Contains("props")) _creatorSubView = CreatorSubView.Properties;
            if (m.Contains("demo")) DevLoadDemo(fmm: true);
            if (m.Contains("picker")) { _creatorSubView = CreatorSubView.Properties; OpenColorPicker(); }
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

    private void DevLoadEngineDemo(string dir)
    {
        var gd = _pixel.GraphicsDevice;
        dir = dir.Trim().Trim('"');
        if (!Directory.Exists(dir)) return;
        var pngs = Directory.GetFiles(dir, "*.png", SearchOption.AllDirectories);
        string? FindPng(string stem)
        {
            foreach (string p in pngs)
                if (string.Equals(Path.GetFileNameWithoutExtension(p), stem, StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }
        bool AssignPair(SlotFile png, SlotFile xml, string? path)
        {
            if (path == null || !File.Exists(Path.ChangeExtension(path, ".xml"))) return false;
            TryDevAssign(png, path, true, gd);
            TryDevAssign(xml, Path.ChangeExtension(path, ".xml"), false, gd);
            return true;
        }

        if (_atlasEngine == AtlasEngine.VSlice)
        {
            AssignPair(_xmlMainPng, _xmlMainXml, FindPng("notes"));
            AssignPair(_vsStrumPng, _vsStrumXml, FindPng("noteStrumline"));
            if (FindPng("NOTE_hold_assets") is { } hold) TryDevAssign(_vsHoldPng, hold, true, gd);
            if (VSliceNoteSkin.FindVSliceJson(dir) is { } vsJson) TryDevAssign(_vsJson, vsJson, false, gd);
        }
        else if (!AssignPair(_xmlMainPng, _xmlMainXml, FindPng("NOTE_assets")))
        {
            foreach (string png in pngs)
                if (AssignPair(_xmlMainPng, _xmlMainXml, png)) break;
        }

        if (_atlasEngine == AtlasEngine.Nmv && NightmareVisionNoteSkin.FindSkinJson(dir) is { } json)
            TryDevAssign(_nmvJson, json, false, gd);
        _nmvOpts = NmvDefaultOptions();
        _psychOpts = NoteStyleImporter.SkinOptions.DefaultForPsych();
        _vsliceOpts = NoteStyleImporter.SkinOptions.DefaultForVSlice();
        _skinName = _atlasEngine switch
        {
            AtlasEngine.Nmv => "NMV Demo",
            AtlasEngine.Psych => "Psych Demo",
            _ => "VSlice Demo",
        };
        RebuildXmlCaches();
        ResolveAtlasEngine();
        if (IsStagedEngine) RebuildStagedPreview(StagedKey()); // build now so a screenshot shows it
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
        RefreshManageInfo(styleName);
    }

    /// <summary>Whether the selected skin can be deleted / edited (file names and JSON only: cheap).</summary>
    private void RefreshManageInfo(string styleName)
    {
        _canDelete = NoteStyleImporter.UserStyleFolder(styleName) != null;
        _editCheck = NoteStyleImporter.AnalyzeForEdit(styleName, _previewStyle, out _editBlockReason);
    }

    public void Update(KeyboardState kb, KeyboardState prevKb, GraphicsDevice graphicsDevice)
    {
        if (!IsActive) return;

        float dt = Math.Clamp((float)_frameClock.Elapsed.TotalSeconds, 0f, 0.2f);
        _frameClock.Restart();
        _cursorBlink += dt;
        _previewTime = (_previewTime + dt) % 4.8f;
        _nmvRebuildWait = Math.Max(0f, _nmvRebuildWait - dt);
        _stagedWait = Math.Max(0f, _stagedWait - dt);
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

        var readyHex = Interlocked.Exchange(ref _pendingAndroidHex, null);
        if (readyHex != null)
        {
            if (!TryApplyPickerHex(readyHex))
                SetStatus("Use 6 hex digits, e.g. C24B99", isError: true, duration: 3f);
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

#if !ANDROID
        if (_devClose) { _devClose = false; Close(); return; }
#endif

        if (_deleteConfirmOpen)
        {
            UpdateDeleteConfirm(kb, prevKb, justClicked, graphicsDevice);
            return;
        }

        _hoverAddBtn = _addBtnRect.Contains(_mousePos);
        if ((justClicked && _hoverAddBtn) || (kb.IsKeyDown(Keys.I) && !prevKb.IsKeyDown(Keys.I)))
        {
            OpenCreator();
            return;
        }
        if (justClicked && _editBtnRect.Contains(_mousePos)) { StartStyleEdit(graphicsDevice); return; }
        if (justClicked && _deleteBtnRect.Contains(_mousePos)) { AskDeleteStyle(); return; }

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
        CloseColorPicker(cancel: false);
        _creatorOpen = false;
        _editingName = false;
        TextEntry.Capturing = false;
        TextEntry.Clear();
        ClearAllCreatorSlots();
        EndStyleEdit();
        SyncAllInput();
    }

    // ── EDIT / DELETE of the selected skin ───────────────────────────────────

    private void AskDeleteStyle()
    {
        if (!_canDelete)
        {
            SetStatus("Skins that come with the game can't be deleted", isError: true, duration: 3.5f);
            return;
        }
        _deleteConfirmOpen = true;
        SyncAllInput();
    }

    private void UpdateDeleteConfirm(KeyboardState kb, KeyboardState prevKb, bool justClicked, GraphicsDevice gd)
    {
        _touch.Sync();
        bool back = (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape)) ||
                    (PointerInput.IsTouch && kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back));
        if (back) { _deleteConfirmOpen = false; SyncAllInput(); return; }
        if (!justClicked) return;
        if (_delYesRect.Contains(_mousePos)) { _deleteConfirmOpen = false; DeleteSelectedStyle(gd); }
        else if (_delNoRect.Contains(_mousePos)) { _deleteConfirmOpen = false; SyncAllInput(); }
    }

    private void DeleteSelectedStyle(GraphicsDevice gd)
    {
        if (Selection < 0 || Selection >= _styles.Count) return;
        string name = _styles[Selection];
        if (!NoteStyleImporter.DeleteStyle(name, out string error))
        {
            SetStatus(error, isError: true, duration: 5f);
            SyncAllInput();
            return;
        }
        bool wasActive = string.Equals(Game1.NoteStyleName, name, StringComparison.OrdinalIgnoreCase);
        if (wasActive)
        {
            Game1.NoteStyleName = DefaultMods.NoteStyleName;
            ActiveStyleChanged = true;
        }
        _previewStyle = null;
        _styles = NoteStyle.GetAvailableStyles();
        Selection = Math.Clamp(Selection, 0, _styles.Count - 1);
        EnsureSelectionVisible();
        LoadPreview(_styles[Selection], gd);
        SetStatus(wasActive ? $"Deleted '{name}' (now using {DefaultMods.NoteStyleName})" : $"Deleted '{name}'",
            isError: false, duration: 4.5f);
        SyncAllInput();
    }

    /// <summary>
    /// EDIT: the creator opens on a copy of the skin (NoteStyleImporter.PrepareEdit) with its files in the slots
    /// and its skin.json in PROPERTIES; SAVE replaces the skin (same name unless renamed). Only offered when
    /// AnalyzeForEdit mapped every file of the folder.
    /// </summary>
    private void StartStyleEdit(GraphicsDevice gd)
    {
        if (_editCheck == null)
        {
            SetStatus(_canDelete ? $"Can't edit: {_editBlockReason}" : "Skins that come with the game can't be edited",
                isError: true, duration: 4.5f);
            return;
        }
        // read again: the folder may have changed since it was selected
        var check = NoteStyleImporter.AnalyzeForEdit(_editCheck.StyleName, _previewStyle, out string reason);
        if (check == null)
        {
            SetStatus($"Can't edit: {reason}", isError: true, duration: 4.5f);
            return;
        }
        NoteStyleImporter.EditSource edit;
        try { edit = NoteStyleImporter.PrepareEdit(check); }
        catch (Exception ex)
        {
            SetStatus($"Could not copy the skin: {ex.Message}", isError: true, duration: 5f);
            return;
        }

        ClearAllCreatorSlots();
        EndStyleEdit();
        OpenCreator();
        _editSource = edit;
        _editStyleName = edit.StyleName;
        _skinName = edit.StyleName;
        LoadEditIntoCreator(edit, gd);
    }

    private void LoadEditIntoCreator(NoteStyleImporter.EditSource e, GraphicsDevice gd)
    {
        void Put(SlotFile slot, string? path, bool image)
        {
            if (path != null && File.Exists(path)) AssignSlot(slot, path, Path.GetFileName(path), image, gd);
        }

        if (e.Kind == NoteStyleImporter.EditKind.Fmm)
        {
            _creatorTab = CreatorTab.Fmm;
            Put(_fmmNote, e.FmmNote, true);
            Put(_fmmGood, e.FmmGood, true);
            Put(_fmmBad, e.FmmBad, true);
            Put(_fmmTrail, e.FmmTrail, true);
            Put(_fmmEnd, e.FmmEnd, true);
            foreach (string m in e.MissSounds) _fmmMissList.Add(new SlotFile { Path = m, DisplayName = Path.GetFileName(m) });
            _fmmOpts = e.Options;
        }
        else
        {
            _creatorTab = CreatorTab.AtlasXml;
            Put(_xmlMainPng, e.MainPng, true);
            Put(_xmlMainXml, e.MainXml, false);
            Put(_xmlNegPng, e.NegativePng, true);
            Put(_xmlNegXml, e.NegativeXml, false);
            Put(_xmlPosPng, e.PositivePng, true);
            Put(_xmlPosXml, e.PositiveXml, false);
            foreach (string m in e.MissSounds) _xmlMissList.Add(new SlotFile { Path = m, DisplayName = Path.GetFileName(m) });

            AtlasEngine engine = e.Kind switch
            {
                NoteStyleImporter.EditKind.NightmareVision => AtlasEngine.Nmv,
                NoteStyleImporter.EditKind.Psych => AtlasEngine.Psych,
                NoteStyleImporter.EditKind.VSlice => AtlasEngine.VSlice,
                _ => AtlasEngine.Codename,
            };
            if (engine == AtlasEngine.Nmv) Put(_nmvJson, e.SkinJson, false);
            if (engine == AtlasEngine.VSlice)
            {
                Put(_vsJson, e.SkinJson, false);
                Put(_vsStrumPng, e.StrumPng, true);
                Put(_vsStrumXml, e.StrumXml, false);
                Put(_vsHoldPng, e.HoldPng, true);
            }
            switch (engine)
            {
                case AtlasEngine.Nmv: _nmvOpts = e.Options; break;
                case AtlasEngine.Psych: _psychOpts = e.Options; break;
                case AtlasEngine.VSlice: _vsliceOpts = e.Options; break;
                default: _xmlOpts = e.Options; break;
            }
            // The engine the game loads it as: no question (WRONG ENGINE? can still change it)
            _engineOverride = engine;
            _engineOverrideKey = MainAtlasKey;
            _engineAskedKey = MainAtlasKey;
            RebuildXmlCaches();
            if (IsStagedEngine) RebuildStagedPreview(StagedKey());
        }
        _previewTime = 0.72f;
        SetStatus($"Editing '{e.StyleName}': SAVE replaces it", isError: false, duration: 4f);
    }

    /// <summary>Leaves edit mode and deletes the temporary copy the creator was editing.</summary>
    private void EndStyleEdit()
    {
        NoteStyleImporter.DiscardEdit(_editSource);
        _editSource = null;
        _editStyleName = null;
    }

    /// <summary>A hand-written config.json of the edited skin, kept while its atlas is not replaced.</summary>
    private string? KeptManualConfig()
        => _editSource?.ManualConfig != null && _creatorTab == CreatorTab.AtlasXml && _xmlMainXml.Path == _editSource.MainXml
            ? _editSource.ManualConfig
            : null;

    private void UpdateCreator(KeyboardState kb, KeyboardState prevKb, bool justClicked, GraphicsDevice graphicsDevice)
    {
        _touch.Sync();
        ResolveAtlasEngine();

        // Lane colours edited in PROPERTIES re-bake the NMV preview (at most ~8 times a second while dragging)
        if (_nmvCache != null && _nmvRebuildWait <= 0f && NmvColorKey() != _nmvBuiltColors)
        {
            RebuildNmvCache();
            _nmvRebuildWait = 0.12f;
        }
        // Psych / V-Slice preview: re-staged when the files, the engine or (Psych) the baked lane colours change
        string stagedKey = StagedKey();
        if (stagedKey != _stagedKey && (_stagedCache == null || _stagedWait <= 0f))
        {
            RebuildStagedPreview(stagedKey);
            _stagedWait = 0.35f;
        }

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

        if (_cpEditingHex)
        {
            foreach (char c in TextEntry.Drain())
                if (Uri.IsHexDigit(c) && _cpHexText.Length < 6) _cpHexText += char.ToUpperInvariant(c);
            if (kb.IsKeyDown(Keys.Back) && !prevKb.IsKeyDown(Keys.Back) && _cpHexText.Length > 0)
                _cpHexText = _cpHexText[..^1];
            bool enter = kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter);
            bool esc = kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape);
            if (enter || esc || (justClicked && !_cpHexRect.Contains(_mousePos)))
            {
                if (!esc && _cpHexText.Length > 0 && !TryApplyPickerHex(_cpHexText))
                    SetStatus("Use 6 hex digits, e.g. C24B99", isError: true, duration: 3f);
                _cpEditingHex = false;
                TextEntry.Capturing = false;
                if (!justClicked) return; // a click falls through to what it hit
            }
            else return;
        }

        if (_engineAskOpen)
        {
            if (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape))
            {
                // Reopened with WRONG ENGINE?: Esc keeps the current engine; first question: Codename
                if (_engineAskManual) { _engineAskOpen = false; _engineAskManual = false; }
                else AnswerEngineQuestion(AtlasEngine.Codename);
                return;
            }
            if (justClicked)
                foreach (var hb in _creatorHits)
                    if (hb.Rect.Contains(_mousePos)) { hb.OnActivate(); break; }
            return; // the question owns the input until it is answered
        }

        if (kb.IsKeyDown(Keys.Escape) && !prevKb.IsKeyDown(Keys.Escape))
        {
            if (_colorPickerOpen) CloseColorPicker(cancel: true);
            else CloseCreator();
            return;
        }
        if (_colorPickerOpen && kb.IsKeyDown(Keys.Enter) && !prevKb.IsKeyDown(Keys.Enter))
        {
            CloseColorPicker(cancel: false);
            return;
        }
        if (!_colorPickerOpen && !IsEditingStyle && kb.IsKeyDown(Keys.Tab) && !prevKb.IsKeyDown(Keys.Tab))
        {
            _creatorTab = (CreatorTab)(((int)_creatorTab + 1) % 3);
            return;
        }

        // Continuous slider dragging for skin.json sliders and the colour picker
        if (_prevInputMs.LeftButton == ButtonState.Pressed && _activeSlider != null)
        {
            _activeSlider.Apply(_mousePos);
            return;
        }
        if (_prevInputMs.LeftButton != ButtonState.Pressed)
            _activeSlider = null;

        if (!justClicked) return;

        if (_colorPickerOpen)
        {
            // While open, the picker owns the input (DrawColorPicker rebuilt the hit lists with its own items)
            foreach (var sl in _creatorSliders)
            {
                var grab = new Rectangle(sl.TrackRect.X - 6, sl.TrackRect.Y - 6, sl.TrackRect.Width + 12, sl.TrackRect.Height + 12);
                if (grab.Contains(_mousePos)) { _activeSlider = sl; sl.Apply(_mousePos); return; }
            }
            foreach (var hb in _creatorHits)
                if (hb.Rect.Contains(_mousePos)) { hb.OnActivate(); return; }
            if (!_cpPanelRect.Contains(_mousePos)) CloseColorPicker(cancel: false); // tap outside = done
            return;
        }

        if (_creatorBackRect.Contains(_mousePos)) { CloseCreator(); return; }
        if (_creatorCreateRect.Contains(_mousePos)) { SubmitCreate(graphicsDevice); return; }
        if (!IsEditingStyle) // editing keeps the skin's own section
        {
            if (_tabXmlRect.Contains(_mousePos)) { _creatorTab = CreatorTab.AtlasXml; return; }
            if (_tabFmmRect.Contains(_mousePos)) { _creatorTab = CreatorTab.Fmm; return; }
            if (_tabOsuRect.Contains(_mousePos)) { _creatorTab = CreatorTab.Osu; return; }
        }
        if (_wrongEngineRect.Contains(_mousePos)) { OpenWrongEngineQuestion(); return; }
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
                sl.Apply(_mousePos);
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
        PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml or PickTarget.VsStrumXml =>
            ("Sparrow XML (*.xml)\0*.XML;*.xml\0All Files (*.*)\0*.*\0\0", "Select Sparrow Atlas XML (.xml)"),
        PickTarget.XmlMissAudio or PickTarget.FmmMissAudio or PickTarget.OsuMissAudio =>
            ("Audio (*.ogg;*.wav;*.mp3)\0*.OGG;*.ogg;*.WAV;*.wav;*.MP3;*.mp3\0All Files (*.*)\0*.*\0\0", "Select Miss Sound"),
        PickTarget.NmvJson =>
            ("Nightmare Vision noteskin (*.json)\0*.JSON;*.json\0All Files (*.*)\0*.*\0\0", "Select Nightmare Vision noteskin JSON (data/noteskins)"),
        PickTarget.EngineJson =>
            ("Skin JSON (*.json)\0*.JSON;*.json\0All Files (*.*)\0*.*\0\0", "Select an NMV noteskin or V-Slice NoteStyle JSON"),
        PickTarget.VsJson =>
            ("V-Slice NoteStyle (*.json)\0*.JSON;*.json\0All Files (*.*)\0*.*\0\0", "Select V-Slice NoteStyle JSON (data/notestyles)"),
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
        if (target is PickTarget.NmvJson or PickTarget.VsJson or PickTarget.EngineJson)
        {
            if (!string.Equals(ext, ".json", StringComparison.OrdinalIgnoreCase))
            {
                SetStatus("Please select a .json file.", isError: true, duration: 4.0f);
                return;
            }
            // One JSON slot: its content says the engine (V-Slice NoteStyle has "assets", NMV noteskin its keys)
            AtlasEngine? kind = ClassifyEngineJson(path);
            if (kind == null)
            {
                SetStatus("This JSON is not an NMV noteskin or a V-Slice NoteStyle.", isError: true, duration: 4.5f);
                return;
            }
            _engineOverride = null;
            if (kind == AtlasEngine.VSlice)
            {
                _nmvJson.Clear();
                AssignSlot(_vsJson, path, displayName, isImage: false, gd);
            }
            else
            {
                _vsJson.Clear();
                AssignSlot(_nmvJson, path, displayName, isImage: false, gd);
                _nmvOpts.NoteColors = NmvDefaultOptions().NoteColors; // the JSON's arrowRGB lane colours
            }
            RebuildXmlCaches();
            SetStatus($"Loaded {displayName}", isError: false, duration: 2.5f);
            return;
        }
        if (target is PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml or PickTarget.VsStrumXml)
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
        AssignSlot(slot, path, displayName, isImage: target is not (PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml or PickTarget.VsStrumXml or PickTarget.XmlMissAudio or PickTarget.FmmMissAudio), gd);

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
        DetectAtlasFormat();
        UpdateEngineQuestion();
        ResolveAtlasEngine();
        RebuildNmvCache();
        _stagedKey = "\0"; // re-stage on the next Update (a re-picked file may keep its path)
        _stagedWait = 0f;
    }

    private string NmvColorKey()
    {
        var sb = new System.Text.StringBuilder(32);
        foreach (var c in _nmvOpts.NoteColors) sb.Append(c[0]).Append(',').Append(c[1]).Append(',').Append(c[2]).Append(';');
        return sb.ToString();
    }

    /// <summary>NMV defaults with the lane colours (arrowRGB r) of the picked noteskin JSON, if any.</summary>
    private NoteStyleImporter.SkinOptions NmvDefaultOptions()
    {
        var opts = NoteStyleImporter.SkinOptions.DefaultForNmv();
        var rgb = NightmareVisionNoteSkin.ReadArrowRgb(_nmvJson.HasFile ? _nmvJson.Path : null);
        for (int lane = 0; lane < 4; lane++)
            opts.NoteColors[lane] = new[] { (int)rgb[lane, 0].R, rgb[lane, 0].G, rgb[lane, 0].B };
        return opts;
    }

    private void DisposeNmvCache()
    {
        foreach (var t in _nmvBaked)
            try { if (!t.IsDisposed) t.Dispose(); } catch { }
        _nmvBaked.Clear();
        _nmvCache = null;
    }

    /// <summary>
    /// Builds the Nightmare Vision preview from the Normal PNG + XML and the optional noteskin JSON:
    /// NightmareVisionNoteSkin applies the JSON's animation names and bakes the RGB shader colours
    /// (lane colours from PROPERTIES), so the preview shows what the game will draw.
    /// </summary>
    private void RebuildNmvCache()
    {
        DisposeNmvCache();
        _nmvBuiltColors = NmvColorKey();
        var tex = _xmlMainPng.Preview;
        if (tex == null || tex.IsDisposed || !_xmlMainXml.HasFile) return;

        var main = new Color[4];
        for (int lane = 0; lane < 4; lane++)
        {
            var c = _nmvOpts.NoteColors[lane];
            main[lane] = new Color(c[0], c[1], c[2]);
        }
        var style = NightmareVisionNoteSkin.BuildPreview(_nmvJson.HasFile ? _nmvJson.Path : null, tex, _xmlMainXml.Path!,
            main, _pixel.GraphicsDevice, out _nmvColoring);
        var cache = new AtlasSlotCache();
        if (style == null)
        {
            cache.Error = "Could not read the atlas / JSON";
            _nmvCache = cache;
            return;
        }

        _nmvJsonNoteScale = style.NoteScale;
        _nmvJsonStrumScale = style.ReceptorScale;
        void Own(AtlasFrame? f)
        {
            if (f != null && f.Texture != tex && !_nmvBaked.Contains(f.Texture)) _nmvBaked.Add(f.Texture);
        }
        static AtlasFrame? FirstOf(List<AtlasFrame>? list) => list != null && list.Count > 0 ? list[0] : null;
        for (int lane = 0; lane < 4; lane++)
        {
            cache.NoteFrames[lane] = style.NoteFrames[lane, 0];
            cache.HoldPieceFrames[lane] = style.HoldPieceFrames[lane];
            cache.HoldEndFrames[lane] = style.HoldEndFrames[lane];
            cache.StrumFrames[lane] = FirstOf(style.ReceptorFrames[lane, 0]);
            cache.PressFrames[lane] = FirstOf(style.ReceptorFrames[lane, 1]);
            cache.ConfirmFrames[lane] = FirstOf(style.ReceptorFrames[lane, 2]);
            for (int s = 0; s < 3; s++)
                if (style.ReceptorFrames[lane, s] is { } frames)
                    foreach (var f in frames) Own(f);
            Own(cache.NoteFrames[lane]);
            Own(cache.HoldPieceFrames[lane]);
            Own(cache.HoldEndFrames[lane]);
        }
        cache.FrameCount = _xmlMainCache?.FrameCount ?? 0; // same PNG + XML
        _nmvCache = cache;
    }

    /// <summary>
    /// What the main atlas looks like: V-Slice note names (noteLeft … without FNF-base purple / hold piece),
    /// a Psych RGB mask sheet (PsychNoteSkin.IsRgbMaskNotes), or else a coloured FNF / Codename sheet.
    /// NMV atlases are Psych-style sheets with the same names: NMV is only told apart by its JSON.
    /// Runs when files change (it reads the XML and the note pixels), not every frame.
    /// </summary>
    private void DetectAtlasFormat()
    {
        _atlasFormatGuess = AtlasEngine.Codename;
        _atlasFormatKnown = true;
        if (!_xmlMainXml.HasFile) return;
        _atlasFormatKnown = false;
        try
        {
            string xml = File.ReadAllText(_xmlMainXml.Path!);
            if (VSliceNoteName.IsMatch(xml) && !FnfBaseName.IsMatch(xml))
            {
                _atlasFormatGuess = AtlasEngine.VSlice;
                _atlasFormatKnown = true;
            }
            else if (_xmlMainCache != null && _xmlMainCache.Error == null && PsychNoteSkin.IsRgbMaskNotes(_xmlMainCache.NoteFrames))
            {
                _atlasFormatGuess = AtlasEngine.Psych;
                _atlasFormatKnown = true;
            }
            else if (FnfSheetName.IsMatch(xml))
            {
                _atlasFormatKnown = true; // coloured FNF-base sheet → Codename
            }
        }
        catch { /* unreadable: unknown */ }
    }

    private string MainAtlasKey => (_xmlMainPng.Path ?? "") + "|" + (_xmlMainXml.Path ?? "");

    /// <summary>After a pick: forget an answer given for other files, and ask when the format is unknown.</summary>
    private void UpdateEngineQuestion()
    {
        string key = MainAtlasKey;
        if (_engineOverride != null && _engineOverrideKey != key) _engineOverride = null;
        bool jsonDecides = _vsJson.Path != null || _nmvJson.Path != null || _vsStrumPng.Path != null || _vsHoldPng.Path != null;
        if (!_atlasFormatKnown && _xmlMainPng.HasFile && _xmlMainXml.HasFile && !jsonDecides
            && _engineOverride == null && _engineAskedKey != key)
        {
            _engineAskedKey = key;
            CloseColorPicker(cancel: false);
            _engineAskOpen = true;
        }
    }

    private void AnswerEngineQuestion(AtlasEngine engine)
    {
        _engineAskOpen = false;
        _engineAskManual = false;
        _engineOverride = engine;
        _engineOverrideKey = MainAtlasKey;
        ResolveAtlasEngine();
        SetStatus($"Engine: {EngineDisplayName(engine)}", isError: false, duration: 3f);
    }

    /// <summary>
    /// "Which engine is this skin for?" over the whole creator, shown only when DetectAtlasFormat did not
    /// recognise the atlas. Four large buttons (touch friendly); Esc / Back = Codename.
    /// </summary>
    private void DrawEngineQuestion(SpriteBatch sb, int sw, int sh, float u)
    {
        DrawRect(sb, 0, 0, sw, sh, Color.Black * 0.72f);
        int pad = Math.Clamp(Sc(18, u), 12, Sc(24, u));
        int gap = Math.Clamp(Sc(12, u), 8, Sc(16, u));
        int titleF = Math.Clamp((int)(sh * 0.032f), 16, Sc(28, u));
        int subF = Math.Clamp((int)(sh * 0.020f), 12, Sc(18, u));
        int btnH = Math.Clamp(Sc(92, u), 70, Sc(120, u));
        int pw = Math.Min(sw - pad * 2, Sc(820, u));
        int autoH = _engineAskManual ? Math.Clamp(Sc(46, u), 36, Sc(56, u)) : 0;
        int ph = pad * 3 + titleF + subF * 2 + 10 + btnH * 2 + gap + subF + 8 + (autoH > 0 ? autoH + gap : 0);
        var panel = new Rectangle((sw - pw) / 2, Math.Max(pad, (sh - ph) / 2), pw, Math.Min(ph, sh - pad * 2));
        _engineAskPanel = panel;
        DrawBoxOutline(sb, panel, new Color(16, 18, 30), Color.White * 0.35f);

        int ty = panel.Y + pad;
        DrawText(sb, "WHICH ENGINE IS THIS SKIN FOR?", new Vector2(panel.X + pad, ty), Color.White, titleF, 0.7f);
        ty += titleF + 6;
        string line1 = _engineAskManual
            ? $"Now: {EngineDisplayName(_atlasEngine)} ({(_engineOverride != null ? "chosen" : "detected")}) for {ShortName(_xmlMainXml.DisplayName, 28)}."
            : $"The format of {ShortName(_xmlMainXml.DisplayName, 34)} was not recognised.";
        DrawText(sb, line1, new Vector2(panel.X + pad, ty), Color.White * 0.6f, subF, 0.52f);
        ty += subF + 4;
        DrawText(sb, _engineAskManual ? "Pick the right engine:" : "Pick the engine it was made for:",
            new Vector2(panel.X + pad, ty), Color.White * 0.6f, subF, 0.52f);
        ty += subF + pad;

        (AtlasEngine Engine, string Name, string Info)[] options =
        {
            (AtlasEngine.Codename, "CODENAME ENGINE", "Coloured FNF-style atlas"),
            (AtlasEngine.Nmv, "NIGHTMARE VISION", "RGB-shader atlas + noteskin JSON"),
            (AtlasEngine.Psych, "PSYCH ENGINE", "NOTE_assets with arrowRGB colours"),
            (AtlasEngine.VSlice, "V-SLICE", "notes, strumline, hold sheet, NoteStyle"),
        };
        int bw = (panel.Width - pad * 2 - gap) / 2;
        for (int i = 0; i < options.Length; i++)
        {
            var opt = options[i];
            var r = new Rectangle(panel.X + pad + (i % 2) * (bw + gap), ty + (i / 2) * (btnH + gap), bw, btnH);
            Color acc = EngineAccent(opt.Engine);
            bool hov = r.Contains(_mousePos);
            bool current = _engineAskManual && opt.Engine == _atlasEngine;
            DrawBoxOutline(sb, r, hov || current ? acc * 0.28f : acc * 0.12f, hov || current ? acc : acc * 0.6f);
            if (current)
            {
                DrawBoxOutline(sb, new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4), Color.Transparent, acc);
                DrawBadgeRight(sb, r.Right - 8, r.Y + 6, "CURRENT", acc, Math.Max(10, subF - 2));
            }
            int nameF = Math.Clamp((int)(sh * 0.026f), 14, Sc(22, u));
            Vector2 nsz = MeasureText(opt.Name, nameF, 0.62f);
            Vector2 isz = MeasureText(opt.Info, subF, 0.5f);
            float blockH = nsz.Y + 6 + isz.Y;
            float by = r.Y + (r.Height - blockH) / 2f;
            DrawText(sb, opt.Name, new Vector2(r.X + (r.Width - nsz.X) / 2f, by), acc, nameF, 0.62f);
            DrawText(sb, opt.Info, new Vector2(r.X + (r.Width - isz.X) / 2f, by + nsz.Y + 6), Color.White * 0.65f, subF, 0.5f);
            var engine = opt.Engine;
            _creatorHits.Add(new HitBox { Rect = r, OnActivate = () => AnswerEngineQuestion(engine) });
        }
        if (autoH > 0)
        {
            // Back to detection: what AUTO would pick from the files
            var autoRect = new Rectangle(panel.X + pad, ty + btnH * 2 + gap * 2, panel.Width - pad * 2, autoH);
            string autoLabel = _atlasFormatKnown || AutoAtlasEngine() != _atlasFormatGuess
                ? $"AUTO-DETECT ({EngineDisplayName(AutoAtlasEngine())})"
                : "AUTO-DETECT (format not recognised: Codename)";
            DrawButton(sb, autoRect, autoLabel, autoRect.Contains(_mousePos), Color.White * 0.6f, u);
            _creatorHits.Add(new HitBox { Rect = autoRect, OnActivate = UseAutoEngine });
        }
        string foot = _engineAskManual
            ? (PointerInput.IsTouch ? "Back = keep current" : "Esc = keep current")
            : (PointerInput.IsTouch ? "Back = Codename" : "Esc = Codename");
        Vector2 fsz = MeasureText(foot, subF, 0.5f);
        DrawText(sb, foot, new Vector2(panel.Right - pad - fsz.X, panel.Bottom - pad / 2f - fsz.Y), Color.White * 0.4f, subF, 0.5f);
    }

    /// <summary>The engine in use: the forced one, else a picked JSON / V-Slice slot, else the atlas format.</summary>
    private void ResolveAtlasEngine()
    {
        _atlasEngine = _engineOverride is AtlasEngine forced && _engineOverrideKey == MainAtlasKey ? forced : AutoAtlasEngine();
    }

    /// <summary>What AUTO picks: a V-Slice JSON / strumline / hold slot, else an NMV JSON, else the atlas format.</summary>
    private AtlasEngine AutoAtlasEngine()
    {
        if (_vsJson.Path != null || _vsStrumPng.Path != null || _vsStrumXml.Path != null || _vsHoldPng.Path != null)
            return AtlasEngine.VSlice;
        if (_nmvJson.Path != null) return AtlasEngine.Nmv;
        return _atlasFormatGuess;
    }

    private void OpenWrongEngineQuestion()
    {
        CloseColorPicker(cancel: false);
        _engineAskManual = true;
        _engineAskOpen = true;
    }

    /// <summary>Back to detection (the AUTO button of the reopened question).</summary>
    private void UseAutoEngine()
    {
        _engineAskOpen = false;
        _engineAskManual = false;
        _engineOverride = null;
        ResolveAtlasEngine();
        SetStatus($"Engine: {EngineDisplayName(_atlasEngine)} (auto)", isError: false, duration: 3f);
    }

    private static AtlasEngine? ClassifyEngineJson(string path)
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Object)
                return AtlasEngine.VSlice;
            foreach (string key in new[] { "noteAnimations", "receptorAnimations", "noteTexture", "arrowRGB", "inGameColoring", "noteSplashAnimations" })
                if (root.TryGetProperty(key, out _)) return AtlasEngine.Nmv;
        }
        catch { }
        return null;
    }

    private static string EngineDisplayName(AtlasEngine e) => e switch
    {
        AtlasEngine.Nmv => "Nightmare Vision",
        AtlasEngine.Psych => "Psych Engine",
        AtlasEngine.VSlice => "V-Slice",
        _ => "Codename",
    };

    private NoteStyleImporter.AtlasEngineKind EngineKind => _atlasEngine switch
    {
        AtlasEngine.Nmv => NoteStyleImporter.AtlasEngineKind.NightmareVision,
        AtlasEngine.Psych => NoteStyleImporter.AtlasEngineKind.Psych,
        AtlasEngine.VSlice => NoteStyleImporter.AtlasEngineKind.VSlice,
        _ => NoteStyleImporter.AtlasEngineKind.Codename,
    };

    private static string? PathIfAny(SlotFile f) => f.HasFile ? f.Path : null;

    /// <summary>
    /// The slots of the selected engine. For the preview, X / O are left out (the preview draws them from
    /// their own atlases) and sizes stay Auto, so the loaded style reports the skin's own scales.
    /// </summary>
    private NoteStyleImporter.EngineSlots BuildEngineSlots(bool forPreview)
    {
        bool vs = _atlasEngine == AtlasEngine.VSlice;
        var opts = ActiveOptions;
        if (forPreview)
        {
            var copy = NoteStyleImporter.SkinOptions.DefaultForAtlas();
            copy.NoteColors = opts.NoteColors;
            copy.UseRgbShader = opts.UseRgbShader;
            copy.NoteScale = null;
            copy.ReceptorScale = null;
            opts = copy;
        }
        return new NoteStyleImporter.EngineSlots
        {
            Engine = EngineKind,
            SkinName = _skinName,
            MainPng = PathIfAny(_xmlMainPng),
            MainXml = PathIfAny(_xmlMainXml),
            SkinJson = _atlasEngine == AtlasEngine.Nmv ? PathIfAny(_nmvJson) : vs ? PathIfAny(_vsJson) : null,
            StrumPng = vs ? PathIfAny(_vsStrumPng) : null,
            StrumXml = vs ? PathIfAny(_vsStrumXml) : null,
            HoldPng = vs ? PathIfAny(_vsHoldPng) : null,
            NegativePng = forPreview ? null : PathIfAny(_xmlNegPng),
            NegativeXml = forPreview ? null : PathIfAny(_xmlNegXml),
            PositivePng = forPreview ? null : PathIfAny(_xmlPosPng),
            PositiveXml = forPreview ? null : PathIfAny(_xmlPosXml),
            Options = opts,
        };
    }

    /// <summary>What the staged Psych / V-Slice preview depends on ("" = nothing to preview).</summary>
    private string StagedKey()
    {
        if (!IsStagedEngine || !_xmlMainPng.HasFile || !_xmlMainXml.HasFile) return "";
        var sb = new System.Text.StringBuilder(160);
        sb.Append((int)_atlasEngine).Append('|').Append(_xmlMainPng.Path).Append('|').Append(_xmlMainXml.Path);
        if (_atlasEngine == AtlasEngine.VSlice)
        {
            // V-Slice lane colours are a render tint (skin.json noteColors): no re-stage needed
            sb.Append('|').Append(PathIfAny(_vsJson)).Append('|').Append(PathIfAny(_vsStrumPng))
              .Append('|').Append(PathIfAny(_vsStrumXml)).Append('|').Append(PathIfAny(_vsHoldPng));
        }
        else
        {
            // Psych bakes arrowRGB into the frames (RGBPalette shader)
            foreach (var c in _psychOpts.NoteColors) sb.Append('|').Append(c[0]).Append(',').Append(c[1]).Append(',').Append(c[2]);
            sb.Append('|').Append(_psychOpts.UseRgbShader?.ToString() ?? "auto");
        }
        return sb.ToString();
    }

    private void DisposeStagedPreview()
    {
        var style = _stagedStyle;
        _stagedStyle = null;
        _stagedCache = null;
        _stagedInfo = "";
        if (style == null) return;
        // Every texture of the loaded style was created by its loader for this preview only
        var owned = new HashSet<Texture2D>();
        void Add(AtlasFrame? f) { if (f?.Texture != null) owned.Add(f.Texture); }
        void AddList(List<AtlasFrame>? list) { if (list != null) foreach (var f in list) Add(f); }
        for (int lane = 0; lane < 4; lane++)
        {
            for (int k = 0; k < 3; k++) Add(style.NoteFrames[lane, k]);
            for (int st = 0; st < 4; st++) AddList(style.ReceptorFrames[lane, st]);
            Add(style.HoldPieceFrames[lane]);
            Add(style.HoldEndFrames[lane]);
            Add(style.HoldCoverStart[lane]);
            Add(style.HoldCoverHold[lane]);
            Add(style.HoldCoverEnd[lane]);
            AddList(style.HoldCoverStartFrames[lane]);
            AddList(style.HoldCoverLoopFrames[lane]);
            AddList(style.HoldCoverEndFrames[lane]);
        }
        if (style.HoldTexture != null) owned.Add(style.HoldTexture);
        foreach (var t in owned)
            try { if (!t.IsDisposed) t.Dispose(); } catch { }
    }

    /// <summary>
    /// Psych / V-Slice preview: stages the skin folder with NoteStyleImporter.StageEngineSkin (what CREATE
    /// imports) and loads it with NoteStyle.LoadFromFolder, so notes, strums and holds are the loader's
    /// (Psych frames come out with the RGB shader baked; V-Slice holds come from its 8-column sheet).
    /// </summary>
    private void RebuildStagedPreview(string key)
    {
        DisposeStagedPreview();
        _stagedKey = key;
        if (key.Length == 0) return;

        var cache = new AtlasSlotCache { FrameCount = _xmlMainCache?.FrameCount ?? 0 };
        _stagedCache = cache;
        bool psych = _atlasEngine == AtlasEngine.Psych;
        // The folder is only needed while loading (the loader reads every file up front), so it is deleted
        // right after: nothing is left in temp even if the app is closed with the creator open.
        string stageDir = Path.Combine(Path.GetTempPath(), "fmp_ns_prev_" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            string? error = NoteStyleImporter.StageEngineSkin(BuildEngineSlots(forPreview: true), stageDir, includeSounds: false);
            if (error != null) { cache.Error = error; return; }

            var style = NoteStyle.LoadFromFolder(stageDir, _pixel.GraphicsDevice);
            if (style == null) { cache.Error = "The skin could not be loaded"; return; }
            _stagedStyle = style;
            if (psych ? !style.IsPsychEngine : !style.IsVSlice)
            {
                cache.Error = psych ? "Not read as a Psych skin (check the XML names)" : "Not read as a V-Slice skin (check the JSON)";
                return;
            }

            _stagedNoteScale = style.NoteScale;
            _stagedStrumScale = style.ReceptorScale;
            static AtlasFrame? FirstOf(List<AtlasFrame>? list) => list != null && list.Count > 0 ? list[0] : null;
            var holdTex = style.HoldTexture;
            int colW = holdTex != null ? holdTex.Width / 8 : 0;
            for (int lane = 0; lane < 4; lane++)
            {
                cache.NoteFrames[lane] = style.NoteFrames[lane, 0];
                cache.StrumFrames[lane] = FirstOf(style.ReceptorFrames[lane, 0]);
                cache.PressFrames[lane] = FirstOf(style.ReceptorFrames[lane, 1]);
                cache.ConfirmFrames[lane] = FirstOf(style.ReceptorFrames[lane, 2]);
                cache.HoldPieceFrames[lane] = style.HoldPieceFrames[lane];
                cache.HoldEndFrames[lane] = style.HoldEndFrames[lane];
                if (!psych && holdTex != null && colW > 0)
                {
                    // V-Slice SustainTrail: column lane*2 is the body, lane*2+1 the end cap (full height each)
                    cache.HoldPieceFrames[lane] = new AtlasFrame
                    {
                        Texture = holdTex, Source = new Rectangle(lane * 2 * colW, 0, colW, holdTex.Height),
                        FrameW = colW, FrameH = holdTex.Height, Name = "hold",
                    };
                    cache.HoldEndFrames[lane] = new AtlasFrame
                    {
                        Texture = holdTex, Source = new Rectangle((lane * 2 + 1) * colW, 0, colW, holdTex.Height),
                        FrameW = colW, FrameH = holdTex.Height, Name = "holdEnd",
                    };
                }
            }

            if (psych)
            {
                // Baked RGB frames are one texture per lane; unshaded lanes share the atlas texture
                var n0 = style.NoteFrames[0, 0];
                var n1 = style.NoteFrames[1, 0];
                bool baked = n0 != null && n1 != null && n0.Texture != n1.Texture;
                _stagedInfo = $"RGB shader {(baked ? "ON" : "OFF")}{(style.IsPixel ? " | pixel" : "")} | scale {style.NoteScale:0.##}";
            }
            else
            {
                string hold = PathIfAny(_vsHoldPng) != null ? "custom" : (holdTex != null ? "default" : "none");
                _stagedInfo = $"scale {style.NoteScale:0.##} | hold {hold}{(style.HasHoldCovers ? " | covers" : "")}";
            }
        }
        catch (Exception ex)
        {
            cache.Error = ex.Message;
        }
        finally
        {
            try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true); } catch { }
        }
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
                // " hold" alone also matches "<color> hold end": skip it when it is the end cap
                var looseHold = atlas.GetFirstFrame(colors[lane] + " hold");
                if (looseHold != null && looseHold.Name.Contains(" hold end", StringComparison.OrdinalIgnoreCase))
                    looseHold = null;
                cache.HoldPieceFrames[lane] = atlas.GetFirstFrame(colors[lane] + " hold piece") ?? looseHold;
                // Same order as Codename's Note.hx: lane 0 tries the vanilla typo "pruple end hold" first
                cache.HoldEndFrames[lane] = (lane == 0 ? atlas.GetFirstFrame("pruple end hold") : null)
                                         ?? atlas.GetFirstFrame(colors[lane] + " hold end")
                                         ?? atlas.GetFirstFrame(colors[lane] + " end hold");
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
            PickTarget.VsStrumPng => PickTarget.VsStrumXml,
            PickTarget.VsStrumXml => PickTarget.VsStrumPng,
            _ => null
        };
        if (mateTarget == null) return;

        SlotFile mate = SlotFor(mateTarget.Value);
        if (mate.HasFile) return;

        bool wantXml = mateTarget.Value is PickTarget.XmlMainXml or PickTarget.XmlNegXml or PickTarget.XmlPosXml or PickTarget.VsStrumXml;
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
        PickTarget.VsStrumPng => _vsStrumPng,
        PickTarget.VsStrumXml => _vsStrumXml,
        PickTarget.VsHoldPng => _vsHoldPng,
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
        ResolveAtlasEngine();
        // Editing: this import replaces the edited skin (NoteStyleImporter.ReplaceOnImport)
        using var replace = IsEditingStyle
            ? NoteStyleImporter.ReplaceOnImport(_editStyleName!, KeptManualConfig(), _editSource?.Folder)
            : null;
        NoteStyleImporter.ImportResult res;
        if (IsEngineSkin)
        {
            var slots = BuildEngineSlots(forPreview: false);
            foreach (var sf in _xmlMissList)
                if (sf.HasFile) slots.MissSounds.Add(sf.Path!);
            res = NoteStyleImporter.CreateEngineSkin(slots, gd);
        }
        else if (_creatorTab == CreatorTab.AtlasXml)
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

        string? edited = _editStyleName;
        CloseCreator();
        if (edited != null && string.Equals(Game1.NoteStyleName, edited, StringComparison.OrdinalIgnoreCase))
        {
            Game1.NoteStyleName = res.StyleName; // edited the skin in use: Game1 reloads it
            ActiveStyleChanged = true;
        }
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
        _nmvJson.Clear();
        DisposeNmvCache();
        _nmvOpts = NoteStyleImporter.SkinOptions.DefaultForNmv();
        _vsJson.Clear(); _vsStrumPng.Clear(); _vsStrumXml.Clear(); _vsHoldPng.Clear();
        _engineOverride = null;
        _engineOverrideKey = "";
        _engineAskOpen = false;
        _engineAskManual = false;
        _engineAskedKey = "";
        _atlasFormatGuess = AtlasEngine.Codename;
        _atlasFormatKnown = true;
        _atlasEngine = AtlasEngine.Codename;
        _psychOpts = NoteStyleImporter.SkinOptions.DefaultForPsych();
        _vsliceOpts = NoteStyleImporter.SkinOptions.DefaultForVSlice();
        DisposeStagedPreview();
        _stagedKey = "";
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
        // EDIT | DELETE for the selected skin (dimmed when it can't be: shipped skins, osu!, other layouts)
        int manageY = addBtnY - (int)(6 * u) - addBtnH;
        int manageW = ((int)listW - (int)(8 * u)) / 2;
        _editBtnRect = new Rectangle((int)listX, manageY, manageW, addBtnH);
        _deleteBtnRect = new Rectangle((int)(listX + listW) - manageW, manageY, manageW, addBtnH);

        float maxListHeight = Math.Max(itemH, manageY - 10f * u - listY);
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
        Color editColor = new Color(0x44, 0xCC, 0xFF), deleteColor = new Color(0xFF, 0x44, 0x55);
        bool canEdit = _editCheck != null;
        DrawButton(spriteBatch, _editBtnRect, "EDIT", canEdit && _editBtnRect.Contains(_mousePos),
            canEdit ? editColor : Color.White * 0.25f, u, enabled: canEdit);
        DrawButton(spriteBatch, _deleteBtnRect, "DELETE", _canDelete && _deleteBtnRect.Contains(_mousePos),
            _canDelete ? deleteColor : Color.White * 0.25f, u, enabled: _canDelete);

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
        string? manageNote = !_canDelete ? "Comes with the game: can't be edited or deleted"
            : _editCheck == null ? $"Delete only: {_editBlockReason}" : null;
        if (manageNote != null)
        {
            DrawText(spriteBatch, manageNote, new Vector2(previewX + 8, infoY), infoColor * 0.6f, descSize, 0.65f);
            infoY += 20f;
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
        }

        bool pixelPreview = style?.UsePointSampling == true;
        if (pixelPreview)
        {
            spriteBatch.End();
            spriteBatch.Begin(samplerState: SamplerState.PointClamp);
        }

        for (int row = 0; row < 4; row++)
        {
            float rowY = firstRowY + row * rowGap;
            for (int lane = 0; lane < 4; lane++)
            {
                float cx = startRX + lane * laneW + laneW / 2f;
                if (row == 0) DrawPreviewStrum(spriteBatch, style, lane, cx, rowY, fit);
                else DrawPreviewNote(spriteBatch, style, lane, row - 1, cx, rowY, fit);
            }
        }

        if (pixelPreview)
        {
            spriteBatch.End();
            spriteBatch.Begin(samplerState: SamplerState.LinearClamp);
        }

        string hint = PickerTouch.HintText + (PointerInput.IsTouch ? "" : "   |   I: add");
        int hintSize = Math.Clamp((int)(sh * 0.023f), 12, 22);
        Vector2 hintMeasure = MeasureText(hint, hintSize, 0.55f);
        DrawText(spriteBatch, hint, new Vector2(sw / 2f - hintMeasure.X / 2f, sh - hintMeasure.Y - 8 * u),
            Color.White * 0.4f, hintSize, 0.55f);

        if (_deleteConfirmOpen) DrawDeleteConfirm(spriteBatch, sw, sh, u);
    }

    /// <summary>"Delete this skin?" over the list: CANCEL / DELETE, Esc / Back = cancel.</summary>
    private void DrawDeleteConfirm(SpriteBatch sb, int sw, int sh, float u)
    {
        string name = Selection >= 0 && Selection < _styles.Count ? _styles[Selection] : "";
        bool active = string.Equals(Game1.NoteStyleName, name, StringComparison.OrdinalIgnoreCase);
        Color red = new Color(0xFF, 0x44, 0x55);
        DrawRect(sb, 0, 0, sw, sh, Color.Black * 0.72f);
        int pad = Math.Clamp(Sc(20, u), 12, Sc(26, u));
        int titleF = Math.Clamp((int)(sh * 0.034f), 16, Sc(30, u));
        int subF = Math.Clamp((int)(sh * 0.022f), 12, Sc(19, u));
        int btnH = Math.Clamp(Sc(52, u), 44, Sc(64, u));
        int pw = Math.Min(sw - pad * 2, Sc(660, u));
        int lines = active ? 3 : 2;
        int ph = pad * 3 + titleF + 8 + lines * (subF + 6) + btnH;
        var panel = new Rectangle((sw - pw) / 2, Math.Max(pad, (sh - ph) / 2), pw, ph);
        DrawBoxOutline(sb, panel, new Color(22, 14, 22), red * 0.8f);

        int ty = panel.Y + pad;
        DrawText(sb, "DELETE THIS SKIN?", new Vector2(panel.X + pad, ty), Color.White, titleF, 0.7f);
        ty += titleF + 8;
        DrawText(sb, $"'{ShortName(name, 40)}'", new Vector2(panel.X + pad, ty), new Color(0xFF, 0xCC, 0x44), subF, 0.55f);
        ty += subF + 6;
        DrawText(sb, "Its folder is removed from this device. This can't be undone.",
            new Vector2(panel.X + pad, ty), Color.White * 0.65f, subF, 0.52f);
        ty += subF + 6;
        if (active)
        {
            DrawText(sb, $"It is in use: the game goes back to {DefaultMods.NoteStyleName}.",
                new Vector2(panel.X + pad, ty), Color.White * 0.65f, subF, 0.52f);
        }

        int gap = Math.Clamp(Sc(12, u), 8, Sc(16, u));
        int bw = (panel.Width - pad * 2 - gap) / 2;
        int by = panel.Bottom - pad - btnH;
        _delNoRect = new Rectangle(panel.X + pad, by, bw, btnH);
        _delYesRect = new Rectangle(_delNoRect.Right + gap, by, bw, btnH);
        DrawButton(sb, _delNoRect, "CANCEL", _delNoRect.Contains(_mousePos), Color.White * 0.45f, u);
        DrawButton(sb, _delYesRect, "DELETE", _delYesRect.Contains(_mousePos), red, u);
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
        Color engineAccent = EngineAccent(_atlasEngine);
        Color activeTabColor = _creatorTab switch
        {
            CreatorTab.AtlasXml => engineAccent,
            CreatorTab.Fmm => pink,
            _ => osuOrange
        };

        // Opaque dark canvas so underlying menu letters do not bleed through
        DrawRect(sb, 0, 0, sw, sh, new Color(10, 10, 18));

        // Header bar (title + BACK + CREATE)
        DrawRect(sb, 0, 0, sw, hh, new Color(15, 15, 28));
        DrawRect(sb, 0, hh - 2, sw, 2, activeTabColor * 0.7f);
        DrawRect(sb, 0, 0, 4, hh, activeTabColor);
        DrawText(sb, IsEditingStyle ? "EDIT ARROWS" : "ADD ARROWS", new Vector2(20 * u, 6 * u), activeTabColor,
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
        DrawButton(sb, _creatorCreateRect, IsEditingStyle ? "SAVE" : "CREATE", _creatorCreateRect.Contains(_mousePos),
            readyToCreate ? green : green * 0.45f, u);

        int pad = Math.Clamp(Sc(16, u), 12, Sc(28, u));
        int rawW = sw - pad * 2;
        int contentW = Math.Min(rawW, Sc(1340, u));
        int layoutX = pad + (rawW - contentW) / 2;
        int y = hh + Math.Clamp(Sc(8, u), 6, Sc(14, u));
        int rowGap = Math.Clamp(Sc(8, u), 6, Sc(12, u));

        // Row 1: 3 Mode Tabs (Atlas XML: Codename / Nightmare Vision | Funky Maker FMM | osu!mania .osk)
        int tabH = Math.Clamp(Sc(36, u), 32, Sc(44, u));
        int tabW = (contentW - rowGap * 2) / 3;
        _tabXmlRect = new Rectangle(layoutX, y, tabW, tabH);
        _tabFmmRect = new Rectangle(layoutX + tabW + rowGap, y, tabW, tabH);
        _tabOsuRect = new Rectangle(_tabFmmRect.Right + rowGap, y, contentW - tabW * 2 - rowGap * 2, tabH);
        float TabAlpha(CreatorTab t) => IsEditingStyle && _creatorTab != t ? 0.3f : 1f; // locked while editing
        DrawTabButton(sb, _tabXmlRect, "1. ATLAS XML", _creatorTab == CreatorTab.AtlasXml, engineAccent * TabAlpha(CreatorTab.AtlasXml), u);
        DrawTabButton(sb, _tabFmmRect, "2. FUNKY MAKER (FMM)", _creatorTab == CreatorTab.Fmm, pink * TabAlpha(CreatorTab.Fmm), u);
        DrawTabButton(sb, _tabOsuRect, "3. OSU!MANIA (.OSK)", _creatorTab == CreatorTab.Osu, osuOrange * TabAlpha(CreatorTab.Osu), u);
        y += tabH + rowGap;

        // Row 2: Skin Name + .ZIP/.RAR + FOLDER quick import
        int nameH = Math.Clamp(Sc(35, u), 31, Sc(42, u));
        int quickW = Math.Clamp((int)(contentW * 0.145f), Sc(126, u), Sc(185, u));
        int folderW = Math.Clamp((int)(contentW * 0.135f), Sc(116, u), Sc(170, u));
        bool showWrongEngine = _creatorTab == CreatorTab.AtlasXml && _xmlMainPng.Path != null && _xmlMainXml.Path != null;
        int wrongW = showWrongEngine ? Math.Clamp((int)(contentW * 0.16f), Sc(160, u), Sc(220, u)) : 0;
        // Editing: no .ZIP / FOLDER (they add another skin instead of saving this one)
        int importW = IsEditingStyle ? 0 : quickW + folderW + rowGap * 2;
        _nameBoxRect = new Rectangle(layoutX, y, contentW - importW - (showWrongEngine ? wrongW + rowGap : 0), nameH);
        _wrongEngineRect = showWrongEngine ? new Rectangle(_nameBoxRect.Right + rowGap, y, wrongW, nameH) : Rectangle.Empty;
        _zipBtnRect = IsEditingStyle ? Rectangle.Empty
            : new Rectangle((showWrongEngine ? _wrongEngineRect.Right : _nameBoxRect.Right) + rowGap, y, quickW, nameH);
        _folderBtnRect = IsEditingStyle ? Rectangle.Empty : new Rectangle(_zipBtnRect.Right + rowGap, y, folderW, nameH);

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

        if (showWrongEngine)
            DrawButton(sb, _wrongEngineRect, "WRONG ENGINE?", _wrongEngineRect.Contains(_mousePos), Color.White * 0.55f, u);
        if (!IsEditingStyle)
        {
            DrawButton(sb, _zipBtnRect, ".ZIP / .RAR", _zipBtnRect.Contains(_mousePos), amber, u);
            DrawButton(sb, _folderBtnRect, "FOLDER", _folderBtnRect.Contains(_mousePos), cyan * 0.85f, u);
        }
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
        _leftPaneRect = new Rectangle(layoutX, y, leftW, bodyH);

        if (_creatorSubView == CreatorSubView.Properties)
        {
            if (_creatorTab == CreatorTab.Osu)
                DrawOsuPropertiesInfo(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, osuOrange);
            else
                DrawSkinPropertiesSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, activeTabColor);
        }
        else
        {
            if (IsVSliceEngine)
                DrawVSliceSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, engineAccent);
            else if (_creatorTab == CreatorTab.AtlasXml)
                DrawAtlasEngineSection(sb, layoutX, leftBodyY, leftW, leftBodyH, u, sh, engineAccent);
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
                    : IsNmv || IsPsych
                        ? "Lane colors are arrowRGB (red channel of the RGB shader). Auto sizes follow the skin (0.7)."
                        : IsVSliceEngine
                            ? "Lane colors tint notes and holds (noteColors). Auto sizes follow the NoteStyle JSON."
                            : "Adjust sizes, opacity, shadow, lane colors, and Bad/Good note colors with live preview.")
                : _creatorTab switch
                {
                    CreatorTab.AtlasXml when IsNmv => "Atlas (PNG+XML) required. JSON optional: NMV defaults (arrowRGB, 0.7 scale) are used without it.",
                    CreatorTab.AtlasXml when IsPsych => "NOTE_assets PNG+XML required. No JSON: arrowRGB and the RGB shader go into skin.json.",
                    CreatorTab.AtlasXml when IsVSliceEngine => "notes PNG+XML required. Strumline, hold sheet and NoteStyle JSON optional (funkin.json-like defaults).",
                    CreatorTab.AtlasXml when !_xmlMainXml.HasFile => "Pick the atlas PNG+XML: the engine is detected (V-Slice names, Psych RGB sheet, else Codename). NMV: add its JSON.",
                    CreatorTab.AtlasXml => "Codename: atlas PNG+XML required. Damage (X) & Good (O) slots support multi-lane or single-sprite XMLs.",
                    CreatorTab.Fmm => "note.png required (auto-rotated). Optional holds, Bad/Good PNGs, and multiple Miss SFX.",
                    _ => "Select a .osk archive (or osu!mania skin folder). Optional custom Miss SFX can also be added."
                };
            int hf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
            Vector2 hsz = MeasureText(cHint, hf, 0.54f);
            DrawText(sb, cHint, new Vector2((sw - hsz.X) / 2f, sh - hsz.Y - 4 * u), Color.White * 0.45f, hf, 0.54f);
        }

        if (_colorPickerOpen)
        {
            if (_creatorSubView != CreatorSubView.Properties || _creatorTab == CreatorTab.Osu || _cpTarget == null)
                CloseColorPicker(cancel: false);
            else
            {
                // Only the picker takes input while it is open
                _creatorHits.Clear();
                _creatorSliders.Clear();
                DrawColorPicker(sb, _leftPaneRect, activeTabColor, u, sh);
            }
        }

        if (_engineAskOpen)
        {
            if (_creatorTab != CreatorTab.AtlasXml) _engineAskOpen = false;
            else
            {
                _creatorHits.Clear();
                _creatorSliders.Clear();
                DrawEngineQuestion(sb, sw, sh, u);
            }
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

    /// <summary>
    /// Codename / Psych / NMV files: atlas | skin JSON, Damage (X) | Good (O), miss sounds. The JSON slot is
    /// optional and only used by NMV (noteskin) and V-Slice (NoteStyle); picking one switches the engine.
    /// </summary>
    private void DrawAtlasEngineSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int colW = (w - gap) / 2;
        int rw = w - colW - gap;
        int rowH = Math.Min(Sc(160, u), Math.Max(84, (h - gap * 2) / 3));

        string mainTitle = !_xmlMainXml.HasFile ? "Note Atlas"
            : _atlasEngine switch
            {
                AtlasEngine.Nmv => "Note Atlas (NMV)",
                AtlasEngine.Psych => "NOTE_assets (Psych)",
                _ => "Note Atlas (Codename)",
            };
        DrawXmlSlotCard(sb, new Rectangle(x, y, colW, rowH),
            mainTitle,
            "Required PNG + XML (engine detected)",
            _xmlMainPng, _xmlMainXml, _xmlMainCache, PickTarget.XmlMainPng, PickTarget.XmlMainXml,
            optional: false, accent, u, sh);

        DrawEngineJsonCard(sb, new Rectangle(x + colW + gap, y, rw, rowH), accent, u, sh);

        int r2 = y + rowH + gap;
        DrawXmlSlotCard(sb, new Rectangle(x, r2, colW, rowH),
            "Damage Notes (X)",
            "Custom PNG+XML (or tinted normal)",
            _xmlNegPng, _xmlNegXml, _xmlNegCache, PickTarget.XmlNegPng, PickTarget.XmlNegXml,
            optional: true, new Color(0xFF, 0x55, 0x66), u, sh);

        DrawXmlSlotCard(sb, new Rectangle(x + colW + gap, r2, rw, rowH),
            "Good / Heal Notes (O)",
            "Custom PNG+XML (or tinted normal)",
            _xmlPosPng, _xmlPosXml, _xmlPosCache, PickTarget.XmlPosPng, PickTarget.XmlPosXml,
            optional: true, new Color(0x44, 0xEE, 0x99), u, sh);

        DrawFmmMissCard(sb, new Rectangle(x, r2 + rowH + gap, w, rowH),
            _xmlMissList, PickTarget.XmlMissAudio, accent, u, sh);
    }

    /// <summary>The single skin-JSON slot (NMV noteskin or V-Slice NoteStyle), with the engine's status line.</summary>
    private void DrawEngineJsonCard(SpriteBatch sb, Rectangle r, Color accent, float u, int sh)
    {
        SlotFile slot = _vsJson.Path != null ? _vsJson : _nmvJson;
        bool has = slot.HasFile;
        string status;
        bool isError = false;
        switch (_atlasEngine)
        {
            case AtlasEngine.Nmv:
                status = _nmvCache == null
                    ? (has ? "NMV | pick the atlas to read it" : "NMV | defaults")
                    : _nmvCache.Error ?? $"NMV | RGB coloring {(_nmvColoring ? "ON" : "OFF")} | scale {_nmvJsonNoteScale:0.##}";
                isError = _nmvCache?.Error != null;
                break;
            case AtlasEngine.VSlice:
                status = _stagedCache == null
                    ? (has ? "V-Slice | pick the notes atlas" : "V-Slice | funkin.json-like defaults")
                    : _stagedCache.Error ?? "V-Slice | " + _stagedInfo;
                isError = _stagedCache?.Error != null;
                break;
            case AtlasEngine.Psych:
                status = "Psych needs no JSON";
                break;
            default:
                status = "Codename needs no JSON";
                break;
        }
        DrawJsonCard(sb, r, accent, u, sh,
            "Skin JSON (NMV / V-Slice)", "noteskins or notestyles JSON", slot, PickTarget.EngineJson,
            status, isError,
            () =>
            {
                _nmvJson.Clear();
                _vsJson.Clear();
                _nmvOpts.NoteColors = NmvDefaultOptions().NoteColors;
                RebuildXmlCaches();
            });
    }

    /// <summary>V-Slice files: notes | noteStrumline, NOTE_hold_assets | NoteStyle JSON, Damage (X) | Good (O), miss sounds.</summary>
    private void DrawVSliceSection(SpriteBatch sb, int x, int y, int w, int h, float u, int sh, Color accent)
    {
        int gap = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int colW = (w - gap) / 2;
        int rw = w - colW - gap;
        int rowH = Math.Min(Sc(150, u), Math.Max(80, (h - gap * 3) / 4));
        int rx = x + colW + gap;

        DrawXmlSlotCard(sb, new Rectangle(x, y, colW, rowH),
            "Notes (notes)",
            "Required PNG + XML (shared/images/notes)",
            _xmlMainPng, _xmlMainXml, _xmlMainCache, PickTarget.XmlMainPng, PickTarget.XmlMainXml,
            optional: false, accent, u, sh);
        DrawXmlSlotCard(sb, new Rectangle(rx, y, rw, rowH),
            "Strumline (noteStrumline)",
            "Optional PNG + XML (else notes atlas)",
            _vsStrumPng, _vsStrumXml, null, PickTarget.VsStrumPng, PickTarget.VsStrumXml,
            optional: true, accent, u, sh);

        int r2 = y + rowH + gap;
        DrawFmmSlotCard(sb, new Rectangle(x, r2, colW, rowH),
            "NOTE_hold_assets.png", "8-column hold sheet (optional)",
            _vsHoldPng, PickTarget.VsHoldPng, optional: true, new Color(0x44, 0xCC, 0xFF), u, sh);
        DrawEngineJsonCard(sb, new Rectangle(rx, r2, rw, rowH), accent, u, sh);

        int r3 = r2 + rowH + gap;
        DrawXmlSlotCard(sb, new Rectangle(x, r3, colW, rowH),
            "Damage Notes (X)",
            "Custom PNG+XML (or tinted normal)",
            _xmlNegPng, _xmlNegXml, _xmlNegCache, PickTarget.XmlNegPng, PickTarget.XmlNegXml,
            optional: true, new Color(0xFF, 0x55, 0x66), u, sh);
        DrawXmlSlotCard(sb, new Rectangle(rx, r3, rw, rowH),
            "Good / Heal Notes (O)",
            "Custom PNG+XML (or tinted normal)",
            _xmlPosPng, _xmlPosXml, _xmlPosCache, PickTarget.XmlPosPng, PickTarget.XmlPosXml,
            optional: true, new Color(0x44, 0xEE, 0x99), u, sh);

        DrawFmmMissCard(sb, new Rectangle(x, r3 + rowH + gap, w, rowH),
            _xmlMissList, PickTarget.XmlMissAudio, accent, u, sh);
    }

    private void DrawJsonCard(SpriteBatch sb, Rectangle r, Color accent, float u, int sh,
        string title, string emptyHint, SlotFile slot, PickTarget target, string status, bool statusIsError, Action onClear)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.45f);

        int pad = Math.Clamp(Sc(10, u), 6, Sc(14, u));
        int titleF = Math.Clamp((int)(sh * 0.024f), 14, Sc(20, u));
        int subF = Math.Clamp((int)(sh * 0.018f), 12, Sc(16, u));
        int btnH = Math.Clamp((int)(r.Height * 0.24f), 28, Sc(36, u));
        int gapY = Math.Clamp(Sc(8, u), 5, Sc(12, u));
        Color green = new Color(0x44, 0xEE, 0x88);
        bool has = slot.HasFile;

        int totalH = titleF + 4 + subF * 2 + 3 + gapY + btnH;
        int topY = r.Y + Math.Max(pad, (r.Height - totalH) / 2);
        DrawText(sb, title, new Vector2(r.X + pad, topY), Color.White, titleF, 0.6f);
        DrawBadgeRight(sb, r.Right - pad, topY + 1, "OPT", accent * 0.85f, Math.Max(11, subF - 1));

        string line1 = has ? $"JSON: {ShortName(slot.DisplayName, 22)}" : emptyHint;
        DrawText(sb, line1, new Vector2(r.X + pad, topY + titleF + 4), has ? green * 0.9f : Color.White * 0.55f, subF, 0.52f);
        DrawText(sb, ShortName(status, 40), new Vector2(r.X + pad, topY + titleF + subF + 7),
            statusIsError ? new Color(0xFF, 0x55, 0x66) : Color.White * 0.55f, subF, 0.52f);

        int btnY = topY + titleF + 4 + subF * 2 + 3 + gapY;
        int btnGap = Math.Clamp(Sc(6, u), 4, Sc(8, u));
        int clearW = has ? Math.Clamp(Sc(32, u), 28, Sc(38, u)) : 0;
        int pickW = Math.Max(80, r.Width - pad * 2 - (clearW > 0 ? clearW + btnGap : 0));
        if (clearW > 0)
        {
            var clearRect = new Rectangle(r.Right - pad - clearW, btnY, clearW, btnH);
            DrawButton(sb, clearRect, "X", clearRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
            _creatorHits.Add(new HitBox { Rect = clearRect, OnActivate = onClear });
        }
        var pickRect = new Rectangle(r.X + pad, btnY, pickW, btnH);
        DrawButton(sb, pickRect, has ? "CHANGE JSON" : "PICK JSON", pickRect.Contains(_mousePos), has ? green : accent, u);
        _creatorHits.Add(new HitBox { Rect = pickRect, OnActivate = () => StartPickFile(target, _pixel.GraphicsDevice) });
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
        CreatorTab.AtlasXml => _atlasEngine switch
        {
            AtlasEngine.Nmv => _nmvOpts,
            AtlasEngine.Psych => _psychOpts,
            AtlasEngine.VSlice => _vsliceOpts,
            _ => _xmlOpts,
        },
        CreatorTab.Osu => _osuOpts,
        _ => _fmmOpts
    };

    /// <summary>Defaults of the active tab / engine (RESET ALL and DEFAULT).</summary>
    private NoteStyleImporter.SkinOptions DefaultOptionsForActive() => _creatorTab switch
    {
        CreatorTab.Fmm => NoteStyleImporter.SkinOptions.DefaultForFmm(),
        CreatorTab.AtlasXml => _atlasEngine switch
        {
            AtlasEngine.Nmv => NmvDefaultOptions(),
            AtlasEngine.Psych => NoteStyleImporter.SkinOptions.DefaultForPsych(),
            AtlasEngine.VSlice => NoteStyleImporter.SkinOptions.DefaultForVSlice(),
            _ => NoteStyleImporter.SkinOptions.DefaultForAtlas(),
        },
        _ => NoteStyleImporter.SkinOptions.DefaultForAtlas(),
    };

    private void ResetActiveOptions()
    {
        var def = DefaultOptionsForActive();
        if (_creatorTab == CreatorTab.Fmm) _fmmOpts = def;
        else if (_creatorTab != CreatorTab.AtlasXml) return;
        else if (_atlasEngine == AtlasEngine.Nmv) _nmvOpts = def;
        else if (_atlasEngine == AtlasEngine.Psych) _psychOpts = def;
        else if (_atlasEngine == AtlasEngine.VSlice) _vsliceOpts = def;
        else _xmlOpts = def;
    }

    private static Color EngineAccent(AtlasEngine e) => e switch
    {
        AtlasEngine.Nmv => new Color(0xB0, 0x7C, 0xFF),
        AtlasEngine.Psych => new Color(0x55, 0xDD, 0xAA),
        AtlasEngine.VSlice => new Color(0xFF, 0xCC, 0x33),
        _ => new Color(0x44, 0xCC, 0xFF),
    };

    private float ResolveEffectiveNoteScale()
    {
        if (ActiveOptions.NoteScale is float ns) return ns;
        if (IsNmv) return _nmvJsonNoteScale; // noteScale of the JSON (0.7 by default)
        if (IsStagedEngine) return _stagedNoteScale; // what the Psych / V-Slice loader read (0.7 by default)
        if (_creatorTab == CreatorTab.Fmm && _fmmNote.Preview != null && !_fmmNote.Preview.IsDisposed)
            return Math.Clamp(102f / Math.Max(1, _fmmNote.Preview.Width), 0.15f, 2.0f);
        return 0.65f;
    }

    /// <summary>Pixel sheet (Psych / V-Slice): its own scale is around 6x, out of the normal 0.2-1.3x sliders.</summary>
    private bool IsPixelSizedSkin => IsStagedEngine && _stagedNoteScale > 1.3f;

    private float ResolveEffectiveStrumScale()
    {
        if (ActiveOptions.ReceptorScale is float rs) return rs;
        if (IsNmv) return _nmvJsonStrumScale;
        if (IsStagedEngine) return _stagedStrumScale;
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
        var (minScale, maxScale, scaleStep) = IsPixelSizedSkin ? (1f, 12f, 0.25f) : (0.20f, 1.30f, 0.03f);
        float curNoteScale = ResolveEffectiveNoteScale();
        DrawSliderCard(sb, new Rectangle(x, y, colW, rowH),
            "Note Size",
            opts.NoteScale == null ? $"Auto ({curNoteScale:0.00}x)" : $"{curNoteScale:0.00}x",
            curNoteScale, minScale, maxScale, scaleStep,
            v => { opts.NoteScale = MathF.Round(v, 2); },
            hasAuto: true, isAuto: opts.NoteScale == null, onAuto: () => opts.NoteScale = null,
            accent, u, sh);

        float curStrumScale = ResolveEffectiveStrumScale();
        DrawSliderCard(sb, new Rectangle(rx, y, rw, rowH),
            "Strum Size",
            opts.ReceptorScale == null ? $"Follow ({curStrumScale:0.00}x)" : $"{curStrumScale:0.00}x",
            curStrumScale, minScale, maxScale, scaleStep,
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
        // Arrow Filter shares the Hold Opacity column (skin.json "antialiasing")
        int filterW = Math.Clamp((int)(colW * 0.38f), Sc(150, u), Sc(230, u));
        DrawFilterCard(sb, new Rectangle(x + colW - filterW, r2Y, filterW, rowH), opts, accent, u, sh);
        DrawSliderCard(sb, new Rectangle(x, r2Y, colW - filterW - gap, rowH),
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
        else if (IsNmv)
        {
            DrawNmvModeRow(sb, new Rectangle(rx, r2Y, rw, rowH), accent, u, sh);
        }
        else if (IsPsych)
        {
            DrawPsychModeRow(sb, new Rectangle(rx, r2Y, rw, rowH), opts, accent, u, sh);
        }
        else if (IsVSliceEngine)
        {
            DrawVSliceModeRow(sb, new Rectangle(rx, r2Y, rw, rowH), accent, u, sh);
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

    /// <summary>
    /// Arrow filtering (skin.json "antialiasing"): AUTO = the skin decides (pixel skins crisp, others smooth),
    /// BILINEAR = smooth, PIXEL = nearest (crisp pixel art). Only the sampler, never how the sheet is read.
    /// </summary>
    private void DrawFilterCard(SpriteBatch sb, Rectangle r, NoteStyleImporter.SkinOptions opts, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        int btnH = Math.Clamp((int)(r.Height * 0.42f), 24, Sc(36, u));
        int gapY = Math.Clamp(Sc(5, u), 3, Sc(8, u));
        int topY = r.Y + Math.Max(4, (r.Height - (tf + gapY + btnH)) / 2);
        DrawText(sb, "Arrow Filter", new Vector2(r.X + pad, topY), Color.White * 0.9f, tf, 0.52f);
        var btn = new Rectangle(r.X + pad, topY + tf + gapY, r.Width - pad * 2, btnH);
        string label = opts.Antialiasing switch { true => "BILINEAR", false => "PIXEL", _ => "AUTO" };
        Color col = opts.Antialiasing switch
        {
            true => new Color(0x44, 0xCC, 0xFF),
            false => new Color(0xFF, 0xBB, 0x44),
            _ => Color.White * 0.55f,
        };
        DrawButton(sb, btn, label, btn.Contains(_mousePos), col, u);
        _creatorHits.Add(new HitBox
        {
            Rect = btn,
            OnActivate = () => opts.Antialiasing = opts.Antialiasing switch { null => true, true => false, false => null },
        });
    }

    /// <summary>Whether the creator preview draws with point sampling (the Arrow Filter, or AUTO's choice).</summary>
    private bool CreatorPreviewPointSampling => ActiveOptions.Antialiasing is bool aa
        ? !aa
        : (IsStagedEngine && _stagedStyle?.IsPixel == true) || (_creatorTab == CreatorTab.Osu && _osuPreviewStyle?.IsPixel == true);

    /// <summary>NMV has no colorize toggle or global FPS: colours are the RGB shader's, FPS come from the JSON.</summary>
    private void DrawNmvModeRow(SpriteBatch sb, Rectangle r, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        int sf = Math.Clamp((int)(sh * 0.016f), 11, Sc(15, u));
        int topY = r.Y + Math.Max(4, (r.Height - (tf + sf * 2 + 8)) / 2);
        DrawText(sb, $"RGB Coloring: {(_nmvColoring ? "ON" : "OFF")} (inGameColoring)", new Vector2(r.X + pad, topY),
            _nmvColoring ? new Color(0x44, 0xEE, 0x88) : Color.White * 0.7f, tf, 0.52f);
        DrawText(sb, "Static strums stay grey; notes, holds, press", new Vector2(r.X + pad, topY + tf + 4), Color.White * 0.5f, sf, 0.48f);
        DrawText(sb, "and confirm use the lane colors. FPS: from JSON.", new Vector2(r.X + pad, topY + tf + sf + 6), Color.White * 0.5f, sf, 0.48f);
    }

    /// <summary>
    /// Psych: the RGB shader (useRGBShader). AUTO lets PsychNoteSkin decide from the sheet (an RGB mask sheet
    /// is coloured, an already coloured sheet is not); ON / OFF force it.
    /// </summary>
    private void DrawPsychModeRow(SpriteBatch sb, Rectangle r, NoteStyleImporter.SkinOptions opts, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        int sf = Math.Clamp((int)(sh * 0.016f), 11, Sc(15, u));
        int btnW = Math.Clamp((int)(r.Width * 0.24f), Sc(68, u), Sc(104, u));
        int btnH = Math.Clamp((int)(r.Height * 0.56f), 26, Sc(40, u));
        var cycleRect = new Rectangle(r.Right - pad - btnW, r.Y + (r.Height - btnH) / 2, btnW, btnH);

        string mode = opts.UseRgbShader switch { true => "ON", false => "OFF", _ => "AUTO" };
        Color modeCol = opts.UseRgbShader switch
        {
            true => new Color(0x44, 0xEE, 0x88),
            false => new Color(0xFF, 0x55, 0x66),
            _ => accent,
        };
        DrawButton(sb, cycleRect, mode, cycleRect.Contains(_mousePos), modeCol, u);
        _creatorHits.Add(new HitBox
        {
            Rect = cycleRect,
            OnActivate = () => opts.UseRgbShader = opts.UseRgbShader switch { null => true, true => false, false => null },
        });

        int topY = r.Y + Math.Max(4, (r.Height - (tf + sf * 2 + 8)) / 2);
        DrawText(sb, "RGB Shader (useRGBShader)", new Vector2(r.X + pad, topY), Color.White * 0.9f, tf, 0.52f);
        string detected = _stagedCache?.Error == null && _stagedInfo.Length > 0 ? _stagedInfo : "AUTO: decided from the sheet";
        DrawText(sb, ShortName(detected, 34), new Vector2(r.X + pad, topY + tf + 4), Color.White * 0.5f, sf, 0.48f);
        DrawText(sb, "Static strums are never coloured.", new Vector2(r.X + pad, topY + tf + sf + 6), Color.White * 0.5f, sf, 0.48f);
    }

    /// <summary>V-Slice: animations, FPS and offsets come from the NoteStyle JSON; colours are a tint.</summary>
    private void DrawVSliceModeRow(SpriteBatch sb, Rectangle r, Color accent, float u, int sh)
    {
        DrawBoxOutline(sb, r, new Color(18, 20, 32), accent * 0.35f);
        int pad = Math.Clamp(Sc(8, u), 6, Sc(12, u));
        int tf = Math.Clamp((int)(sh * 0.019f), 12, Sc(17, u));
        int sf = Math.Clamp((int)(sh * 0.016f), 11, Sc(15, u));
        int topY = r.Y + Math.Max(4, (r.Height - (tf + sf * 2 + 8)) / 2);
        DrawText(sb, $"V-Slice | {(_vsJson.HasFile ? "NoteStyle JSON" : "funkin.json defaults")}", new Vector2(r.X + pad, topY),
            Color.White * 0.9f, tf, 0.52f);
        DrawText(sb, "Animations, FPS and offsets come from the JSON.", new Vector2(r.X + pad, topY + tf + 4), Color.White * 0.5f, sf, 0.48f);
        DrawText(sb, "White lane colors = the sheet's own colors.", new Vector2(r.X + pad, topY + tf + sf + 6), Color.White * 0.5f, sf, 0.48f);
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
            OnActivate = ResetActiveOptions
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
            _creatorHits.Add(new HitBox
            {
                Rect = cr,
                // Tapping the chip that is already selected opens the colour picker
                OnActivate = () =>
                {
                    if (_selectedColorSlot == captured) OpenColorPicker();
                    else _selectedColorSlot = captured;
                }
            });
            chipX += cw + gap;
        }

        // Row 2: Active color label + Hex + Quick Presets
        int[] targetRgb = GetSelectedColorArray(opts);
        string[] targetNames = ColorTargetNames;
        int row2Y = chipY + chipH + gap;
        string hexStr = $"#{targetRgb[0]:X2}{targetRgb[1]:X2}{targetRgb[2]:X2}";
        string nmvNote = _selectedColorSlot >= 4 ? ""
            : IsNmv || IsPsych ? " (arrowRGB r)"
            : IsVSliceEngine ? " (noteColors)" : "";
        DrawText(sb, $"{targetNames[_selectedColorSlot]}{nmvNote}:  {hexStr}",
            new Vector2(r.X + pad, row2Y + (btnH2 - tf) * 0.4f), Color.White * 0.92f, tf, 0.54f);

        int qBtnW = Math.Clamp((int)(r.Width * 0.13f), Sc(74, u), Sc(112, u));
        var qDefault = new Rectangle(r.Right - pad - qBtnW, row2Y, qBtnW, btnH2);
        var qWhite = new Rectangle(qDefault.X - gap - qBtnW, row2Y, qBtnW, btnH2);
        var qAllWhite = new Rectangle(qWhite.X - gap - qBtnW - Sc(14, u), row2Y, qBtnW + Sc(14, u), btnH2);
        var qPicker = new Rectangle(qAllWhite.X - gap - qBtnW - Sc(30, u), row2Y, qBtnW + Sc(30, u), btnH2);

        // Swatch of the current colour on the PICK COLOR button
        DrawButton(sb, qPicker, "   PICK COLOR", qPicker.Contains(_mousePos), new Color(0x44, 0xEE, 0x88), u);
        int pickSw = Math.Max(10, btnH2 - Sc(10, u));
        DrawBoxOutline(sb, new Rectangle(qPicker.X + Sc(7, u), qPicker.Y + (btnH2 - pickSw) / 2, pickSw, pickSw),
            new Color(targetRgb[0], targetRgb[1], targetRgb[2]), Color.Black * 0.7f);
        _creatorHits.Add(new HitBox { Rect = qPicker, OnActivate = OpenColorPicker });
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
                var def = DefaultOptionsForActive();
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

    private static readonly string[] ColorTargetNames =
    {
        "Left Arrow Color", "Down Arrow Color", "Up Arrow Color", "Right Arrow Color",
        "Strum Color", "Damage Note (X) Color", "Good Note (O) Color"
    };

    /// <summary>Quick colours: FNF's four lane colours, the grey strum, X / O tints and common picks.</summary>
    private static readonly uint[] PickerQuickColors =
    {
        0xC24B99, 0x00FFFF, 0x12FA05, 0xF9393F, 0xFFFFFF, 0x828282,
        0xFF3232, 0x00C8FF, 0xFFD700, 0xFF8C00, 0x8A2BE2, 0x000000,
    };

    // ── Colour picker ────────────────────────────────────────────────────────

    private void OpenColorPicker()
    {
        if (_creatorTab == CreatorTab.Osu) return;
        _cpTarget = GetSelectedColorArray(ActiveOptions);
        Array.Copy(_cpTarget, _cpOriginal, 3);
        RgbToHsv(_cpTarget[0], _cpTarget[1], _cpTarget[2], out _cpHue, out _cpSat, out _cpVal);
        _cpEditingHex = false;
        _activeSlider = null;
        _colorPickerOpen = true;
    }

    private void CloseColorPicker(bool cancel)
    {
        if (!_colorPickerOpen) return;
        if (cancel && _cpTarget != null) Array.Copy(_cpOriginal, _cpTarget, 3);
        if (_cpEditingHex) { _cpEditingHex = false; TextEntry.Capturing = false; }
        _colorPickerOpen = false;
        _activeSlider = null;
        _cpTarget = null;
    }

    /// <summary>Writes the picker's HSV into the edited colour (live: preview and re-bakes follow).</summary>
    private void WritePickerColor()
    {
        if (_cpTarget == null) return;
        var c = HsvToRgb(_cpHue, _cpSat, _cpVal);
        _cpTarget[0] = c.R; _cpTarget[1] = c.G; _cpTarget[2] = c.B;
    }

    private void SetPickerRgb(int r, int g, int b)
    {
        if (_cpTarget == null) return;
        _cpTarget[0] = r; _cpTarget[1] = g; _cpTarget[2] = b;
        float keepHue = _cpHue;
        RgbToHsv(r, g, b, out _cpHue, out _cpSat, out _cpVal);
        if (_cpSat <= 0.0001f || _cpVal <= 0.0001f) _cpHue = keepHue; // greys have no hue: keep the bar where it was
    }

    /// <summary>"C24B99", "#C24B99" or "FFF" (3 digits are doubled).</summary>
    private bool TryApplyPickerHex(string text)
    {
        string h = text.Trim().TrimStart('#');
        if (h.Length == 3) h = string.Concat(h[0], h[0], h[1], h[1], h[2], h[2]);
        if (h.Length != 6 || !uint.TryParse(h, System.Globalization.NumberStyles.HexNumber,
                System.Globalization.CultureInfo.InvariantCulture, out uint v))
            return false;
        SetPickerRgb((int)((v >> 16) & 0xFF), (int)((v >> 8) & 0xFF), (int)(v & 0xFF));
        return true;
    }

    private void StartPickerHexEntry()
    {
        if (_cpTarget == null) return;
        string cur = $"{_cpTarget[0]:X2}{_cpTarget[1]:X2}{_cpTarget[2]:X2}";
#if ANDROID
        if (_androidPickerBusy) return;
        _androidPickerBusy = true;
        _ = System.Threading.Tasks.Task.Run(async () =>
        {
            string? entered = await TextEntry.PromptAsync("Color", "Hex color (RRGGBB):", cur, password: false);
            _androidPickerBusy = false;
            if (!string.IsNullOrWhiteSpace(entered)) Interlocked.Exchange(ref _pendingAndroidHex, entered);
        });
#else
        _cpHexText = "";
        _cpEditingHex = true;
        TextEntry.Clear();
        TextEntry.Capturing = true;
#endif
    }

    private static void RgbToHsv(int r, int g, int b, out float h, out float s, out float v)
    {
        float rf = r / 255f, gf = g / 255f, bf = b / 255f;
        float max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
        float d = max - min;
        v = max;
        s = max <= 0f ? 0f : d / max;
        if (d <= 0f) { h = 0f; return; }
        if (max == rf) h = 60f * (((gf - bf) / d) % 6f);
        else if (max == gf) h = 60f * ((bf - rf) / d + 2f);
        else h = 60f * ((rf - gf) / d + 4f);
        if (h < 0f) h += 360f;
    }

    private static Color HsvToRgb(float h, float s, float v)
    {
        h = ((h % 360f) + 360f) % 360f;
        float c = v * s;
        float x = c * (1f - Math.Abs((h / 60f) % 2f - 1f));
        float m = v - c;
        (float r, float g, float b) = (int)(h / 60f) switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x),
        };
        return new Color((int)MathF.Round((r + m) * 255f), (int)MathF.Round((g + m) * 255f), (int)MathF.Round((b + m) * 255f));
    }

    /// <summary>
    /// Gradient textures for the picker (premultiplied alpha, as SpriteBatch expects): a white→clear ramp
    /// (saturation), a clear→black ramp (value) and the hue spectrum. Drawn over a hue-coloured square they
    /// give exactly V·(1 − S + S·hue), the HSV colour, at any size.
    /// </summary>
    private void EnsurePickerTextures()
    {
        if (_cpSatTex != null && !_cpSatTex.IsDisposed) return;
        var gd = _pixel.GraphicsDevice;
        const int n = 256;
        var sat = new Color[n];
        var val = new Color[n];
        var hue = new Color[n];
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)(n - 1);
            int a = (int)MathF.Round((1f - t) * 255f);
            sat[i] = new Color(a, a, a, a);
            val[i] = new Color(0, 0, 0, (int)MathF.Round(t * 255f));
            hue[i] = HsvToRgb(t * 360f, 1f, 1f);
        }
        _cpSatTex = new Texture2D(gd, n, 1); _cpSatTex.SetData(sat);
        _cpValTex = new Texture2D(gd, 1, n); _cpValTex.SetData(val);
        _cpHueTex = new Texture2D(gd, 1, n); _cpHueTex.SetData(hue);
    }

    /// <summary>
    /// The colour picker panel over the left pane: saturation/value square, vertical hue bar, old / new
    /// swatches, HEX (typed on PC, a prompt on Android), R G B readout and quick colours. Every control is
    /// large enough to drag with a finger; dragging works on the square and the bar like the other sliders.
    /// </summary>
    private void DrawColorPicker(SpriteBatch sb, Rectangle area, Color accent, float u, int sh)
    {
        if (_cpTarget == null) return;
        EnsurePickerTextures();
        _cpPanelRect = area;
        DrawRect(sb, area.X - 2, area.Y - 2, area.Width + 4, area.Height + 4, new Color(6, 7, 12));
        DrawBoxOutline(sb, area, new Color(16, 18, 30), accent * 0.8f);

        int pad = Math.Clamp(Sc(12, u), 8, Sc(16, u));
        int gap = Math.Clamp(Sc(10, u), 6, Sc(14, u));
        int titleF = Math.Clamp((int)(sh * 0.025f), 14, Sc(22, u));
        int tf = Math.Clamp((int)(sh * 0.020f), 12, Sc(18, u));
        int btnH = Math.Clamp(Sc(38, u), 32, Sc(46, u));
        int btnW = Math.Clamp(Sc(110, u), 84, Sc(140, u));
        var cur = new Color(_cpTarget[0], _cpTarget[1], _cpTarget[2]);
        var orig = new Color(_cpOriginal[0], _cpOriginal[1], _cpOriginal[2]);

        // Header: title + CANCEL / OK
        var okRect = new Rectangle(area.Right - pad - btnW, area.Y + pad, btnW, btnH);
        var cancelRect = new Rectangle(okRect.X - gap - btnW, okRect.Y, btnW, btnH);
        DrawText(sb, $"{ColorTargetNames[Math.Clamp(_selectedColorSlot, 0, 6)]}", new Vector2(area.X + pad, area.Y + pad + (btnH - titleF) * 0.4f),
            Color.White, titleF, 0.62f);
        DrawButton(sb, cancelRect, "CANCEL", cancelRect.Contains(_mousePos), new Color(0xFF, 0x55, 0x66), u);
        DrawButton(sb, okRect, "OK", okRect.Contains(_mousePos), new Color(0x44, 0xEE, 0x88), u);
        _creatorHits.Add(new HitBox { Rect = cancelRect, OnActivate = () => CloseColorPicker(cancel: true) });
        _creatorHits.Add(new HitBox { Rect = okRect, OnActivate = () => CloseColorPicker(cancel: false) });

        int bodyY = okRect.Bottom + gap;
        int bodyH = Math.Max(80, area.Bottom - pad - bodyY);
        int hueW = Math.Clamp(Sc(40, u), 30, Sc(52, u));
        int sideMin = Math.Clamp(Sc(230, u), 180, Sc(300, u));
        int square = Math.Max(80, Math.Min(bodyH, area.Width - pad * 2 - hueW - gap * 2 - sideMin));

        // Saturation (x) / value (y) square
        var sv = new Rectangle(area.X + pad, bodyY, square, square);
        DrawRect(sb, sv.X, sv.Y, sv.Width, sv.Height, HsvToRgb(_cpHue, 1f, 1f));
        sb.Draw(_cpSatTex!, sv, Color.White);
        sb.Draw(_cpValTex!, sv, Color.White);
        DrawBoxOutline(sb, new Rectangle(sv.X - 1, sv.Y - 1, sv.Width + 2, sv.Height + 2), Color.Transparent, Color.White * 0.25f);
        int mk = Math.Clamp(Sc(14, u), 10, Sc(20, u));
        int mx = sv.X + (int)MathF.Round(_cpSat * sv.Width);
        int my = sv.Y + (int)MathF.Round((1f - _cpVal) * sv.Height);
        DrawBoxOutline(sb, new Rectangle(mx - mk / 2 - 1, my - mk / 2 - 1, mk + 2, mk + 2), Color.Transparent, Color.Black);
        DrawBoxOutline(sb, new Rectangle(mx - mk / 2, my - mk / 2, mk, mk), cur, Color.White);
        _creatorSliders.Add(new SliderBar
        {
            TrackRect = sv,
            OnValue2D = (x, y) => { _cpSat = x; _cpVal = 1f - y; WritePickerColor(); },
        });

        // Hue bar (vertical, red at the top)
        var hueRect = new Rectangle(sv.Right + gap, bodyY, hueW, square);
        sb.Draw(_cpHueTex!, hueRect, Color.White);
        DrawBoxOutline(sb, new Rectangle(hueRect.X - 1, hueRect.Y - 1, hueRect.Width + 2, hueRect.Height + 2), Color.Transparent, Color.White * 0.25f);
        int hy = hueRect.Y + (int)MathF.Round(_cpHue / 360f * hueRect.Height);
        int knobH = Math.Max(6, Sc(8, u));
        DrawBoxOutline(sb, new Rectangle(hueRect.X - 4, hy - knobH / 2, hueRect.Width + 8, knobH), HsvToRgb(_cpHue, 1f, 1f), Color.White);
        _creatorSliders.Add(new SliderBar
        {
            TrackRect = hueRect,
            Vertical = true,
            OnValueRatio = t => { _cpHue = Math.Min(t * 360f, 359.9f); WritePickerColor(); },
        });

        // Right column: NEW | OLD swatches, HEX, RGB readout, quick colours
        int colX = hueRect.Right + gap * 2;
        int colW = Math.Max(120, area.Right - pad - colX);
        int swH = Math.Clamp((int)(square * 0.22f), Sc(34, u), Sc(64, u));
        int half = colW / 2;
        DrawRect(sb, colX, bodyY, half, swH, cur);
        DrawRect(sb, colX + half, bodyY, colW - half, swH, orig);
        DrawBoxOutline(sb, new Rectangle(colX, bodyY, colW, swH), Color.Transparent, Color.White * 0.35f);
        int lblF = Math.Max(11, tf - 2);
        DrawText(sb, "NEW", new Vector2(colX + 6, bodyY + swH + 2), Color.White * 0.6f, lblF, 0.46f);
        var oldRect = new Rectangle(colX + half, bodyY, colW - half, swH);
        DrawText(sb, "OLD (tap)", new Vector2(oldRect.X + 6, bodyY + swH + 2), Color.White * 0.6f, lblF, 0.46f);
        _creatorHits.Add(new HitBox { Rect = oldRect, OnActivate = () => SetPickerRgb(_cpOriginal[0], _cpOriginal[1], _cpOriginal[2]) });

        int hexY = bodyY + swH + lblF + Sc(10, u);
        _cpHexRect = new Rectangle(colX, hexY, colW, btnH);
        string hexShown = _cpEditingHex
            ? "#" + _cpHexText + (((int)(_cursorBlink * 2f) % 2 == 0) ? "|" : "")
            : $"#{_cpTarget[0]:X2}{_cpTarget[1]:X2}{_cpTarget[2]:X2}";
        DrawBoxOutline(sb, _cpHexRect, new Color(10, 12, 20), _cpEditingHex ? accent : Color.White * 0.3f);
        DrawText(sb, "HEX", new Vector2(_cpHexRect.X + 8, _cpHexRect.Y + (btnH - lblF) * 0.45f), Color.White * 0.5f, lblF, 0.46f);
        DrawText(sb, hexShown, new Vector2(_cpHexRect.X + Sc(52, u), _cpHexRect.Y + (btnH - tf) * 0.42f), Color.White, tf, 0.54f);
        _creatorHits.Add(new HitBox { Rect = _cpHexRect, OnActivate = StartPickerHexEntry });

        int rgbY = _cpHexRect.Bottom + Sc(6, u);
        DrawText(sb, $"R {_cpTarget[0]}   G {_cpTarget[1]}   B {_cpTarget[2]}", new Vector2(colX + 2, rgbY), Color.White * 0.7f, lblF, 0.48f);

        int qY = rgbY + lblF + Sc(10, u);
        const int perRow = 6;
        int qGap = Math.Max(4, Sc(6, u));
        int qs = Math.Clamp((colW - qGap * (perRow - 1)) / perRow, 22, Sc(48, u));
        int rows = (PickerQuickColors.Length + perRow - 1) / perRow;
        int maxRows = Math.Max(0, (area.Bottom - pad - qY + qGap) / (qs + qGap));
        for (int i = 0; i < PickerQuickColors.Length && i / perRow < Math.Min(rows, maxRows); i++)
        {
            uint v = PickerQuickColors[i];
            var qr = new Rectangle(colX + (i % perRow) * (qs + qGap), qY + (i / perRow) * (qs + qGap), qs, qs);
            var qc = new Color((int)((v >> 16) & 0xFF), (int)((v >> 8) & 0xFF), (int)(v & 0xFF));
            bool same = qc == cur;
            DrawBoxOutline(sb, qr, qc, same ? Color.White : (qr.Contains(_mousePos) ? Color.White * 0.7f : Color.Black * 0.6f));
            _creatorHits.Add(new HitBox { Rect = qr, OnActivate = () => SetPickerRgb(qc.R, qc.G, qc.B) });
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

        bool pointPreview = CreatorPreviewPointSampling;
        if (pointPreview)
        {
            sb.End();
            sb.Begin(samplerState: SamplerState.PointClamp);
        }
        DrawGameplayStrumlinePreview(sb, canvas, u, sh);
        if (pointPreview)
        {
            sb.End();
            sb.Begin(samplerState: SamplerState.LinearClamp);
        }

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
            : IsNmv
                ? $"NMV | RGB: {(_nmvColoring ? "ON" : "OFF")} | JSON: {(_nmvJson.HasFile ? "yes" : "defaults")}"
                : IsStagedEngine
                    ? $"{(IsPsych ? "Psych" : "V-Slice")} | " + (_stagedCache?.Error ?? (_stagedInfo.Length > 0 ? _stagedInfo : "pick the atlas"))
                    : $"Colorize: {(opts.ColorizeByLane ? "ON" : "OFF")} | FPS: {(int)opts.AnimFps}";
        bool line3Error = IsStagedEngine && _stagedCache?.Error != null;
        DrawText(sb, ShortName(line3, 46), new Vector2(sumBox.X + Sc(8, u), sumBox.Y + 4 + lineStep * 2),
            line3Error ? new Color(0xFF, 0x55, 0x66) : Color.White * 0.58f, lf, 0.48f);
    }

    private void DrawGameplayStrumlinePreview(SpriteBatch sb, Rectangle canvas, float u, int sh)
    {
        var opts = ActiveOptions;
        var mainCache = MainAtlasCache; // NMV / Psych: frames already coloured by the RGB shader bake
        bool isFmm = _creatorTab == CreatorTab.Fmm;
        float defaultScale = isFmm && _fmmNote.Preview != null && !_fmmNote.Preview.IsDisposed
            ? Math.Clamp(102f / Math.Max(1, _fmmNote.Preview.Width), 0.15f, 2.0f)
            : IsPixelSizedSkin ? _stagedNoteScale : 0.65f;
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
        if (!isFmm && _xmlMainPng.Preview != null && !_xmlMainPng.Preview.IsDisposed && mainCache == null)
        {
            var area = new Rectangle(canvas.X + 10, canvas.Y + 26, canvas.Width - 20, canvas.Height - 36);
            DrawThumbnail(sb, area, _xmlMainPng.Preview, new Color(0x44, 0xCC, 0xFF), u);
            DrawText(sb, "Pick .xml to animate",
                new Vector2(canvas.X + 10, canvas.Y + 6), new Color(0xFF, 0xBB, 0x44), colHdrF, 0.5f);
            return;
        }
        if (!isFmm && mainCache?.Error is string previewError)
            DrawText(sb, ShortName(previewError, 34), new Vector2(canvas.X + 8, canvas.Bottom - colHdrF - 8),
                new Color(0xFF, 0x55, 0x66), colHdrF, 0.5f);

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
            // NMV / Psych lane colours are baked into the frames (RGB shader), not a tint
            laneColors[i] = IsNmv || IsPsych ? Color.White : new Color(c[0], c[1], c[2]);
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
            else if (mainCache != null)
            {
                AtlasFrame? sf = lit
                    ? (mainCache.ConfirmFrames[lane] ?? mainCache.PressFrames[lane] ?? mainCache.StrumFrames[lane])
                    : mainCache.StrumFrames[lane];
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
            else if (mainCache?.HoldPieceFrames[n.Lane] is AtlasFrame hp)
            {
                Color baseC = laneColors[n.Lane] != Color.White
                    ? laneColors[n.Lane]
                    : (opts.ColorizeByLane ? PreviewLaneColors[n.Lane] : Color.White);
                Color hc = baseC * hAlpha;
                // Same scale as the note head (DrawAtlasFrameFit fits the note frame into notePx), so the
                // piece and the end cap keep the skin's own widths and the cap its own height, as in game.
                AtlasFrame? headFrame = mainCache.NoteFrames[n.Lane];
                float hs = headFrame != null
                    ? notePx / Math.Max(1, Math.Max(headFrame.Source.Width, headFrame.Source.Height))
                    : trailW / Math.Max(1, hp.Source.Width);
                int holdH = (int)(botY - topY);
                int pieceW = Math.Max(1, (int)Math.Round(hp.Source.Width * hs));
                var he = mainCache.HoldEndFrames[n.Lane];
                int capH = he != null ? Math.Min((int)Math.Round(he.Source.Height * hs), holdH) : 0;
                int stripH = holdH - capH;
                if (stripH > 0)
                    sb.Draw(hp.Texture, new Rectangle((int)Math.Round(cx - pieceW / 2f), (int)topY, pieceW, stripH), hp.Source, hc);
                if (capH > 0 && he != null)
                {
                    // A hold shorter than the cap shows only the cap's bottom part
                    int srcRows = Math.Max(1, (int)Math.Round(capH / hs));
                    var capSrc = new Rectangle(he.Source.X, he.Source.Bottom - Math.Min(srcRows, he.Source.Height),
                                               he.Source.Width, Math.Min(srcRows, he.Source.Height));
                    int capW = Math.Max(1, (int)Math.Round(he.Source.Width * hs));
                    sb.Draw(he.Texture, new Rectangle((int)Math.Round(cx - capW / 2f), (int)topY + stripH, capW, capH), capSrc, hc);
                }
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
            else if (mainCache != null)
            {
                AtlasFrame? cf = n.Kind switch
                {
                    1 => _xmlNegCache?.NoteFrames[n.Lane],
                    2 => _xmlPosCache?.NoteFrames[n.Lane],
                    _ => mainCache.NoteFrames[n.Lane]
                };
                bool hasCustom = cf != null;
                AtlasFrame? mf = cf ?? mainCache.NoteFrames[n.Lane];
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

    private void DrawButton(SpriteBatch sb, Rectangle r, string label, bool highlighted, Color accent, float u, bool enabled = true)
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
            Color.White * (!enabled ? 0.35f : highlighted ? 1f : 0.9f), size, 0.6f);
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

        lines.Add((style.NoteSystem == NoteSystemKind.Fmm ? "Type: Funky Maker"
                 : style.IsNightmareVision ? "Type: Nightmare Vision"
                 : style.IsVSlice ? (style.IsPixel ? "Type: V-Slice (Pixel)" : "Type: V-Slice")
                 : style.IsPsychEngine ? (style.IsPixel ? "Type: Psych Engine (Pixel)" : "Type: Psych Engine")
                 : "Type: Codename", false));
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
        string holdInfo = !holds ? "none" : (style.HasHoldCovers ? "included (+ hold covers)" : "included");
        lines.Add(($"Holds: {holdInfo}", false));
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
