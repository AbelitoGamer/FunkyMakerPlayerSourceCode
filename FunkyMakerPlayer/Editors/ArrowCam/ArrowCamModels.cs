using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace FunkyMakerPlayer.Editors.ArrowCam;

/// <summary>
/// One "arrow camera" area: the notes of <see cref="Strumline"/> that start inside
/// [<see cref="Start"/>, <see cref="End"/>) push the camera toward the pressed arrow, away from
/// <see cref="BaseCamera"/>, and (optionally) go back to it afterwards.
/// Times are always seconds here, whatever unit the level uses.
/// </summary>
public sealed class ArrowCamArea
{
    [JsonPropertyName("strumline")]    public int Strumline { get; set; }
    [JsonPropertyName("start")]        public double Start { get; set; }
    [JsonPropertyName("end")]          public double End { get; set; }

    /// <summary>Index into scene.cameras, or -1 = the camera focused by the level's own CameraSet events at <see cref="Start"/>.</summary>
    [JsonPropertyName("baseCamera")]   public int BaseCamera { get; set; } = -1;
    /// <summary>x, y, scale of the base camera when it was picked by hand: lets a load find it again if indices moved.</summary>
    [JsonPropertyName("baseCameraValues")] public double[]? BaseCameraValues { get; set; }

    /// <summary>World units the camera moves for left/right and for up/down arrows.</summary>
    [JsonPropertyName("pushX")]        public double PushX { get; set; } = 10;
    [JsonPropertyName("pushY")]        public double PushY { get; set; } = 10;
    [JsonPropertyName("pushTime")]     public double PushTime { get; set; } = 2.0;
    [JsonPropertyName("pushEasing")]   public string PushEasing { get; set; } = "default";
    /// <summary>"seconds" or "beats": the unit of <see cref="PushTime"/> and <see cref="ReturnTime"/> (CameraSet transitionTimeUnit).</summary>
    [JsonPropertyName("timeUnit")]     public string TimeUnit { get; set; } = "seconds";

    [JsonPropertyName("returnEnabled")] public bool ReturnEnabled { get; set; } = true;
    /// <summary>Seconds after a note (or hold) ends before the camera goes back, if no other arrow came first.</summary>
    [JsonPropertyName("returnDelay")]  public double ReturnDelay { get; set; } = 0.25;
    [JsonPropertyName("returnTime")]   public double ReturnTime { get; set; } = 2.0;
    [JsonPropertyName("returnEasing")] public string ReturnEasing { get; set; } = "default";

    /// <summary>"packs" = an action pack on each note's onPressEvent; "events" = timeline CameraSet events.</summary>
    [JsonPropertyName("method")]       public string Method { get; set; } = ArrowCamMethod.Packs;
    /// <summary>Packs method: notes whose onMissEvent is empty get a pack that recentres the camera.</summary>
    [JsonPropertyName("missRecenter")] public bool MissRecenter { get; set; } = true;
    /// <summary>Adds a CameraSet to the base camera at <see cref="Start"/> (for turns the level doesn't mark itself).</summary>
    [JsonPropertyName("focusAtStart")] public bool FocusAtStart { get; set; }

    public ArrowCamArea Clone()
    {
        var c = (ArrowCamArea)MemberwiseClone();
        c.BaseCameraValues = BaseCameraValues?.ToArray();
        return c;
    }

    /// <summary>Copies every setting except the strumline, the time range and the base camera.</summary>
    public void CopySettingsFrom(ArrowCamArea o)
    {
        PushX = o.PushX; PushY = o.PushY; PushTime = o.PushTime; PushEasing = o.PushEasing; TimeUnit = o.TimeUnit;
        ReturnEnabled = o.ReturnEnabled; ReturnDelay = o.ReturnDelay; ReturnTime = o.ReturnTime; ReturnEasing = o.ReturnEasing;
        Method = o.Method; MissRecenter = o.MissRecenter; FocusAtStart = o.FocusAtStart;
    }
}

public static class ArrowCamMethod
{
    public const string Packs = "packs";
    public const string Events = "events";
}

/// <summary>What the editor added to the level last time it saved, so it can take it out again.</summary>
public sealed class ArrowCamTracking
{
    [JsonPropertyName("cameras")] public List<TrackedCamera> Cameras { get; set; } = new();
    [JsonPropertyName("packs")]   public List<TrackedPack>   Packs   { get; set; } = new();
    [JsonPropertyName("events")]  public List<TrackedEvent>  Events  { get; set; } = new();
    [JsonPropertyName("notes")]   public List<TrackedNote>   Notes   { get; set; } = new();

    [JsonIgnore] public bool IsEmpty => Cameras.Count == 0 && Packs.Count == 0 && Events.Count == 0 && Notes.Count == 0;
}

public sealed class TrackedCamera
{
    [JsonPropertyName("index")] public int Index { get; set; }
    [JsonPropertyName("x")]     public double X { get; set; }
    [JsonPropertyName("y")]     public double Y { get; set; }
    [JsonPropertyName("scale")] public double Scale { get; set; }
}

public sealed class TrackedPack
{
    [JsonPropertyName("index")] public int Index { get; set; }
    /// <summary>Canonical JSON of the pack (sorted keys, rounded numbers): it is only removed if it still matches.</summary>
    [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = "";
}

public sealed class TrackedEvent
{
    /// <summary>Event time in the level's own unit (beats or seconds), as written.</summary>
    [JsonPropertyName("time")] public double Time { get; set; }
    [JsonPropertyName("fingerprint")] public string Fingerprint { get; set; } = "";
}

public sealed class TrackedNote
{
    [JsonPropertyName("strumline")] public int Strumline { get; set; }
    [JsonPropertyName("lane")]      public int Lane { get; set; }
    /// <summary>Note start in the level's own unit.</summary>
    [JsonPropertyName("start")]     public double Start { get; set; }
    /// <summary>"onPressEvent" or "onMissEvent". The original value was always -1.</summary>
    [JsonPropertyName("field")]     public string Field { get; set; } = "";
    /// <summary>Canonical JSON of the pack the note was given (it may be one of the level's own, reused).</summary>
    [JsonPropertyName("pack")]      public string PackFingerprint { get; set; } = "";
}

/// <summary>arrowcams.json inside the .fnmm.</summary>
public sealed class ArrowCamFile
{
    public const string EntryName = "arrowcams.json";

    [JsonPropertyName("version")]   public int Version { get; set; } = 1;
    [JsonPropertyName("tool")]      public string Tool { get; set; } = "FunkyMakerPlayer Arrow Camera Editor";
    [JsonPropertyName("areas")]     public List<ArrowCamArea> Areas { get; set; } = new();
    [JsonPropertyName("generated")] public ArrowCamTracking Generated { get; set; } = new();
}
