using FunkyMakerPlayer.Managers;
using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FunkyMakerPlayer.Editors.ArrowCam
{
    /// <summary>
    /// Arrow Camera Editor (fork, 2026-11-29): marks areas of a strumline whose notes push the camera
    /// toward the pressed arrow, then builds the cameras, action packs / CameraSet events and note props
    /// that FunkyMaker needs for it. What it adds is listed in arrowcams.json inside the .fnmm, so it can
    /// be taken out or rebuilt later without touching anything the level's author made.
    /// </summary>
    public sealed partial class ArrowCamEditor : IEditor
    {
        private enum Phase { Loading, Ready, Error }

        // ── Core ─────────────────────────────────────────────────────────────
        private readonly string _levelPath;
        private readonly Texture2D _pixel;
        private readonly UiDraw _ui;
        private readonly NoteStyle? _noteStyle;
        private Phase _phase = Phase.Loading;
        private string? _error;
        private Task? _loadTask;

        private FnmmLevel? _level;                 // full level as loaded (sprites, music) — for the preview
        private LevelDocs? _baseDocs;              // the level's JSONs without anything this editor generated
        private readonly List<string> _loadWarnings = new();
        private List<ArrowCamArea> _areas = new();
        private ArrowCamArea _template = new();    // settings new areas start with (the last ones edited)

        // Result of the last generation
        private LevelDocs? _derived;
        private GenerationResult? _gen;
        private FnmmData? _derivedData;
        private FnmmEvents? _derivedEvents;
        private List<SceneCamera> _derivedCameras = new();
        private int _baseCameraCount;

        private struct GridNote
        {
            public float Sec, End;
            public int Lane, Idx, Press, Miss;
            public float Skin;
        }
        private readonly List<List<GridNote>> _gridNotes = new();   // per strumline

        private struct TimedNote
        {
            public float Sec, End;
            public int Sl, Lane, Press;
        }
        private List<TimedNote> _allNotes = new();                  // every note, sorted, for the preview
        private List<float> _eventTimes = new();                    // timeline event times (seconds), sorted

        // ── Editor state ─────────────────────────────────────────────────────
        private int _sl = 1;
        private int _selected = -1;               // index in _areas
        private double? _pendingStart;            // first click of a new area (seconds)
        private float _time;                      // playhead, seconds
        private float _zoom = 1f;
        private int _snapDivisor = 16;
        private static readonly int[] SNAP_VALUES = { 4, 8, 12, 16, 24, 32 };
        private float _songLength = 30f;

        private bool _playing;
        private readonly Chart.EditorAudioManager _audio = new();
        private int _playNoteIdx;

        private bool _modified;
        private bool _regenPending;
        private float _sinceRegen;
        private readonly Stack<string> _undo = new();
        private readonly Stack<string> _redo = new();
        private bool _changeOpen;

        private Task? _saveTask;
        private string? _saveError;
        private bool _exitAfterSave;
        private bool _confirmExitOpen;

        private string? _toast;
        private float _toastTimer;

        public bool BackPressed { get; private set; }
        public bool IsModified => _modified;
        public bool SavedInSession { get; private set; }
        public string LevelPath => _levelPath;
        public string LevelDisplayName => !string.IsNullOrWhiteSpace(_level?.LevelName) ? _level!.LevelName : Path.GetFileNameWithoutExtension(_levelPath);
        public bool IsPlayingAudio => _playing;

        public ArrowCamEditor(string levelPath, Texture2D pixel, SpriteFont? font, FontRenderer? fontRenderer, NoteStyle? noteStyle)
        {
            _levelPath = levelPath;
            _pixel = pixel;
            _ui = new UiDraw(pixel, font, fontRenderer);
            _noteStyle = noteStyle;
            _prevKb = LayoutKeyboard.GetState();
            _prevMouse = PointerInput.GetState();
            _loadTask = Task.Run(Load);
        }

        // ── Loading ──────────────────────────────────────────────────────────

        private void Load()
        {
            try
            {
                if (Directory.Exists(_levelPath))
                    throw new Exception("Unpacked level folders are not supported yet: open it once in the Chart Editor and save it as .fnmm.");

                byte[] header = new byte[2];
                using (var fs = File.OpenRead(_levelPath)) _ = fs.Read(header, 0, 2);
                if (header[0] != 0x50 || header[1] != 0x4B)
                    throw new Exception("Only .fnmm / .zip levels can be edited here (this one is a RAR or another format). Save it once from the Chart Editor first.");

                string dataText, sceneText, eventsText;
                ArrowCamFile? file = null;
                using (var zip = ZipFile.OpenRead(_levelPath))
                {
                    string prefix = FindPrefix(zip) ?? throw new Exception("data.json not found in the level.");
                    if (FnmmConverter.IsOldZip(zip, prefix))
                        throw new Exception("This level uses the old FunkyMaker format. Save it once from the Chart Editor to convert it, then come back.");
                    dataText = ReadEntry(zip, prefix + "data.json") ?? throw new Exception("data.json not found in the level.");
                    sceneText = ReadEntry(zip, prefix + "scene.json") ?? "{}";
                    eventsText = ReadEntry(zip, prefix + "events.json") ?? "{\"events\":[],\"action_packs\":[]}";
                    string? side = ReadEntry(zip, prefix + ArrowCamFile.EntryName);
                    if (side != null)
                    {
                        try { file = JsonSerializer.Deserialize<ArrowCamFile>(side); }
                        catch (Exception ex) { _loadWarnings.Add($"{ArrowCamFile.EntryName} could not be read ({ex.Message}); starting with no areas."); }
                    }
                }

                var docs = new LevelDocs
                {
                    Data = JsonNode.Parse(dataText) as JsonObject ?? throw new Exception("data.json is not a JSON object."),
                    Scene = JsonNode.Parse(sceneText) as JsonObject ?? new JsonObject(),
                    Events = JsonNode.Parse(eventsText) as JsonObject ?? new JsonObject(),
                };

                _level = FnmmLoader.Load(_levelPath);
                _audio.LoadFromLevel(_level);

                var baseDocs = docs.Clone();
                ArrowCamGenerator.Strip(baseDocs, file?.Generated, _loadWarnings);
                _baseDocs = baseDocs;
                _areas = file?.Areas ?? new List<ArrowCamArea>();
                if (_areas.Count > 0) _template = _areas[^1].Clone();

                int slCount = baseDocs.Strumlines.Count;
                _sl = slCount > 1 ? 1 : 0;
                Regenerate();
                ComputeSongLength();
                Console.WriteLine($"[ArrowCam] Loaded {_levelPath}: {_areas.Count} area(s), {_baseCameraCount} camera(s) of the level");
            }
            catch (Exception ex)
            {
                _error = ex.Message;
                Console.WriteLine($"[ArrowCam] Load error: {ex}");
            }
        }

        private static string? FindPrefix(ZipArchive zip)
        {
            if (zip.Entries.Any(e => e.FullName.Replace('\\', '/').Equals("data.json", StringComparison.OrdinalIgnoreCase))) return "";
            var nested = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').EndsWith("/data.json", StringComparison.OrdinalIgnoreCase));
            return nested == null ? null : nested.FullName.Replace('\\', '/')[..^"data.json".Length];
        }

        private static ZipArchiveEntry? FindEntry(ZipArchive zip, string name) =>
            zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals(name, StringComparison.OrdinalIgnoreCase));

        private static string? ReadEntry(ZipArchive zip, string name)
        {
            var e = FindEntry(zip, name);
            if (e == null) return null;
            using var sr = new StreamReader(e.Open()); // drops a BOM
            return sr.ReadToEnd();
        }

        private void ComputeSongLength()
        {
            float len = 30f;
            if (_audio.HasAudioTrack && _audio.Duration > 0f) len = Math.Max(len, _audio.Duration / 1000f);
            if (_allNotes.Count > 0) len = Math.Max(len, _allNotes.Max(n => n.End) + 2f);
            _songLength = len;
        }

        // ── Generation ───────────────────────────────────────────────────────

        private void Regenerate()
        {
            if (_baseDocs == null) return;
            var derived = _baseDocs.Clone();
            var gen = ArrowCamGenerator.Generate(derived, _areas);
            _baseCameraCount = _baseDocs.Cameras.Count;

            var data = FnmmLoader.TryParseJson<FnmmData>(Utf8(derived.Data)) ?? new FnmmData();
            var events = FnmmLoader.TryParseJson<FnmmEvents>(Utf8(derived.Events)) ?? new FnmmEvents();
            var scene = FnmmLoader.TryParseJson<FnmmScene>(Utf8(derived.Scene)) ?? new FnmmScene();
            foreach (var c in scene.Cameras)
            {
                if (c.NestedPosition != null)
                {
                    c.X = c.NestedPosition.X;
                    c.Y = c.NestedPosition.Y;
                    c.UsesNestedPositionFormat = true;
                }
            }

            _gridNotes.Clear();
            var all = new List<TimedNote>();
            for (int s = 0; s < data.Strumlines.Count; s++)
            {
                var list = new List<GridNote>();
                var sl = data.Strumlines[s];
                for (int lane = 0; lane < Math.Min(4, sl.Count); lane++)
                {
                    for (int i = 0; i < sl[lane].Count; i++)
                    {
                        var n = sl[lane][i];
                        float st = data.ToSeconds(n.Start);
                        float en = n.Duration > 0 ? data.ToSeconds(n.Start + n.Duration) : st;
                        list.Add(new GridNote { Sec = st, End = en, Lane = lane, Idx = i, Press = (int)n.Props.OnPressEvent, Miss = (int)n.Props.OnMissEvent, Skin = n.Props.Skin });
                        all.Add(new TimedNote { Sec = st, End = en, Sl = s, Lane = lane, Press = (int)n.Props.OnPressEvent });
                    }
                }
                _gridNotes.Add(list);
            }
            all.Sort((a, b) => a.Sec != b.Sec ? a.Sec.CompareTo(b.Sec) : a.Lane.CompareTo(b.Lane));

            _derived = derived;
            _gen = gen;
            _derivedData = data;
            _derivedEvents = events;
            _derivedCameras = scene.Cameras;
            _allNotes = all;
            _eventTimes = events.Events.Select(e => data.ToSeconds(e.Time)).OrderBy(x => x).ToList();
            _regenPending = false;
            _sinceRegen = 0f;
            _previewNeedsRebuild = true;
        }

        private static byte[] Utf8(JsonObject o) => Encoding.UTF8.GetBytes(o.ToJsonString(LevelDocs.WriteOptions));

        // ── Edits & undo ─────────────────────────────────────────────────────

        private ArrowCamArea? Selected => _selected >= 0 && _selected < _areas.Count ? _areas[_selected] : null;

        private string Snapshot() => JsonSerializer.Serialize(new { a = _areas, s = _selected });

        private void Restore(string snap)
        {
            using var doc = JsonDocument.Parse(snap);
            _areas = JsonSerializer.Deserialize<List<ArrowCamArea>>(doc.RootElement.GetProperty("a").GetRawText()) ?? new();
            _selected = doc.RootElement.GetProperty("s").GetInt32();
            if (_selected >= _areas.Count) _selected = -1;
            _modified = true;
            _regenPending = true;
        }

        /// <summary>Starts one undo step; everything until the mouse is released belongs to it.</summary>
        private void BeginChange()
        {
            if (_changeOpen) return;
            _undo.Push(Snapshot());
            _redo.Clear();
            _changeOpen = true;
        }

        private void AreasChanged()
        {
            _modified = true;
            _regenPending = true;
        }

        private Action EditSelected(Action<ArrowCamArea> change) => () =>
        {
            var a = Selected;
            if (a == null) return;
            BeginChange();
            change(a);
            _template = a.Clone();
            AreasChanged();
        };

        private void Undo()
        {
            if (_undo.Count == 0) return;
            _redo.Push(Snapshot());
            Restore(_undo.Pop());
            ShowToast("Undo");
        }

        private void Redo()
        {
            if (_redo.Count == 0) return;
            _undo.Push(Snapshot());
            Restore(_redo.Pop());
            ShowToast("Redo");
        }

        private void CreateArea(double a, double b)
        {
            double start = Math.Min(a, b), end = Math.Max(a, b);
            if (end - start < 0.02) { ShowToast("The area needs some length"); return; }
            BeginChange();
            var area = _template.Clone();
            area.Strumline = _sl;
            area.Start = start;
            area.End = end;
            area.BaseCamera = -1;
            area.BaseCameraValues = null;
            _areas.Add(area);
            _selected = _areas.Count - 1;
            AreasChanged();
            _changeOpen = false;
            UiSfx.Play(UiSound.Toggle);
        }

        private void DeleteSelected()
        {
            if (Selected == null) return;
            BeginChange();
            _areas.RemoveAt(_selected);
            _selected = -1;
            AreasChanged();
            _changeOpen = false;
            ShowToast("Area deleted");
        }

        private void ApplySettingsToAll()
        {
            var src = Selected;
            if (src == null || _areas.Count < 2) return;
            BeginChange();
            foreach (var a in _areas)
                if (!ReferenceEquals(a, src)) a.CopySettingsFrom(src);
            AreasChanged();
            _changeOpen = false;
            ShowToast($"Settings copied to {_areas.Count - 1} area(s)");
        }

        private void CycleBaseCamera(int dir)
        {
            var a = Selected;
            if (a == null) return;
            int n = _baseCameraCount;
            if (n == 0) return;
            // -1 (auto), 0 .. n-1
            int v = a.BaseCamera < -1 || a.BaseCamera >= n ? -1 : a.BaseCamera;
            v += dir;
            if (v < -1) v = n - 1;
            if (v >= n) v = -1;
            EditSelected(x =>
            {
                x.BaseCamera = v;
                if (v >= 0 && _baseDocs != null)
                {
                    var (cx, cy, cs) = ArrowCamGenerator.ReadCamera(_baseDocs.Cameras[v]);
                    x.BaseCameraValues = new[] { cx, cy, cs };
                }
                else x.BaseCameraValues = null;
            })();
        }

        private static readonly string[] EASINGS = { "default", "linear", "quad", "cubic", "circ", "sine", "expo", "bounce" };

        private static string CycleEasing(string cur, int dir)
        {
            int i = Array.IndexOf(EASINGS, cur);
            if (i < 0) i = 0;
            return EASINGS[(i + dir + EASINGS.Length) % EASINGS.Length];
        }

        private static double Step(double v, double d, double min, double max) => Math.Round(Math.Clamp(v + d, min, max), 4);

        // ── Saving ───────────────────────────────────────────────────────────

        private void Save(bool exitAfter = false)
        {
            if (_saveTask != null || _derived == null || _gen == null) return;
            if (_regenPending) Regenerate();
            PausePlayback();
            var derived = _derived;
            var file = new ArrowCamFile
            {
                Areas = _areas.Select(a => a.Clone()).ToList(),
                Generated = _gen.Tracking,
            };
            _exitAfterSave = exitAfter;
            _saveError = null;
            ShowToast("Saving...");
            _saveTask = Task.Run(() =>
            {
                try { WriteLevel(_levelPath, derived, file); }
                catch (Exception ex) { _saveError = ex.Message; Console.WriteLine($"[ArrowCam] Save error: {ex}"); }
            });
        }

        /// <summary>
        /// Rewrites the .fnmm with the new data/scene/events JSONs and arrowcams.json; every other entry is
        /// copied as it is. The first save of a level also keeps a copy in mods/levels/Backups.
        /// </summary>
        private static void WriteLevel(string path, LevelDocs docs, ArrowCamFile file)
        {
            string tmp = path + ".arrowcam.tmp";
            using (var src = ZipFile.OpenRead(path))
            {
                string prefix = FindPrefix(src) ?? "";
                var replace = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    [prefix + "data.json"] = docs.Data.ToJsonString(LevelDocs.WriteOptions),
                    [prefix + "scene.json"] = docs.Scene.ToJsonString(LevelDocs.WriteOptions),
                    [prefix + "events.json"] = docs.Events.ToJsonString(LevelDocs.WriteOptions),
                };
                bool writeSide = file.Areas.Count > 0 || !file.Generated.IsEmpty;
                if (writeSide)
                    replace[prefix + ArrowCamFile.EntryName] = JsonSerializer.Serialize(file, new JsonSerializerOptions { WriteIndented = true });

                using var fs = File.Create(tmp);
                using var dst = new ZipArchive(fs, ZipArchiveMode.Create);
                var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in src.Entries)
                {
                    string norm = e.FullName.Replace('\\', '/');
                    if (norm.Equals(prefix + ArrowCamFile.EntryName, StringComparison.OrdinalIgnoreCase) && !writeSide) continue;
                    if (replace.TryGetValue(norm, out var text))
                    {
                        if (!written.Add(norm)) continue;
                        WriteText(dst, e.FullName, text);
                        continue;
                    }
                    if (norm.EndsWith('/')) { dst.CreateEntry(e.FullName); continue; }
                    bool packed = norm.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || norm.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase);
                    var ne = dst.CreateEntry(e.FullName, packed ? CompressionLevel.Fastest : CompressionLevel.Optimal);
                    ne.LastWriteTime = e.LastWriteTime;
                    using var es = e.Open();
                    using var ns = ne.Open();
                    es.CopyTo(ns);
                }
                foreach (var (name, text) in replace)
                    if (!written.Contains(name)) WriteText(dst, name, text);
            }

            Common.BackupManager.CreateBackupIfNeeded(path);
            File.Move(tmp, path, overwrite: true);
            Console.WriteLine($"[ArrowCam] Saved {path}: {file.Areas.Count} area(s), {file.Generated.Cameras.Count} camera(s), {file.Generated.Packs.Count} pack(s), {file.Generated.Events.Count} event action(s)");
        }

        private static void WriteText(ZipArchive zip, string name, string text)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var s = e.Open();
            var bytes = new UTF8Encoding(false).GetBytes(text);
            s.Write(bytes, 0, bytes.Length);
        }

        private void PollSave()
        {
            if (_saveTask == null || !_saveTask.IsCompleted) return;
            _saveTask = null;
            if (_saveError != null)
            {
                UiSfx.Play(UiSound.Error);
                ShowToast($"Save failed: {_saveError}");
                _exitAfterSave = false;
                return;
            }
            _modified = false;
            SavedInSession = true;
            UiSfx.Play(UiSound.Save);
            ShowToast($"Saved {Path.GetFileName(_levelPath)}");
            if (_exitAfterSave) RequestBack(force: true);
        }

        private void RequestBack(bool force = false)
        {
            if (!force && _modified) { _confirmExitOpen = true; return; }
            PausePlayback();
            _audio.Stop();
            BackPressed = true;
        }

        private void ShowToast(string msg)
        {
            _toast = msg;
            _toastTimer = 2.6f;
        }

        // ── Playback ─────────────────────────────────────────────────────────

        private void TogglePlay()
        {
            if (_playing) { PausePlayback(); return; }
            _playing = true;
            UiSfx.Play(UiSound.Toggle);
            if (_audio.HasAudioTrack)
            {
                _audio.Seek(_time * 1000f);
                _audio.Play();
            }
            SyncPreviewToTime(_time);
            _playNoteIdx = FirstNoteAfter(_time);
        }

        private void PausePlayback()
        {
            if (!_playing) return;
            _playing = false;
            _audio.Pause();
            _previewNeedsSeek = true;
        }

        public void PausePlaybackFromFocusLoss() => PausePlayback();

        private void SeekTo(float sec)
        {
            _scrollTarget = null;
            _time = Math.Clamp(sec, 0f, _songLength);
            if (_playing)
            {
                if (_audio.HasAudioTrack) _audio.Seek(_time * 1000f);
                SyncPreviewToTime(_time);
                _playNoteIdx = FirstNoteAfter(_time);
            }
            // Paused: UpdatePreviewPaused follows _time (stepping forward, or replaying when going back).
        }

        /// <summary>Where the mouse wheel is taking the playhead; _time eases toward it (smooth scrolling).</summary>
        private float? _scrollTarget;

        private void ScrollBy(float seconds)
        {
            _scrollTarget = Math.Clamp((_scrollTarget ?? _time) + seconds, 0f, _songLength);
        }

        private void UpdateSmoothScroll(float dt)
        {
            if (_scrollTarget is not float target) return;
            if (_playing) { _scrollTarget = null; return; }
            float k = 1f - MathF.Exp(-18f * dt);
            _time += (target - _time) * k;
            if (MathF.Abs(target - _time) < 0.0015f) { _time = target; _scrollTarget = null; }
        }

        // Dev harness (FMP_OPEN=arrowcam:area:seconds): applied once the level has loaded.
        private int _devArea = -1;
        private float _devTime = -1f;
        public void DevSelect(int area, float seconds) { _devArea = area; _devTime = seconds; }

        private void ApplyDevSelect()
        {
            if (_devArea >= 0 && _devArea < _areas.Count) { _selected = _devArea; _sl = _areas[_devArea].Strumline; }
            if (_devTime >= 0f) SeekTo(_devTime);
            _devArea = -1;
            _devTime = -1f;
        }

        public void DisposeResources()
        {
            _audio.Dispose();
            DisposePreview();
        }
    }
}
