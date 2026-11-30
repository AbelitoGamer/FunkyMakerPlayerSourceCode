using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FunkyMakerPlayer.Editors.ArrowCam;

/// <summary>
/// The level's data.json / scene.json / events.json as raw JSON trees. The editor never goes through
/// the player's models to write them, so fields the player doesn't know about survive a save.
/// </summary>
public sealed class LevelDocs
{
    public JsonObject Data { get; init; } = new();
    public JsonObject Scene { get; init; } = new();
    public JsonObject Events { get; init; } = new();

    public LevelDocs Clone() => new()
    {
        Data = (JsonObject)Data.DeepClone(),
        Scene = (JsonObject)Scene.DeepClone(),
        Events = (JsonObject)Events.DeepClone(),
    };

    public float Version => (float)(ArrowCamGenerator.Num(Data["version"]) ?? 0);
    public float Bpm => (float)(ArrowCamGenerator.Num(Data["bpm"]) ?? 0);
    public bool TimesAreSeconds => FnmmTimeConverter.AreTimesInSeconds(Version, Bpm);

    // Same rule as FnmmTimeConverter (beats only when version < 2 and bpm > 0), in double precision.
    public double ToSec(double units) => TimesAreSeconds ? units : units * 60.0 / Bpm;
    public double ToUnits(double sec) => TimesAreSeconds ? sec : sec * Bpm / 60.0;

    /// <summary>strumlines → lanes → notes (FunkyMaker writes "strumLines"; any casing is accepted).</summary>
    public JsonArray Strumlines
    {
        get
        {
            foreach (var kv in Data)
                if (string.Equals(kv.Key, "strumlines", StringComparison.OrdinalIgnoreCase) && kv.Value is JsonArray a)
                    return a;
            var created = new JsonArray();
            Data["strumLines"] = created;
            return created;
        }
    }

    public JsonArray Cameras => GetOrCreateArray(Scene, "cameras");
    public JsonArray Objects => GetOrCreateArray(Scene, "objects");
    public JsonArray EventList => GetOrCreateArray(Events, "events");
    public JsonArray Packs => GetOrCreateArray(Events, "action_packs");

    private static JsonArray GetOrCreateArray(JsonObject o, string key)
    {
        if (o[key] is JsonArray a) return a;
        var created = new JsonArray();
        o[key] = created;
        return created;
    }

    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
}

public enum NoteCamKind : byte { None = 0, Pack = 1, Event = 2, Chord = 3 }

public readonly record struct NoteMark(int Area, NoteCamKind Kind, int Direction);

public sealed class AreaReport
{
    public int ResolvedBase = -1;
    public bool BaseWasAuto;
    public readonly int[] DirectionCameras = { -1, -1, -1, -1 };
    public int Notes, ViaPacks, ViaEvents, Returns, NewCameras, NewPacks, Overlapping;
    public bool Skipped;
    public readonly List<string> Warnings = new();
}

public sealed class GenerationResult
{
    public ArrowCamTracking Tracking = new();
    public List<AreaReport> Reports = new();
    /// <summary>(strumline, lane, index in the lane's JSON array) → what the note got.</summary>
    public Dictionary<(int Sl, int Lane, int Idx), NoteMark> Marks = new();
    public List<string> Warnings = new();
    public int TotalCameras, TotalPacks, GeneratedEvents;
}

/// <summary>
/// Turns arrow-camera areas into cameras, action packs, note props and CameraSet events, and takes
/// out what a previous run added (<see cref="Strip"/>). Everything works on <see cref="LevelDocs"/>.
/// </summary>
public static class ArrowCamGenerator
{
    /// <summary>Lane order is left, down, up, right; world Y grows downward.</summary>
    private static readonly int[] DirX = { -1, 0, 0, 1 };
    private static readonly int[] DirY = { 0, 1, -1, 0 };
    public static readonly string[] DirectionNames = { "LEFT", "DOWN", "UP", "RIGHT" };

