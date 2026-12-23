using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FunkyMakerPlayer;

// ── meta.json ──────────────────────────────────────────────────────────────
public class FnmmMeta
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("name")]    public string Name    { get; set; } = "";
    [JsonPropertyName("UUID")]    public string UUID    { get; set; } = "";
    [JsonPropertyName("version")] public string Version { get; set; } = "";
}

// ── data.json ──────────────────────────────────────────────────────────────
public class NoteProps
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("skin")]         public float Skin         { get; set; }
    [JsonPropertyName("onPressEvent")] public float OnPressEvent { get; set; } = -1f;
    [JsonPropertyName("onMissEvent")]  public float OnMissEvent  { get; set; } = -1f;
    
    // Skin values are purely visual (see NoteSkins):
    //   0 = default note
    //   1 = negative note (X)
    //   2 = positive note (O)
    // Gameplay effects come only from OnPressEvent / OnMissEvent (-1 = none).
    [System.Text.Json.Serialization.JsonIgnore]
    public int  VisualSkin  => NoteSkins.Normalize(Skin);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsNegative  => VisualSkin == NoteSkins.Negative;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPositive  => VisualSkin == NoteSkins.Positive;
}

public class FnmmNote
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Time in beats when the note starts.</summary>
    [JsonPropertyName("start")]    public float Start    { get; set; }
    /// <summary>Duration in beats (0 = tap note, >0 = hold note).</summary>
    [JsonPropertyName("duration")] public float Duration { get; set; }
    [JsonPropertyName("props")]    public NoteProps Props { get; set; } = new();
}

public class FnmmData
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("bpm")]        public float Bpm     { get; set; } = 0f;
    [JsonPropertyName("version")]    public float Version { get; set; }
    [JsonPropertyName("npb")]        public float Npb     { get; set; } = 4f;
    [JsonPropertyName("speed")]      public float Speed   { get; set; } = 1f;
    // "strumLines" is normalized to "strumlines" by the loader before parsing
    [JsonPropertyName("strumlines")] public List<List<List<FnmmNote>>> Strumlines { get; set; } = new();

    [System.Text.Json.Serialization.JsonIgnore]
    public bool TimesAreSeconds => FnmmTimeConverter.AreTimesInSeconds(Version, Bpm);

    public float ToSeconds(float noteTime) =>
        FnmmTimeConverter.ToSeconds(noteTime, Version, Bpm);

    [System.Text.Json.Serialization.JsonIgnore]
    public float EffectiveBpm => FnmmTimeConverter.GetEffectiveBpm(Bpm);
}

// ── scene.json ─────────────────────────────────────────────────────────────
public class Vec2
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("x")] public float X { get; set; }
    [JsonPropertyName("y")] public float Y { get; set; }
}

public class RgbColor
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("r")] public float R { get; set; } = 255f;
    [JsonPropertyName("g")] public float G { get; set; } = 255f;
    [JsonPropertyName("b")] public float B { get; set; } = 255f;
}

public class Transform
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("position")]     public Vec2 Position     { get; set; } = new();
    [JsonPropertyName("scale")]        public Vec2 Scale        { get; set; } = new();
    [JsonPropertyName("scrollFactor")] public Vec2 ScrollFactor { get; set; } = new() { X = 1f, Y = 1f };
}

public class SceneObject
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    // ── V2 Format (legacy) ──
    [JsonPropertyName("spr")]       public string Spr       { get; set; } = "";
    [JsonPropertyName("x")]         public float  X         { get; set; }
    [JsonPropertyName("y")]         public float  Y         { get; set; }
    [JsonPropertyName("scale")]     public Vec2?  Scale     { get; set; }
    
    // ── V3 Format (new) ──
    [JsonPropertyName("transform")] public List<Transform>? Transform { get; set; }
    [JsonPropertyName("color")]     public RgbColor?        Color     { get; set; }
    [JsonPropertyName("opacity")]   public float?           Opacity   { get; set; }
    
    // ── Common fields ──
    [JsonPropertyName("visible")]   public bool   Visible   { get; set; }
    [JsonPropertyName("fixed")]     public bool   Fixed     { get; set; }
    [JsonPropertyName("strumLine")] public float  StrumLine { get; set; }
    /// <summary>Initial animation index (if specified in scene.json).</summary>
    [JsonPropertyName("anim")]      public float? Anim      { get; set; }
    /// <summary>
    /// Camera index this object is "attached to" (-1 = none).
    /// The object's visual scale is multiplied by cameras[camera].scale,
    /// simulating that the object lives inside that camera's space.
    /// </summary>
    [JsonPropertyName("camera")]    public int    Camera    { get; set; } = -1;
    /// <summary>
    /// FMM scene editor → APARIENCIA → "SOBRE EL HUD": the object is drawn above the HUD and the
    /// notes instead of in its scene slot. Null = the level predates the property (kept out of saves).
    /// </summary>
    [JsonPropertyName("aboveHUD")]      public bool? AboveHud    { get; set; }
    /// <summary>
    /// FMM scene editor → LÓGICA → "INTERCAMBIAR IZQ/DER": the left and right sing poses are swapped
    /// (for characters flipped horizontally). Null = the level predates the property.
    /// </summary>
    [JsonPropertyName("swap_poses_lr")] public bool? SwapPosesLR { get; set; }

    /// <summary>
    /// Sing animation index for a note lane (0 = left … 3 = right → anims 1-4), clamped to the
    /// animations the sprite has, with left/right swapped when <see cref="SwapPosesLR"/> is set.
    /// </summary>
    public int SingAnimFor(int lane, int animCount)
    {
        if (SwapPosesLR == true) lane = lane switch { 0 => 3, 3 => 0, _ => lane };
        return System.Math.Clamp(lane + 1, 1, System.Math.Max(1, animCount - 1));
    }

    /// <summary>Current transform index being displayed (for multi-position objects).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int CurrentTransformIndex { get; set; } = 0;

    /// <summary>Snapshot of the original JSON values — used to reset state on restart.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public SceneObject? InitialState { get; set; }

    /// <summary>Gets the active position based on current transform index.</summary>
    public Vec2 GetPosition()
    {
        // Handle both formats transparently
        if (Transform != null && Transform.Count > 0)
        {
            int idx = System.Math.Clamp(CurrentTransformIndex, 0, Transform.Count - 1);
            return Transform[idx].Position;
        }
        return new Vec2 { X = X, Y = Y };
    }

    /// <summary>Gets the active scale based on current transform index.</summary>
    public Vec2 GetScale()
    {
        // Handle both formats transparently
        if (Transform != null && Transform.Count > 0)
        {
            int idx = System.Math.Clamp(CurrentTransformIndex, 0, Transform.Count - 1);
            return Transform[idx].Scale;
        }
        return Scale ?? new Vec2 { X = 1f, Y = 1f };
    }

    /// <summary>Gets the active scrollFactor based on current transform index.</summary>
    public Vec2 GetScrollFactor()
    {
        // V3 format: get from transform array
        if (Transform != null && Transform.Count > 0)
        {
            int idx = System.Math.Clamp(CurrentTransformIndex, 0, Transform.Count - 1);
            return Transform[idx].ScrollFactor;
        }
        // V2 format or no transform: default scrollFactor is 1.0 (moves with camera)
        return new Vec2 { X = 1f, Y = 1f };
    }

    /// <summary>Save current values as the initial state (call once after loading).</summary>
    public void SaveInitialState()
    {
        InitialState = new SceneObject
        {
            Spr       = Spr,
            X         = X,
            Y         = Y,
            Scale     = Scale != null ? new Vec2 { X = Scale.X, Y = Scale.Y } : null,
            Transform = Transform != null ? new List<Transform>(Transform) : null,
            Color     = Color != null ? new RgbColor { R = Color.R, G = Color.G, B = Color.B } : null,
            Opacity   = Opacity,
            Visible   = Visible,
            Fixed     = Fixed,
            StrumLine = StrumLine,
            Anim      = Anim,
            Camera    = Camera,
            AboveHud  = AboveHud,
            SwapPosesLR = SwapPosesLR,
        };
    }

    /// <summary>Restore mutable fields to their initial state.</summary>
    public void ResetToInitialState()
    {
        if (InitialState == null) return;
        Spr       = InitialState.Spr;
        Visible   = InitialState.Visible;
        StrumLine = InitialState.StrumLine;
        CurrentTransformIndex = 0;  // Reset to first position
    }
}