    /// <summary>FunkyMaker's editor UI only lets you pick cameras 0-49; the game itself has no limit (owner, 2026-11-29).</summary>
    public const int FmmCameraLimit = 50;

    private const double TimeEps = 1e-4;

    // ── JSON helpers ─────────────────────────────────────────────────────────

    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        if (v.TryGetValue<JsonElement>(out var el))
        {
            if (el.ValueKind == JsonValueKind.Number) return el.GetDouble();
            if (el.ValueKind == JsonValueKind.String &&
                double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ps)) return ps;
            return null;
        }
        if (v.TryGetValue<string>(out var s) &&
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p)) return p;
        return null;
    }

    private static string? Str(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue<string>(out var s)) return s;
        if (v.TryGetValue<JsonElement>(out var el) && el.ValueKind == JsonValueKind.String) return el.GetString();
        return null;
    }

    /// <summary>Sorted keys, numbers rounded to 6 decimals: the same pack/action written by FunkyMaker in another key order still matches.</summary>
    public static string Canonical(JsonNode? n)
    {
        var sb = new StringBuilder();
        WriteCanonical(n, sb);
        return sb.ToString();
    }

    private static void WriteCanonical(JsonNode? n, StringBuilder sb)
    {
        switch (n)
        {
            case null: sb.Append("null"); return;
            case JsonObject o:
                sb.Append('{');
                bool first = true;
                foreach (var kv in o.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    if (!first) sb.Append(',');
                    first = false;
                    sb.Append(JsonValue.Create(kv.Key).ToJsonString()).Append(':');
                    WriteCanonical(kv.Value, sb);
                }
                sb.Append('}');
                return;
            case JsonArray a:
                sb.Append('[');
                for (int i = 0; i < a.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    WriteCanonical(a[i], sb);
                }
                sb.Append(']');
                return;
            case JsonValue v:
                if (Num(v) is double d && (Str(v) == null))
                {
                    sb.Append(Math.Round(d, 6).ToString("R", CultureInfo.InvariantCulture));
                    return;
                }
                if (Str(v) is string s) { sb.Append(JsonValue.Create(s).ToJsonString()); return; }
                if (v.TryGetValue<bool>(out var b)) { sb.Append(b ? "true" : "false"); return; }
                if (v.TryGetValue<JsonElement>(out var el))
                {
                    if (el.ValueKind == JsonValueKind.True) { sb.Append("true"); return; }
                    if (el.ValueKind == JsonValueKind.False) { sb.Append("false"); return; }
                }
                sb.Append(v.ToJsonString());
                return;
        }
    }

    public static (double X, double Y, double Scale) ReadCamera(JsonNode? cam)
    {
        if (cam is not JsonObject o) return (0, 0, 1);
        double x, y;
        if (o["position"] is JsonObject p)
        {
            x = Num(p["x"]) ?? 0;
            y = Num(p["y"]) ?? 0;
        }
        else
        {
            x = Num(o["x"]) ?? 0;
            y = Num(o["y"]) ?? 0;
        }
        return (x, y, Num(o["scale"]) ?? 1);
    }

    private static JsonObject MakeCamera(JsonNode template, double x, double y)
    {
        var c = template is JsonObject t ? (JsonObject)t.DeepClone() : new JsonObject { ["scale"] = 1.0 };
        if (c["position"] is JsonObject p)
        {
            p["x"] = x;
            p["y"] = y;
        }
        else
        {
            c["x"] = x;
            c["y"] = y;
        }
        return c;
    }

    private static bool SameCamera((double X, double Y, double Scale) a, double x, double y, double s) =>
        Math.Abs(a.X - x) < 0.01 && Math.Abs(a.Y - y) < 0.01 && Math.Abs(a.Scale - s) < 1e-4;

    /// <summary>Same key order as FunkyMaker writes (props first, then type).</summary>
    public static JsonObject CameraSetAction(int target, double transitionTime, string unit, string easing) => new()
    {
        ["props"] = new JsonObject
        {
            ["mode"] = "focus",
            ["easingType"] = easing,
            ["transitionTime"] = transitionTime,
            ["target"] = (double)target,
            ["transitionTimeUnit"] = unit,
        },
        ["type"] = "CameraSet",
    };

    private static IEnumerable<JsonObject> ActionsOf(JsonNode? holder)
    {
        if (holder is JsonObject o && o["actions"] is JsonArray acts)
            foreach (var a in acts)
                if (a is JsonObject ao) yield return ao;
    }

    /// <summary>Every action in the level: timeline events and action packs.</summary>
    private static IEnumerable<JsonObject> AllActions(LevelDocs d)
    {
        foreach (var ev in d.EventList)
            foreach (var a in ActionsOf(ev)) yield return a;
        foreach (var p in d.Packs)
            foreach (var a in ActionsOf(p)) yield return a;
    }

    private static string? TypeOf(JsonObject action) => Str(action["type"]);

    private static bool IsCameraTargetAction(JsonObject action, out JsonObject props)
    {
        props = null!;
        if (TypeOf(action) != "CameraSet" || action["props"] is not JsonObject p) return false;
        if (Str(p["mode"]) == "auto") return false;
        if (Num(p["target"]) == null) return false;
        props = p;
        return true;
    }

    private static IEnumerable<(JsonObject Note, int Sl, int Lane, int Idx)> AllNotes(LevelDocs d)
    {
        var sls = d.Strumlines;
        for (int s = 0; s < sls.Count; s++)
        {
            if (sls[s] is not JsonArray lanes) continue;
            for (int l = 0; l < lanes.Count; l++)
            {
                if (lanes[l] is not JsonArray notes) continue;
                for (int i = 0; i < notes.Count; i++)
                    if (notes[i] is JsonObject n) yield return (n, s, l, i);
            }
        }
    }

    private static JsonObject PropsOf(JsonObject note)
    {
        if (note["props"] is JsonObject p) return p;
        p = new JsonObject { ["skin"] = 0.0, ["onPressEvent"] = -1.0, ["onMissEvent"] = -1.0 };
        note["props"] = p;
        return p;
    }

    private static int NoteField(JsonObject note, string field) =>
        note["props"] is JsonObject p && Num(p[field]) is double v ? (int)v : -1;

    // ── Index removal with renumbering ──────────────────────────────────────

    private static int Remap(int oldIdx, List<int> removedSorted)
    {
        int below = 0;
        foreach (var r in removedSorted) { if (r < oldIdx) below++; else break; }
        return oldIdx - below;
    }

    /// <summary>Removes cameras and renumbers every CameraSet target and scene object "camera" after them.</summary>
    private static void RemoveCameras(LevelDocs d, ICollection<int> remove)
    {
        if (remove.Count == 0) return;
        var sorted = remove.OrderBy(i => i).ToList();
        foreach (var a in AllActions(d))
        {
            if (!IsCameraTargetAction(a, out var p)) continue;
            int t = (int)Num(p["target"])!.Value;
            if (t >= 0) p["target"] = (double)Remap(t, sorted);
        }
        foreach (var o in d.Objects)
        {
            if (o is not JsonObject obj || Num(obj["camera"]) is not double c || c < 0) continue;
            obj["camera"] = JsonValue.Create(Remap((int)c, sorted));
        }
        var cams = d.Cameras;
        for (int k = sorted.Count - 1; k >= 0; k--)
            if (sorted[k] < cams.Count) cams.RemoveAt(sorted[k]);
    }

    /// <summary>Removes packs and renumbers note onPressEvent/onMissEvent and RunActionPack after them.</summary>
    private static void RemovePacks(LevelDocs d, ICollection<int> remove)
    {
        if (remove.Count == 0) return;
        var sorted = remove.OrderBy(i => i).ToList();
        foreach (var (note, _, _, _) in AllNotes(d))
        {
            if (note["props"] is not JsonObject p) continue;
            foreach (var field in new[] { "onPressEvent", "onMissEvent" })
                if (Num(p[field]) is double v && v >= 0) p[field] = (double)Remap((int)v, sorted);
        }
        foreach (var a in AllActions(d))
        {
            if (TypeOf(a) != "RunActionPack" || a["props"] is not JsonObject p) continue;
            if (Num(p["actionPack"]) is double v && v >= 0) p["actionPack"] = (double)Remap((int)v, sorted);
        }
        var packs = d.Packs;
        for (int k = sorted.Count - 1; k >= 0; k--)
            if (sorted[k] < packs.Count) packs.RemoveAt(sorted[k]);
    }

    private static int Locate(int count, int hint, Func<int, bool> match, HashSet<int> claimed)
    {
        if (hint >= 0 && hint < count && !claimed.Contains(hint) && match(hint)) return hint;
        for (int i = 0; i < count; i++)
            if (!claimed.Contains(i) && match(i)) return i;
        return -1;
    }

    // ── Strip ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Takes out what <paramref name="tr"/> says a previous run added. Anything the user changed since
    /// (values no longer match) or now uses from their own events/notes is left alone.
    /// </summary>
    public static void Strip(LevelDocs d, ArrowCamTracking? tr, List<string> warnings)
    {
        if (tr == null || tr.IsEmpty) return;

        // 1. Find our packs (by fingerprint; index first).
        var packs = d.Packs;
        var packCanon = packs.Select(p => Canonical(p)).ToList();
        var ownedPacks = new HashSet<int>();
        int lostPacks = 0;
        foreach (var tp in tr.Packs)
        {
            int idx = Locate(packs.Count, tp.Index, i => packCanon[i] == tp.Fingerprint, ownedPacks);
            if (idx >= 0) ownedPacks.Add(idx); else lostPacks++;
        }

        // 2. Give the notes back their empty props (only if they still point at the pack we gave them).
        int lostNotes = 0;
        foreach (var tn in tr.Notes)
        {
            var note = FindNote(d, tn.Strumline, tn.Lane, tn.Start);
            if (note == null) { lostNotes++; continue; }
            int v = NoteField(note, tn.Field);
            if (v >= 0 && v < packCanon.Count && packCanon[v] == tn.PackFingerprint) PropsOf(note)[tn.Field] = -1.0;
            else lostNotes++;
        }

        // 3. Remove our timeline actions.
        var events = d.EventList;
        int lostEvents = 0;
        foreach (var te in tr.Events)
        {
            bool removed = false;
            for (int e = 0; e < events.Count && !removed; e++)
            {
                if (events[e] is not JsonObject ev || Num(ev["time"]) is not double t || Math.Abs(t - te.Time) > TimeEps) continue;
                if (ev["actions"] is not JsonArray acts) continue;
                for (int a = 0; a < acts.Count; a++)
                {
                    if (Canonical(acts[a]) != te.Fingerprint) continue;
                    acts.RemoveAt(a);
                    if (acts.Count == 0) events.RemoveAt(e);
                    removed = true;
                    break;
                }
            }
            if (!removed) lostEvents++;
        }

        // 4. Remove our packs that nothing else uses now.
        var packRefs = new HashSet<int>();
        foreach (var (note, _, _, _) in AllNotes(d))
        {
            packRefs.Add(NoteField(note, "onPressEvent"));
            packRefs.Add(NoteField(note, "onMissEvent"));
        }
        foreach (var a in AllActions(d))
            if (TypeOf(a) == "RunActionPack" && a["props"] is JsonObject rp && Num(rp["actionPack"]) is double ap)
                packRefs.Add((int)ap);
        var keptPacks = ownedPacks.Where(packRefs.Contains).ToList();
        RemovePacks(d, ownedPacks.Where(i => !packRefs.Contains(i)).ToList());

        // 5. Same for cameras (CameraSet targets anywhere, scene objects' "camera").
        var cams = d.Cameras;
        var camVals = cams.Select(ReadCamera).ToList();
        var ownedCams = new HashSet<int>();
        int lostCams = 0;
        foreach (var tc in tr.Cameras)
        {
            int idx = Locate(cams.Count, tc.Index, i => SameCamera(camVals[i], tc.X, tc.Y, tc.Scale), ownedCams);
            if (idx >= 0) ownedCams.Add(idx); else lostCams++;
        }
        var camRefs = new HashSet<int>();
        foreach (var a in AllActions(d))
            if (IsCameraTargetAction(a, out var p)) camRefs.Add((int)Num(p["target"])!.Value);
        foreach (var o in d.Objects)
            if (o is JsonObject obj && Num(obj["camera"]) is double c) camRefs.Add((int)c);
        var keptCams = ownedCams.Where(camRefs.Contains).ToList();
        RemoveCameras(d, ownedCams.Where(i => !camRefs.Contains(i)).ToList());

        if (keptPacks.Count > 0)
            warnings.Add($"{keptPacks.Count} generated action pack(s) are also used by the level's own notes/events: kept as yours.");
        if (keptCams.Count > 0)
            warnings.Add($"{keptCams.Count} generated camera(s) are also used by the level's own events/objects: kept as yours.");
        if (lostPacks + lostCams > 0)
            warnings.Add($"{lostPacks + lostCams} generated camera(s)/pack(s) were changed outside this editor: left untouched.");
        if (lostEvents + lostNotes > 0)
            warnings.Add($"{lostEvents} generated event(s) and {lostNotes} note(s) were moved or changed outside this editor: left untouched.");
    }

    private static JsonObject? FindNote(LevelDocs d, int sl, int lane, double start)
    {
        var sls = d.Strumlines;
        if (sl < 0 || sl >= sls.Count || sls[sl] is not JsonArray lanes) return null;
        if (lane < 0 || lane >= lanes.Count || lanes[lane] is not JsonArray notes) return null;
        foreach (var n in notes)
            if (n is JsonObject o && Num(o["start"]) is double s && Math.Abs(s - start) <= TimeEps) return o;
        return null;
    }

    // ── Generate ────────────────────────────────────────────────────────────

    /// <summary>The level's own timeline CameraSet events (seconds, target; -1 = auto).</summary>
    public static List<(double Sec, int Target)> TimelineCameraSets(LevelDocs d)
    {
        var list = new List<(double, int)>();
        foreach (var ev in d.EventList)
        {
            if (ev is not JsonObject eo || Num(eo["time"]) is not double t) continue;
            foreach (var a in ActionsOf(eo))
            {
                if (TypeOf(a) != "CameraSet" || a["props"] is not JsonObject p) continue;
                int target = Str(p["mode"]) == "auto" ? -1 : (int)(Num(p["target"]) ?? -1);
                list.Add((d.ToSec(t), target));
            }
        }
        list.Sort((a, b) => a.Item1.CompareTo(b.Item1));
        return list;
    }

    /// <summary>The camera the level's own events have focused at <paramref name="sec"/>, or -1.</summary>
    public static int FocusedCameraAt(List<(double Sec, int Target)> sets, int cameraCount, double sec)
    {
        int found = -1;
        foreach (var (t, target) in sets)
        {
            if (t > sec + 0.02) break;
            found = target >= 0 && target < cameraCount ? target : -1;
        }
        return found;
    }

    private sealed class AreaNote
    {
        public int Lane, Idx;
        public double Start, End;
        public JsonObject Json = null!;
    }

    /// <summary>
    /// Applies <paramref name="areas"/> to <paramref name="d"/> (already stripped) and returns what was added.
    /// </summary>
    public static GenerationResult Generate(LevelDocs d, IReadOnlyList<ArrowCamArea> areas)
    {
        var res = new GenerationResult();
        var tr = res.Tracking;
        for (int i = 0; i < areas.Count; i++) res.Reports.Add(new AreaReport());

        var cams = d.Cameras;
        var camVals = cams.Select(ReadCamera).ToList();
        var packs = d.Packs;
        var packCanon = packs.Select(p => Canonical(p)).ToList();
        var userSets = TimelineCameraSets(d);
        var sls = d.Strumlines;

        var claimed = new HashSet<(int, int, int)>();
        var genEvents = new List<(double Sec, int Order, JsonObject Action)>();
        var pushTimes = new List<(int Area, double Sec)>();
        var pendingReturns = new List<(int Area, double From, double Sec, int Order, JsonObject Action)>();
        int order = 0;

        int FindOrAddCamera(double x, double y, double s, JsonNode template, AreaReport rep)
        {
            for (int i = 0; i < camVals.Count; i++)
                if (SameCamera(camVals[i], x, y, s)) return i;
            cams.Add(MakeCamera(template, x, y));
            camVals.Add((x, y, s));
            int idx = cams.Count - 1;
            tr.Cameras.Add(new TrackedCamera { Index = idx, X = x, Y = y, Scale = s });
            rep.NewCameras++;
            return idx;
        }

        int FindOrAddPack(JsonObject action, AreaReport rep, out string canon)
        {
            var pack = new JsonObject { ["actions"] = new JsonArray { action } };
            canon = Canonical(pack);
            int found = packCanon.IndexOf(canon);
            if (found >= 0) return found;
            packs.Add(pack);
            packCanon.Add(canon);
            int idx = packs.Count - 1;
            if (!tr.Packs.Any(p => p.Index == idx))
                tr.Packs.Add(new TrackedPack { Index = idx, Fingerprint = canon });
            rep.NewPacks++;
            return idx;
        }

        // Earlier areas win the notes they share with later ones.
        var orderIdx = Enumerable.Range(0, areas.Count).OrderBy(i => areas[i].Start).ThenBy(i => i).ToList();
        foreach (int ai in orderIdx)
        {
            var a = areas[ai];
            var rep = res.Reports[ai];

            if (a.End <= a.Start + 0.01) { rep.Skipped = true; rep.Warnings.Add("The area is empty."); continue; }
            if (a.Strumline < 0 || a.Strumline >= sls.Count || sls[a.Strumline] is not JsonArray lanes)
            {
                rep.Skipped = true; rep.Warnings.Add($"Strumline {a.Strumline} does not exist."); continue;
            }

            // Notes of the area
            var notes = new List<AreaNote>();
            for (int lane = 0; lane < Math.Min(4, lanes.Count); lane++)
            {
                if (lanes[lane] is not JsonArray arr) continue;
                for (int i = 0; i < arr.Count; i++)
                {
                    if (arr[i] is not JsonObject n || Num(n["start"]) is not double su) continue;
                    double st = d.ToSec(su);
                    if (st < a.Start - 1e-6 || st >= a.End) continue;
                    if (!claimed.Add((a.Strumline, lane, i))) { rep.Overlapping++; continue; }
                    double du = Math.Max(0, Num(n["duration"]) ?? 0);
                    notes.Add(new AreaNote { Lane = lane, Idx = i, Start = st, End = d.ToSec(su + du), Json = n });
                }
            }
            notes.Sort((x, y) => x.Start != y.Start ? x.Start.CompareTo(y.Start) : x.Lane.CompareTo(y.Lane));
            rep.Notes = notes.Count;
            if (rep.Overlapping > 0)
                rep.Warnings.Add($"{rep.Overlapping} note(s) already belong to an earlier area.");
            // Auto base = what the level focuses when the first arrow is hit (turn events often come a bit after the area start).
            double firstNote = notes.Count > 0 ? notes[0].Start : a.Start;

            // Base camera
            int baseCam = -1;
            if (a.BaseCamera >= 0)
            {
                baseCam = a.BaseCamera < cams.Count ? a.BaseCamera : -1;
                if (a.BaseCameraValues is { Length: 3 } bv &&
                    (baseCam < 0 || !SameCamera(camVals[baseCam], bv[0], bv[1], bv[2])))
                {
                    int moved = camVals.FindIndex(c => SameCamera(c, bv[0], bv[1], bv[2]));
                    if (moved >= 0) baseCam = moved;
                }
                if (baseCam < 0) { rep.Skipped = true; rep.Warnings.Add($"Base camera {a.BaseCamera} does not exist."); continue; }
            }
            else
            {
                rep.BaseWasAuto = true;
                baseCam = FocusedCameraAt(userSets, cams.Count, Math.Max(a.Start, firstNote));
                if (baseCam < 0)
                {
                    rep.Skipped = true;
                    rep.Warnings.Add("No camera is focused at the area start: pick a base camera.");
                    continue;
                }
            }
            rep.ResolvedBase = baseCam;
            var (bx, by, bs) = camVals[baseCam];
            var template = cams[baseCam]!;

            for (int k = 0; k < 4; k++)
                rep.DirectionCameras[k] = FindOrAddCamera(bx + DirX[k] * a.PushX, by + DirY[k] * a.PushY, bs, template, rep);

            int centerPack = -1;
            string centerCanon = "";
            bool usePacks = a.Method == ArrowCamMethod.Packs;

            if (a.FocusAtStart)
                genEvents.Add((a.Start, order++, CameraSetAction(baseCam, a.ReturnTime, a.TimeUnit, a.ReturnEasing)));

            // Chords (same start): every note gets its pack; one event per chord (highest lane = what fires last in game).
            for (int g = 0; g < notes.Count;)
            {
                int h = g;
                while (h < notes.Count && notes[h].Start - notes[g].Start < 0.001) h++;

                AreaNote? eventNote = null;
                for (int q = g; q < h; q++)
                {
                    var n = notes[q];
                    var props = PropsOf(n.Json);
                    bool ownPress = NoteField(n.Json, "onPressEvent") >= 0;
                    if (usePacks && !ownPress)
                    {
                        int pk = FindOrAddPack(CameraSetAction(rep.DirectionCameras[n.Lane], a.PushTime, a.TimeUnit, a.PushEasing), rep, out var pkCanon);
                        props["onPressEvent"] = (double)pk;
                        tr.Notes.Add(new TrackedNote { Strumline = a.Strumline, Lane = n.Lane, Start = Num(n.Json["start"]) ?? 0, Field = "onPressEvent", PackFingerprint = pkCanon });
                        if (a.MissRecenter && NoteField(n.Json, "onMissEvent") < 0)
                        {
                            if (centerPack < 0)
                                centerPack = FindOrAddPack(CameraSetAction(baseCam, a.ReturnTime, a.TimeUnit, a.ReturnEasing), rep, out centerCanon);
                            props["onMissEvent"] = (double)centerPack;
                            tr.Notes.Add(new TrackedNote { Strumline = a.Strumline, Lane = n.Lane, Start = Num(n.Json["start"]) ?? 0, Field = "onMissEvent", PackFingerprint = centerCanon });
                        }
                        res.Marks[(a.Strumline, n.Lane, n.Idx)] = new NoteMark(ai, NoteCamKind.Pack, n.Lane);
                        rep.ViaPacks++;
                    }
                    else
                    {
                        if (eventNote == null || n.Lane > eventNote.Lane) eventNote = n;
                    }
                }
                if (eventNote != null)
                {
                    genEvents.Add((eventNote.Start, order++,
                        CameraSetAction(rep.DirectionCameras[eventNote.Lane], a.PushTime, a.TimeUnit, a.PushEasing)));
                    for (int q = g; q < h; q++)
                    {
                        var n = notes[q];
                        if (res.Marks.ContainsKey((a.Strumline, n.Lane, n.Idx))) continue;
                        res.Marks[(a.Strumline, n.Lane, n.Idx)] = new NoteMark(ai,
                            ReferenceEquals(n, eventNote) ? NoteCamKind.Event : NoteCamKind.Chord, n.Lane);
                        rep.ViaEvents++;
                    }
                }
                g = h;
            }

            foreach (var n in notes) pushTimes.Add((ai, n.Start));

            // Returns: one after each run of notes closer together than the delay. Checked once every
            // area's pushes are known (see below).
            if (a.ReturnEnabled && notes.Count > 0)
            {
                double maxEnd = double.MinValue;
                for (int i = 0; i < notes.Count; i++)
                {
                    maxEnd = Math.Max(maxEnd, notes[i].End);
                    double next = i + 1 < notes.Count ? notes[i + 1].Start : double.MaxValue;
                    double t = maxEnd + Math.Max(0, a.ReturnDelay);
                    if (next <= t + TimeEps) continue;
                    // The camera is this area's from its last push (the last note's press), not from the
                    // end of a hold: a turn during a long hold must still cancel the return.
                    pendingReturns.Add((ai, notes[i].Start, t, order++, CameraSetAction(baseCam, a.ReturnTime, a.TimeUnit, a.ReturnEasing)));
                }
            }

            if (rep.ViaEvents > 0 && usePacks)
                rep.Warnings.Add($"{rep.ViaEvents} note(s) already had an onPress pack: they use timeline events instead.");
            int userSetsInside = userSets.Count(s => s.Sec > firstNote + 0.02 && s.Sec < a.End);
            if (userSetsInside > 0)
                rep.Warnings.Add($"{userSetsInside} CameraSet event(s) of the level are inside this area: arrows will override them.");
        }

        // Returns that would not undo someone else's camera.
        foreach (var (ai, from, t, ord, action) in pendingReturns)
        {
            if (ReturnBlocked(userSets, areas, pushTimes, ai, from, t)) continue;
            genEvents.Add((t, ord, action));
            res.Reports[ai].Returns++;
        }

        // Write the timeline actions, one event per time, in time order.
        var evList = d.EventList;
        foreach (var grp in genEvents.OrderBy(e => e.Sec).ThenBy(e => e.Order).GroupBy(e => Math.Round(e.Sec, 6)))
        {
            double units = d.ToUnits(grp.Key);
            var acts = new JsonArray();
            foreach (var (_, _, action) in grp)
            {
                acts.Add(action);
                tr.Events.Add(new TrackedEvent { Time = units, Fingerprint = Canonical(action) });
                res.GeneratedEvents++;
            }
            var ev = new JsonObject { ["time"] = units, ["actions"] = acts };
            int insertAt = evList.Count;
            for (int i = 0; i < evList.Count; i++)
            {
                if (evList[i] is JsonObject eo && Num(eo["time"]) is double t && t > units + TimeEps)
                {
                    insertAt = i;
                    break;
                }
            }
            evList.Insert(insertAt, ev);
        }

        res.TotalCameras = cams.Count;
        res.TotalPacks = packs.Count;
        if (cams.Count > FmmCameraLimit)
            res.Warnings.Add($"The level now has {cams.Count} cameras: they work in game, but FunkyMaker's editor only lets you pick cameras 0-{FmmCameraLimit - 1}.");
        return res;
    }

    /// <summary>
    /// A return at <paramref name="t"/> would undo someone else's camera: after this area's last push
    /// (<paramref name="from"/>) the level's own CameraSet, another area's start or another area's arrow came first.
    /// </summary>
    private static bool ReturnBlocked(List<(double Sec, int Target)> userSets, IReadOnlyList<ArrowCamArea> areas,
        List<(int Area, double Sec)> pushTimes, int self, double from, double t)
    {
        bool Inside(double sec) => sec > from + TimeEps && sec <= t + TimeEps;
        foreach (var (sec, _) in userSets)
            if (Inside(sec)) return true;
        for (int i = 0; i < areas.Count; i++)
            if (i != self && Inside(areas[i].Start)) return true;
        foreach (var (area, sec) in pushTimes)
            if (area != self && Inside(sec)) return true;
        return false;
    }
}