public class SceneCamera
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("x")]     public float X     { get; set; }
    [JsonPropertyName("y")]     public float Y     { get; set; }
    [JsonPropertyName("scale")] public float Scale { get; set; } = 1.0f;
    
    // For nested format: {"position": {"x": 514, "y": 1070}, "scale": 0.95}
    [JsonPropertyName("position")]
    public Position? NestedPosition { get; set; }
    
    /// <summary>
    /// True if this camera uses nested position format {position: {x, y}, scale}.
    /// Set manually during scene loading if needed.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesNestedPositionFormat { get; set; }
    
    // Helper class for nested position format
    public class Position
    {
        /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
        [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
    }
}

public class FnmmScene
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("objects")]   public List<SceneObject>  Objects   { get; set; } = new();
    [JsonPropertyName("cameras")]   public List<SceneCamera>  Cameras   { get; set; } = new();
    [JsonPropertyName("icons")]     public List<string>       Icons     { get; set; } = new();
    [JsonPropertyName("landscape")] public bool               Landscape { get; set; }
}

// ── events.json ────────────────────────────────────────────────────────────
public class EventActionProps
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    // ObjectAnimationSet / ObjectSpriteSet / ObjectVisibilitySet / ObjectBlendColor
    [JsonPropertyName("object")]  public float?  Object  { get; set; }
    [JsonPropertyName("anim")]    public float?  Anim    { get; set; }
    // "value" can be bool (true/false) or number (1.0/0.0) depending on level version
    [JsonPropertyName("value")]   public System.Text.Json.JsonElement? ValueRaw { get; set; }
    [JsonPropertyName("sprite")]  public string? Sprite  { get; set; }

    /// <summary>Interprets value as bool regardless of whether JSON sent bool or number.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? Value
    {
        get
        {
            if (ValueRaw == null) return null;
            var v = ValueRaw.Value;
            return v.ValueKind switch
            {
                System.Text.Json.JsonValueKind.True   => true,
                System.Text.Json.JsonValueKind.False  => false,
                System.Text.Json.JsonValueKind.Number => v.GetDouble() != 0.0,
                System.Text.Json.JsonValueKind.String => v.GetString()?.ToLower() is "true" or "yes" or "1",
                _ => null,
            };
        }
    }

    /// <summary>Interprets value as float (for ObjectOpacitySet etc.).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float? ValueFloat
    {
        get
        {
            if (ValueRaw == null) return null;
            var v = ValueRaw.Value;
            return v.ValueKind switch
            {
                System.Text.Json.JsonValueKind.Number => (float)v.GetDouble(),
                System.Text.Json.JsonValueKind.True   => 1f,
                System.Text.Json.JsonValueKind.False  => 0f,
                _ => null,
            };
        }
    }

    // ObjectBlendColor
    [JsonPropertyName("color_r")] public float? ColorR { get; set; }
    [JsonPropertyName("color_g")] public float? ColorG { get; set; }
    [JsonPropertyName("color_b")] public float? ColorB { get; set; }

    // ObjectTransformSet / ObjectPositionSet (v3 format - multiple positions)
    [JsonPropertyName("position")]      public float?  Position      { get; set; }
    [JsonPropertyName("transform")]     public float?  Transform     { get; set; } // Alternative name for position
    [JsonPropertyName("interpolation")] public string? Interpolation { get; set; }
    // Note: Duration and TimeUnit are already defined below for ScreenFlash/ObjectOpacitySet

    // CameraSet
    [JsonPropertyName("mode")]               public string? Mode               { get; set; }
    [JsonPropertyName("target")]             public float?  Target             { get; set; }
    [JsonPropertyName("transitionTime")]     public float?  TransitionTime     { get; set; }
    [JsonPropertyName("transitionTimeUnit")] public string? TransitionTimeUnit { get; set; }
    [JsonPropertyName("easingType")]         public string? EasingType         { get; set; }

    // ObjectChartChange
    [JsonPropertyName("strumLine")]          public float?  StrumLine          { get; set; }

    // RunActionPack
    [JsonPropertyName("actionPack")]         public float?  ActionPack         { get; set; }

    // PlayerHealth
    [JsonPropertyName("operation")]          public string? Operation          { get; set; }
    [JsonPropertyName("minHealth")]          public float?  MinHealth          { get; set; }
    // Note: PlayerHealth uses "value" too — already covered by ValueRaw/ValueFloat above

    // ScreenFlash / ObjectOpacitySet shared
    [JsonPropertyName("alpha")]    public float?  Alpha    { get; set; }
    [JsonPropertyName("duration")] public float?  Duration { get; set; }
    [JsonPropertyName("timeUnit")] public string? TimeUnit { get; set; }

    // CameraShake
    [JsonPropertyName("strength")] public float?  Strength { get; set; }
    [JsonPropertyName("shakes")]   public float?  Shakes   { get; set; }
    [JsonPropertyName("delay")]    public float?  Delay    { get; set; }

    // GUI (show/hide HUD elements)
    [JsonPropertyName("element")]  public string? Element  { get; set; }
    // GUI visible flag — some levels use {"visible": true/false} directly
    [JsonPropertyName("visible")]  public System.Text.Json.JsonElement? VisibleRaw { get; set; }

    // GUI, current FMM format ("Opciones de Interfaz"): each HUD part on its own, faded over
    // transitionTime / transitionTimeUnit with easingType. J = jugador (player), E = enemigo (enemy).
    [JsonPropertyName("playerArrows")] public System.Text.Json.JsonElement? PlayerArrowsRaw { get; set; }
    [JsonPropertyName("enemyArrows")]  public System.Text.Json.JsonElement? EnemyArrowsRaw  { get; set; }
    [JsonPropertyName("healthBar")]    public System.Text.Json.JsonElement? HealthBarRaw    { get; set; }

    [System.Text.Json.Serialization.JsonIgnore] public bool? PlayerArrows => AsBool(PlayerArrowsRaw);
    [System.Text.Json.Serialization.JsonIgnore] public bool? EnemyArrows  => AsBool(EnemyArrowsRaw);
    [System.Text.Json.Serialization.JsonIgnore] public bool? HealthBar    => AsBool(HealthBarRaw);

    /// <summary>Interprets the GUI "visible" field as bool.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? VisibleBool => AsBool(VisibleRaw);

    /// <summary>A JSON bool, number (0 = false) or "true"/"yes"/"1" string as bool; null if absent.</summary>
    private static bool? AsBool(System.Text.Json.JsonElement? raw)
    {
        if (raw == null) return null;
        var v = raw.Value;
        return v.ValueKind switch
        {
            System.Text.Json.JsonValueKind.True   => true,
            System.Text.Json.JsonValueKind.False  => false,
            System.Text.Json.JsonValueKind.Number => v.GetDouble() != 0.0,
            System.Text.Json.JsonValueKind.String => v.GetString()?.ToLower() is "true" or "yes" or "1",
            _ => null,
        };
    }
}

public class EventAction
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("type")]  public string          Type  { get; set; } = "";
    [JsonPropertyName("props")] public EventActionProps Props { get; set; } = new();
}

public class FnmmEvent
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>Time in beats.</summary>
    [JsonPropertyName("time")]    public float             Time    { get; set; }
    [JsonPropertyName("actions")] public List<EventAction> Actions { get; set; } = new();
}

public class FnmmEvents
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("events")]       public List<FnmmEvent>        Events      { get; set; } = new();
    /// <summary>
    /// action_packs[i] = a list of EventActions that can be referenced by index.
    /// Used by onPressEvent/onMissEvent on notes.
    /// </summary>
    [JsonPropertyName("action_packs")] public List<ActionPack>       ActionPacks { get; set; } = new();
}

public class ActionPack
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("actions")] public List<EventAction> Actions { get; set; } = new();
}

// ── sprite.json ────────────────────────────────────────────────────────────
public class SpriteAnimData
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    [JsonPropertyName("bilinear")] public bool   Bilinear { get; set; }
    [JsonPropertyName("loop")]     public bool   Loop     { get; set; }
    /// <summary>Number of frames (can be int or string in JSON).</summary>
    [JsonPropertyName("num")]      public object Num      { get; set; } = 1;
    [JsonPropertyName("spd")]      public float  Spd      { get; set; }
    [JsonPropertyName("spd_fps")]  public bool   SpdFps   { get; set; }
    [JsonPropertyName("offset")]   public Vec2   Offset   { get; set; } = new();
    [JsonPropertyName("scale")]    public float  Scale    { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public int FrameCount => Num is System.Text.Json.JsonElement je
        ? (je.ValueKind == System.Text.Json.JsonValueKind.String
            ? int.Parse(je.GetString()!)
            : (int)je.GetDouble())
        : (int)System.Convert.ToDouble(Num);

    /// <summary>
    /// When >= 0, this anim's frames were split from a too-wide strip.
    /// SplitOffset is the index in the texture list where this anim's frames start.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int SplitOffset { get; set; } = -1;

    /// <summary>
    /// For type=0 sprites with multiple PNGs: the index in _textures where this
    /// animation's texture lives. Set during SetupLevel. -1 = use _currentAnim directly.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int TextureIndex { get; set; } = -1;

    /// <summary>
    /// When > 0, each split texture contains this many frames (chunk mode).
    /// Frame f is in chunk (f / ChunkFrames), at x-offset (f % ChunkFrames) * frameWidth.
    /// When 0, each split texture is exactly one frame (legacy per-frame mode).
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ChunkFrames { get; set; } = 0;

    /// <summary>Width of a single frame in pixels (set during chunk split).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int FrameWidth { get; set; } = 0;

    /// <summary>
    /// Compensation factor when the texture was downscaled to fit GPU limits.
    /// 1.0 = no downscale. 2.0 = texture was halved, draw at 2x scale to compensate.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public float DownscaleCompensation { get; set; } = 1.0f;

    /// <summary>
    /// When true, this sprite uses packed atlas instead of horizontal strip.
    /// Frame coordinates are stored in AtlasFrameRects.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesPackedAtlas { get; set; } = false;

    /// <summary>
    /// Frame rectangles for packed atlas (X, Y, Width, Height for each frame).
    /// Only used when UsesPackedAtlas = true.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public List<AtlasPacker.FrameRect>? AtlasFrameRects { get; set; } = null;

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSplit => SplitOffset >= 0;
}

public class FnmmSprite
{
    /// <summary>JSON properties this model does not know, kept so saving never drops them.</summary>
    [JsonExtensionData] public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>
    /// 1 = multi-anim spritesheet (one PNG per anim index, each is a horizontal strip of N frames).
    /// 2 = single-anim spritesheet (one PNG, horizontal strip of N frames).
    /// 3 = multi-frame (separate PNGs: 0.png, 1.png, … one per animation index).
    /// </summary>
    [JsonPropertyName("type")] public float              Type { get; set; }
    [JsonPropertyName("data")] public List<SpriteAnimData> Data { get; set; } = new();
}

// ── Loaded level (all together) ────────────────────────────────────────────
public class FnmmLevel
{
    public FnmmMeta   Meta   { get; set; } = new();
    public FnmmData   Data   { get; set; } = new();
    public FnmmScene  Scene  { get; set; } = new();
    public FnmmEvents Events { get; set; } = new();
    /// <summary>spriteName → (FnmmSprite definition, list of PNG byte arrays in order)</summary>
    public Dictionary<string, (FnmmSprite Def, List<byte[]> Frames)> Sprites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Root-level loose PNGs (key = filename without extension)</summary>
    public Dictionary<string, byte[]> LooseImages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[]? MusicData { get; set; }
    public string  LevelName { get; set; } = "";
    /// <summary>
    /// The JSON text each file had when loaded ("data.json", "scene.json", "events.json",
    /// "meta.json", "sprites/&lt;name&gt;/sprite.json"). FnmmSaver uses it to write unchanged numbers
    /// with their original double precision instead of the model's float.
    /// </summary>
    public Dictionary<string, string> SourceJson { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Fork: level converted from an osu!mania .osu (Osu/OsuLevelLoader).</summary>
    public bool IsOsu { get; set; }
    /// <summary>Fork (osu! levels): the beatmap background image, drawn behind the notes.</summary>
    public byte[]? BackgroundImage { get; set; }
    /// <summary>Fork (osu! levels): scroll speed changes, hitsounds, storyboard, video, beatmap skin.</summary>
    public Osu.OsuLevelExtras? OsuExtras { get; set; }

    /// <summary>
    /// .FML levels: the atlas the sprites come from. Those sprites have empty strips in <see cref="Sprites"/>
    /// and the renderer draws them straight from the pages; <see cref="EnsureSpriteStrips"/> turns the level
    /// into a current-format one for whatever needs the strips (editors, saving, importing a character).
    /// </summary>
    public FmlSprites? Fml { get; set; }

    /// <summary>Builds the strips of the sprites that still come from the .FML atlas (no-op otherwise).</summary>
    public void EnsureSpriteStrips()
    {
        var fml = Fml;
        if (fml == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (!fml.FillStrips(Sprites))
            Console.WriteLine("[FmlSprites] Strips requested after the pages were released; sprites stay empty");
        Fml = null;
        Console.WriteLine($"[FmlSprites] Atlas expanded to strips in {sw.ElapsedMilliseconds} ms");
    }
}
