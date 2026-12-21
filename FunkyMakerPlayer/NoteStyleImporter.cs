#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Xna.Framework.Graphics;
using SharpCompress.Archives;
using SharpCompress.Common;

namespace FunkyMakerPlayer;

/// <summary>
/// Imports custom arrow note styles (Funky Maker plain-image skins and Codename PNG+XML atlases)
/// from archives (.zip / .rar), loose multi-selected files, or folders into mods/notestyles/.
/// </summary>
public static partial class NoteStyleImporter
{
    public readonly record struct ImportResult(bool Success, string? StyleName, NoteSystemKind Kind, string Message);

    public sealed class SkinOptions
    {
        public float? NoteScale { get; set; }
        public float? ReceptorScale { get; set; }
        public float NoteAlpha { get; set; } = 1.0f;
        public float StrumAlpha { get; set; } = 1.0f;
        public float HoldAlpha { get; set; } = 0.70f;
        public bool DropShadow { get; set; } = true;       // FMM
        public bool ColorizeByLane { get; set; } = false;  // Atlas
        public float AnimFps { get; set; } = 24f;          // Atlas [static, press, confirm, confirmHold]
        public int[][] NoteColors { get; set; } =
        {
            new[] { 255, 255, 255 }, new[] { 255, 255, 255 },
            new[] { 255, 255, 255 }, new[] { 255, 255, 255 },
        };
        public int[] StrumColor { get; set; } = { 255, 255, 255 };
        public int[] TintNegative { get; set; } = { 255, 50, 50 };
        public int[] TintPositive { get; set; } = { 0, 200, 255 };

        public static SkinOptions DefaultForFmm() => new()
        {
            NoteScale = null,
            ReceptorScale = null,
            NoteAlpha = 1.0f,
            StrumAlpha = 0.85f,
            HoldAlpha = 0.84f,
            DropShadow = true,
            NoteColors = new[]
            {
                new[] { 0xCA, 0x4E, 0x9D }, new[] { 0x00, 0xFF, 0xFE },
                new[] { 0x10, 0xFA, 0x05 }, new[] { 0xFC, 0x38, 0x44 },
            },
            StrumColor = new[] { 0x82, 0x82, 0x82 },
        };

        public static SkinOptions DefaultForAtlas() => new()
        {
            NoteScale = null,
            ReceptorScale = null,
            NoteAlpha = 1.0f,
            StrumAlpha = 1.0f,
            HoldAlpha = 0.70f,
            ColorizeByLane = false,
            AnimFps = 24f,
            NoteColors = new[]
            {
                new[] { 255, 255, 255 }, new[] { 255, 255, 255 },
                new[] { 255, 255, 255 }, new[] { 255, 255, 255 },
            },
            StrumColor = new[] { 255, 255, 255 },
        };

        /// <summary>
        /// Nightmare Vision: sizes come from the skin JSON (Auto), holds are opaque (Note.hx sustain alpha 1),
        /// and the lane colours are the main (r) colour of each lane's arrowRGB, NMV's defaults until a JSON
        /// is picked.
        /// </summary>
        public static SkinOptions DefaultForNmv()
        {
            var rgb = NightmareVisionNoteSkin.ReadArrowRgb(null);
            return new SkinOptions
            {
                NoteScale = null,
                ReceptorScale = null,
                NoteAlpha = 1.0f,
                StrumAlpha = 1.0f,
                HoldAlpha = 1.0f,
                ColorizeByLane = false,
                AnimFps = 24f,
                NoteColors = Enumerable.Range(0, 4).Select(l => new[] { (int)rgb[l, 0].R, rgb[l, 0].G, rgb[l, 0].B }).ToArray(),
                StrumColor = new[] { 255, 255, 255 },
            };
        }

        /// <summary>
        /// Psych Engine: 0.7 scale (Auto), sustain alpha 0.6 (Note.hx), lane colours = r of
        /// ClientPrefs.arrowRGB, RGB shader decided from the sheet (UseRgbShader null = auto-detect).
        /// </summary>
        public static SkinOptions DefaultForPsych() => new()
        {
            NoteScale = null,
            ReceptorScale = null,
            NoteAlpha = 1.0f,
            StrumAlpha = 1.0f,
            HoldAlpha = 0.6f,
            UseRgbShader = null,
            NoteColors = Enumerable.Range(0, 4).Select(l =>
            {
                uint c = PsychNoteSkin.DefaultRgb[l, 0];
                return new[] { (int)(c >> 16) & 0xFF, (int)(c >> 8) & 0xFF, (int)c & 0xFF };
            }).ToArray(),
            StrumColor = new[] { 255, 255, 255 },
        };

        /// <summary>V-Slice: scales from the NoteStyle JSON (0.7), sustain alpha 1 (SustainTrail), no lane tint.</summary>
        public static SkinOptions DefaultForVSlice()
        {
            var o = DefaultForAtlas();
            o.HoldAlpha = 1.0f;
            return o;
        }

        /// <summary>Psych only: null = auto-detect RGB-masked sheets, true / false = force the RGB shader.</summary>
        public bool? UseRgbShader { get; set; }

        /// <summary>Arrow filtering written as skin.json "antialiasing": null = AUTO, true = bilinear, false = pixel.</summary>
        public bool? Antialiasing { get; set; }
    }

    /// <summary>Which engine an Atlas XML skin made in the creator is for (each needs different files).</summary>
    public enum AtlasEngineKind { Codename, NightmareVision, Psych, VSlice }

    /// <summary>
    /// Files for an engine skin made in the creator. Main = the note atlas (NMV noteTexture, Psych NOTE_assets,
    /// V-Slice notes). SkinJson = NMV noteskin JSON or V-Slice NoteStyle JSON (optional). Strum* / HoldPng =
    /// V-Slice noteStrumline atlas and 8-column NOTE_hold_assets (optional).
    /// </summary>
    public sealed class EngineSlots
    {
        public AtlasEngineKind Engine { get; set; }
        public string SkinName { get; set; } = "";
        public string? MainPng { get; set; }
        public string? MainXml { get; set; }
        public string? SkinJson { get; set; }
        public string? StrumPng { get; set; }
        public string? StrumXml { get; set; }
        public string? HoldPng { get; set; }
        public string? NegativePng { get; set; }
        public string? NegativeXml { get; set; }
        public string? PositivePng { get; set; }
        public string? PositiveXml { get; set; }
        public List<string> MissSounds { get; } = new();
        public SkinOptions Options { get; set; } = SkinOptions.DefaultForNmv();
    }

    public sealed class FmmSlots
    {
        public string SkinName { get; set; } = "";
        public string? NotePng { get; set; }
        public string? GoodNotePng { get; set; }
        public string? BadNotePng { get; set; }
        public string? HoldTrailPng { get; set; }
        public string? HoldEndPng { get; set; }
        public List<string> MissSounds { get; } = new();
        public SkinOptions Options { get; set; } = SkinOptions.DefaultForFmm();
    }

    public sealed class AtlasSlots
    {
        public string SkinName { get; set; } = "";
        public string? MainPng { get; set; }
        public string? MainXml { get; set; }
        public string? NegativePng { get; set; }
        public string? NegativeXml { get; set; }
        public string? PositivePng { get; set; }
        public string? PositiveXml { get; set; }
        public List<string> MissSounds { get; } = new();
        public SkinOptions Options { get; set; } = SkinOptions.DefaultForAtlas();
    }

    public sealed class OsuPreviewResult
    {
        public bool Success { get; init; }
        public string? StagingDir { get; init; }
        public NoteStyle? PreviewStyle { get; init; }
        public string SuggestedName { get; init; } = "";
        public string InfoLine { get; init; } = "";
        public string Error { get; init; } = "";
    }

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".xml", ".json", ".txt", ".ogg", ".wav", ".mp3"
    };

    private static readonly HashSet<string> OsuAllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".ini", ".ogg", ".wav", ".mp3"
    };

    private static readonly Dictionary<string, string> FmmCanonicalNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["note.png"] = "note.png",
        ["goodnote.png"] = "goodnote.png",
        ["badnote.png"] = "badnote.png",
        ["holdtrail.png"] = "holdtrail.png",
        ["holdend.png"] = "holdend.png",
        ["skin.json"] = "skin.json",
    };

    private static readonly HashSet<string> GenericAssetStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "note", "notes", "fmm", "notefmm", "fmmnoteskin", "note_assets", "notestrumline",
        "hold", "holdtrail", "holdend", "goodnote", "badnote", "note_hold_fmm", "note_hold_assets"
    };

    /// <summary>Creates and validates a Funky Maker (FMM) note style from explicit UI slots.</summary>
    public static ImportResult CreateFmmFromSlots(FmmSlots slots, GraphicsDevice gd)
    {
        if (string.IsNullOrWhiteSpace(slots.NotePng) || !File.Exists(slots.NotePng))
            return new ImportResult(false, null, NoteSystemKind.Fmm, "Required slot 'note.png' is missing.");

        string staging = CreateTempDir("fmp_ns_fmm_");
        try
        {
            File.Copy(slots.NotePng, Path.Combine(staging, FmmNoteSystem.NoteFile), overwrite: true);
            CopyIfExists(slots.GoodNotePng, Path.Combine(staging, FmmNoteSystem.GoodNoteFile));
            CopyIfExists(slots.BadNotePng, Path.Combine(staging, FmmNoteSystem.BadNoteFile));
            CopyIfExists(slots.HoldTrailPng, Path.Combine(staging, FmmNoteSystem.HoldTrailFile));
            CopyIfExists(slots.HoldEndPng, Path.Combine(staging, FmmNoteSystem.HoldEndFile));
            CopyMissAudios(slots.MissSounds, staging);
            WriteSkinJson(Path.Combine(staging, "skin.json"), NoteSystemKind.Fmm, slots.Options);

            string preferred = !string.IsNullOrWhiteSpace(slots.SkinName)
                ? slots.SkinName
                : (GuessStyleNameFromFiles(new[] { slots.NotePng }) ?? "Custom FMM");
            return ImportPreparedDirectory(staging, gd, preferred, allowSinglePngAsNote: true);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Fmm, $"Failed to create FMM skin: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    /// <summary>
    /// Creates and validates a Codename (Atlas XML) note style from 3 explicit slots:
    /// Normal PNG+XML (required), optional Negative (X) PNG+XML, optional Positive (O) PNG+XML.
    /// </summary>
    public static ImportResult CreateAtlasFromSlots(AtlasSlots slots, GraphicsDevice gd)
    {
        if (string.IsNullOrWhiteSpace(slots.MainPng) || !File.Exists(slots.MainPng) ||
            string.IsNullOrWhiteSpace(slots.MainXml) || !File.Exists(slots.MainXml))
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Slot 1 (Normal) requires both PNG and XML.");

        bool hasNegPng = !string.IsNullOrWhiteSpace(slots.NegativePng) && File.Exists(slots.NegativePng);
        bool hasNegXml = !string.IsNullOrWhiteSpace(slots.NegativeXml) && File.Exists(slots.NegativeXml);
        if (hasNegPng != hasNegXml)
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Slot 2 (Negative X) needs both PNG and XML (or clear both).");

        bool hasPosPng = !string.IsNullOrWhiteSpace(slots.PositivePng) && File.Exists(slots.PositivePng);
        bool hasPosXml = !string.IsNullOrWhiteSpace(slots.PositiveXml) && File.Exists(slots.PositiveXml);
        if (hasPosPng != hasPosXml)
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Slot 3 (Positive O) needs both PNG and XML (or clear both).");

        string staging = CreateTempDir("fmp_ns_xml_");
        try
        {
            string rawMainStem = SanitizeFolderName(Path.GetFileNameWithoutExtension(slots.MainPng));
            if (string.IsNullOrWhiteSpace(rawMainStem) ||
                string.Equals(rawMainStem, "negative", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawMainStem, "positive", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawMainStem, "badnote", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(rawMainStem, "goodnote", StringComparison.OrdinalIgnoreCase))
            {
                rawMainStem = "notes";
            }

            File.Copy(slots.MainPng, Path.Combine(staging, rawMainStem + ".png"), overwrite: true);
            File.Copy(slots.MainXml, Path.Combine(staging, rawMainStem + ".xml"), overwrite: true);

            if (hasNegPng && hasNegXml)
            {
                File.Copy(slots.NegativePng!, Path.Combine(staging, "negative.png"), overwrite: true);
                File.Copy(slots.NegativeXml!, Path.Combine(staging, "negative.xml"), overwrite: true);
            }
            if (hasPosPng && hasPosXml)
            {
                File.Copy(slots.PositivePng!, Path.Combine(staging, "positive.png"), overwrite: true);
                File.Copy(slots.PositiveXml!, Path.Combine(staging, "positive.xml"), overwrite: true);
            }
            CopyMissAudios(slots.MissSounds, staging);
            WriteSkinJson(Path.Combine(staging, "skin.json"), NoteSystemKind.Atlas, slots.Options);

            string preferred = !string.IsNullOrWhiteSpace(slots.SkinName)
                ? slots.SkinName
                : (GuessStyleNameFromFiles(new[] { slots.MainPng }) ?? "Custom Atlas");
            return ImportPreparedDirectory(staging, gd, preferred, allowSinglePngAsNote: false);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Failed to create Atlas XML skin: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    /// <summary>
    /// Creates a Nightmare Vision, Psych Engine or V-Slice note style from the creator's slots: the files are
    /// laid out by <see cref="StageEngineSkin"/> (the same folder the creator previews) and imported.
    /// </summary>
    public static ImportResult CreateEngineSkin(EngineSlots slots, GraphicsDevice gd)
    {
        string staging = CreateTempDir("fmp_ns_eng_");
        try
        {
            string? error = StageEngineSkin(slots, staging, includeSounds: true);
            if (error != null) return new ImportResult(false, null, NoteSystemKind.Atlas, error);
            string preferred = !string.IsNullOrWhiteSpace(slots.SkinName)
                ? slots.SkinName
                : (GuessStyleNameFromFiles(new[] { slots.MainPng! }) ?? "Custom " + EngineLabel(slots.Engine));
            return ImportPreparedDirectory(staging, gd, preferred, allowSinglePngAsNote: false);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Failed to create {EngineLabel(slots.Engine)} skin: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    private static string EngineLabel(AtlasEngineKind e) => e switch
    {
        AtlasEngineKind.NightmareVision => "Nightmare Vision",
        AtlasEngineKind.Psych => "Psych Engine",
        AtlasEngineKind.VSlice => "V-Slice",
        _ => "Codename",
    };

    /// <summary>
    /// Writes an engine skin folder into <paramref name="dir"/> the way each loader expects it, or returns
    /// what is missing. Shared by CREATE and the creator's live preview (which loads the folder with
    /// <see cref="NoteStyle.LoadFromFolder"/>, so the preview is what the game will draw).
    /// <list type="bullet">
    /// <item>Nightmare Vision: the atlas + noteskin.json (the user's JSON or {} with <c>noteTexture</c> = the
    /// atlas, <c>arrowRGB</c> r = the lane colours, g / b kept; signed ARGB ints as NMV writes them).</item>
    /// <item>Psych: the atlas (NOTE_assets) + skin.json <c>"engine": "psych"</c>, <c>arrowRGB</c> and
    /// <c>useRGBShader</c> when forced (PsychNoteSkin.ReadConfig).</item>
    /// <item>V-Slice: notes.png/.xml, noteStrumline.png/.xml, NOTE_hold_assets.png and notestyle.json (the
    /// user's NoteStyle JSON with its asset paths pointed at those files, or one like funkin.json).</item>
    /// </list>
    /// Every engine also gets negative / positive atlases, miss sounds and a skin.json with sizes (when not
    /// Auto), alphas, strum colour and X/O tints.
    /// </summary>
    public static string? StageEngineSkin(EngineSlots slots, string dir, bool includeSounds)
    {
        static bool Has(string? p) => !string.IsNullOrWhiteSpace(p) && File.Exists(p);
        if (!Has(slots.MainPng) || !Has(slots.MainXml))
            return "The note atlas needs both PNG and XML.";
        if (!string.IsNullOrWhiteSpace(slots.SkinJson) && !File.Exists(slots.SkinJson))
            return "The JSON file no longer exists.";
        bool hasNeg = Has(slots.NegativePng);
        if (hasNeg != Has(slots.NegativeXml))
            return "Damage notes (X) need both PNG and XML (or clear both).";
        bool hasPos = Has(slots.PositivePng);
        if (hasPos != Has(slots.PositiveXml))
            return "Good notes (O) need both PNG and XML (or clear both).";
        bool hasStrum = slots.Engine == AtlasEngineKind.VSlice && Has(slots.StrumPng);
        if (slots.Engine == AtlasEngineKind.VSlice && hasStrum != Has(slots.StrumXml))
            return "The strumline atlas needs both PNG and XML (or clear both).";

        Directory.CreateDirectory(dir);
        if (hasNeg)
        {
            File.Copy(slots.NegativePng!, Path.Combine(dir, "negative.png"), overwrite: true);
            File.Copy(slots.NegativeXml!, Path.Combine(dir, "negative.xml"), overwrite: true);
        }
        if (hasPos)
        {
            File.Copy(slots.PositivePng!, Path.Combine(dir, "positive.png"), overwrite: true);
            File.Copy(slots.PositiveXml!, Path.Combine(dir, "positive.xml"), overwrite: true);
        }
        if (includeSounds) CopyMissAudios(slots.MissSounds, dir);

        var opt = slots.Options;
        var extra = new JsonObject();
        JsonObject? userJson = null;
        if (!string.IsNullOrWhiteSpace(slots.SkinJson))
        {
            try { userJson = JsonNode.Parse(File.ReadAllText(slots.SkinJson)) as JsonObject; }
            catch (Exception ex) { return $"The JSON could not be read: {ex.Message}"; }
            if (userJson == null) return "The JSON is not an object.";
        }

        string stem = SanitizeFolderName(Path.GetFileNameWithoutExtension(slots.MainPng!));
        if (string.IsNullOrWhiteSpace(stem) || IsReservedAtlasName(stem + ".png")) stem = "NOTE_assets";

        switch (slots.Engine)
        {
            case AtlasEngineKind.NightmareVision:
            {
                File.Copy(slots.MainPng!, Path.Combine(dir, stem + ".png"), overwrite: true);
                File.Copy(slots.MainXml!, Path.Combine(dir, stem + ".xml"), overwrite: true);
                var skin = userJson ?? new JsonObject();
                skin["noteTexture"] = stem;
                var rgb = NightmareVisionNoteSkin.ReadArrowRgb(slots.SkinJson);
                var arrowRgb = new JsonArray();
                for (int lane = 0; lane < 4; lane++)
                {
                    int[] main = opt.NoteColors[lane];
                    arrowRgb.Add(new JsonObject
                    {
                        ["r"] = FlxColorInt(main[0], main[1], main[2]),
                        ["g"] = FlxColorInt(rgb[lane, 1].R, rgb[lane, 1].G, rgb[lane, 1].B),
                        ["b"] = FlxColorInt(rgb[lane, 2].R, rgb[lane, 2].G, rgb[lane, 2].B),
                    });
                }
                skin["arrowRGB"] = arrowRgb;
                WriteJson(Path.Combine(dir, "noteskin.json"), skin);
                break;
            }
            case AtlasEngineKind.Psych:
            {
                // Psych finds NOTE_assets*.png first; any other name still loads with the "engine" marker
                File.Copy(slots.MainPng!, Path.Combine(dir, stem + ".png"), overwrite: true);
                File.Copy(slots.MainXml!, Path.Combine(dir, stem + ".xml"), overwrite: true);
                extra["engine"] = "psych";
                if (opt.UseRgbShader is bool forced) extra["useRGBShader"] = forced;
                var arrowRgb = new JsonArray();
                for (int lane = 0; lane < 4; lane++)
                {
                    uint g = PsychNoteSkin.DefaultRgb[lane, 1], b = PsychNoteSkin.DefaultRgb[lane, 2];
                    arrowRgb.Add(new JsonArray(ToHex(opt.NoteColors[lane]), $"#{g:X6}", $"#{b:X6}"));
                }
                extra["arrowRGB"] = arrowRgb;
                break;
            }
            case AtlasEngineKind.VSlice:
            {
                File.Copy(slots.MainPng!, Path.Combine(dir, "notes.png"), overwrite: true);
                File.Copy(slots.MainXml!, Path.Combine(dir, "notes.xml"), overwrite: true);
                if (hasStrum)
                {
                    File.Copy(slots.StrumPng!, Path.Combine(dir, "noteStrumline.png"), overwrite: true);
                    File.Copy(slots.StrumXml!, Path.Combine(dir, "noteStrumline.xml"), overwrite: true);
                }
                bool hasHold = Has(slots.HoldPng);
                if (hasHold) File.Copy(slots.HoldPng!, Path.Combine(dir, "NOTE_hold_assets.png"), overwrite: true);

                var style = userJson ?? DefaultVSliceNoteStyle(string.IsNullOrWhiteSpace(slots.SkinName) ? "Custom" : slots.SkinName);
                if (style["assets"] is not JsonObject assets) style["assets"] = assets = new JsonObject();
                JsonObject Section(string key)
                {
                    if (assets[key] is not JsonObject o) assets[key] = o = new JsonObject();
                    return o;
                }
                Section("note")["assetPath"] = "notes";
                Section("noteStrumline")["assetPath"] = hasStrum ? "noteStrumline" : "notes";
                if (hasHold) Section("holdNote")["assetPath"] = "NOTE_hold_assets";
                WriteJson(Path.Combine(dir, "notestyle.json"), style);
                if (!opt.NoteColors.All(c => c.All(v => v == 255)))
                    extra["noteColors"] = new JsonArray(opt.NoteColors.Select(c => (JsonNode)ToHex(c)).ToArray());
                break;
            }
            default:
                return "Codename skins are created with CreateAtlasFromSlots.";
        }

        if (opt.NoteScale is > 0.01f) extra["noteScale"] = MathF.Round(opt.NoteScale.Value, 4);
        if (opt.ReceptorScale is > 0.01f) extra["receptorScale"] = MathF.Round(opt.ReceptorScale.Value, 4);
        extra["noteAlpha"] = MathF.Round(Math.Clamp(opt.NoteAlpha, 0f, 1f), 3);
        extra["strumAlpha"] = MathF.Round(Math.Clamp(opt.StrumAlpha, 0f, 1f), 3);
        extra["holdAlpha"] = MathF.Round(Math.Clamp(opt.HoldAlpha, 0f, 1f), 3);
        extra["strumColor"] = ToHex(opt.StrumColor);
        extra["tintNegative"] = ToHex(opt.TintNegative);
        extra["tintPositive"] = ToHex(opt.TintPositive);
        if (opt.Antialiasing is bool aa) extra["antialiasing"] = aa;
        WriteJson(Path.Combine(dir, "skin.json"), extra);
        return null;
    }

    private static void WriteJson(string path, JsonNode node)
        => File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

    /// <summary>A NoteStyle JSON like funkin.assets preload/data/notestyles/funkin.json (notes, strumline, holds).</summary>
    private static JsonObject DefaultVSliceNoteStyle(string name)
    {
        string[] dirs = { "left", "down", "up", "right" };
        string[] caps = { "Left", "Down", "Up", "Right" };
        var noteData = new JsonObject();
        var strumData = new JsonObject();
        for (int i = 0; i < 4; i++)
        {
            noteData[dirs[i]] = new JsonObject { ["prefix"] = "note" + caps[i] };
            strumData[dirs[i] + "Static"] = new JsonObject { ["prefix"] = "static" + caps[i] + "0" };
            strumData[dirs[i] + "Press"] = new JsonObject { ["prefix"] = "press" + caps[i] + "0" };
            strumData[dirs[i] + "Confirm"] = new JsonObject { ["prefix"] = "confirm" + caps[i] + "0" };
            strumData[dirs[i] + "ConfirmHold"] = new JsonObject { ["prefix"] = "confirm" + caps[i] + "0" };
        }
        return new JsonObject
        {
            ["version"] = "1.1.0",
            ["name"] = name,
            ["author"] = "",
            ["fallback"] = "funkin",
            ["assets"] = new JsonObject
            {
                ["note"] = new JsonObject { ["assetPath"] = "notes", ["scale"] = 0.7, ["data"] = noteData },
                ["noteStrumline"] = new JsonObject
                {
                    ["assetPath"] = "noteStrumline", ["scale"] = 0.7, ["offsets"] = new JsonArray(0, 0), ["data"] = strumData
                },
                ["holdNote"] = new JsonObject { ["assetPath"] = "NOTE_hold_assets", ["scale"] = 0.7, ["data"] = new JsonObject() },
            },
        };
    }

    /// <summary>FlxColor as NMV writes it in JSON: opaque ARGB as a signed 32-bit integer.</summary>
    private static int FlxColorInt(int r, int g, int b)
        => unchecked((int)(0xFF000000u | ((uint)Math.Clamp(r, 0, 255) << 16) | ((uint)Math.Clamp(g, 0, 255) << 8) | (uint)Math.Clamp(b, 0, 255)));

    private static void CopyIfExists(string? sourcePath, string destPath)
    {
        if (!string.IsNullOrWhiteSpace(sourcePath) && File.Exists(sourcePath))
            File.Copy(sourcePath, destPath, overwrite: true);
    }

    private static void CopyMissAudios(IReadOnlyList<string> missPaths, string destDir)
    {
        int idx = 0;
        foreach (string missPath in missPaths)
        {
            if (string.IsNullOrWhiteSpace(missPath) || !File.Exists(missPath)) continue;
            string ext = Path.GetExtension(missPath).ToLowerInvariant();
            if (ext is not (".ogg" or ".wav" or ".mp3")) ext = ".ogg";
            string fileName = idx == 0 ? $"miss{ext}" : $"miss{idx}{ext}";
            File.Copy(missPath, Path.Combine(destDir, fileName), overwrite: true);
            idx++;
        }
    }

    private static void WriteSkinJson(string path, NoteSystemKind kind, SkinOptions opt)
    {
        var obj = new JsonObject
        {
            ["noteSystem"] = kind == NoteSystemKind.Fmm ? "fmm" : "atlas",
        };
        if (opt.NoteScale is > 0.01f)
            obj["noteScale"] = MathF.Round(opt.NoteScale.Value, 4);
        if (opt.ReceptorScale is > 0.01f)
            obj["receptorScale"] = MathF.Round(opt.ReceptorScale.Value, 4);

        obj["noteAlpha"] = MathF.Round(Math.Clamp(opt.NoteAlpha, 0f, 1f), 3);
        obj["strumAlpha"] = MathF.Round(Math.Clamp(opt.StrumAlpha, 0f, 1f), 3);
        obj["holdAlpha"] = MathF.Round(Math.Clamp(opt.HoldAlpha, 0f, 1f), 3);

        if (kind == NoteSystemKind.Fmm)
        {
            obj["dropShadow"] = opt.DropShadow;
            var ncArr = new JsonArray();
            var pcArr = new JsonArray();
            foreach (var rgb in opt.NoteColors)
            {
                string hex = ToHex(rgb);
                ncArr.Add(hex);
                pcArr.Add(ToLightenedHex(rgb, 0.30f));
            }
            obj["noteColors"] = ncArr;
            obj["pressedColors"] = pcArr;
            obj["strumColor"] = ToHex(opt.StrumColor);
        }
        else
        {
            float fps = Math.Clamp(opt.AnimFps, 1f, 120f);
            obj["fps"] = new JsonArray(fps, fps, fps, fps);
            obj["colorizeByLane"] = opt.ColorizeByLane;
            var ncArr = new JsonArray();
            foreach (var rgb in opt.NoteColors)
                ncArr.Add(ToHex(rgb));
            obj["noteColors"] = ncArr;
            obj["strumColor"] = ToHex(opt.StrumColor);
        }

        obj["tintNegative"] = new JsonArray(
            Math.Clamp(opt.TintNegative.Length > 0 ? opt.TintNegative[0] : 255, 0, 255),
            Math.Clamp(opt.TintNegative.Length > 1 ? opt.TintNegative[1] : 50, 0, 255),
            Math.Clamp(opt.TintNegative.Length > 2 ? opt.TintNegative[2] : 50, 0, 255));
        if (opt.Antialiasing is bool aa) obj["antialiasing"] = aa;
        obj["tintPositive"] = new JsonArray(
            Math.Clamp(opt.TintPositive.Length > 0 ? opt.TintPositive[0] : 0, 0, 255),
            Math.Clamp(opt.TintPositive.Length > 1 ? opt.TintPositive[1] : 200, 0, 255),
            Math.Clamp(opt.TintPositive.Length > 2 ? opt.TintPositive[2] : 255, 0, 255));

        File.WriteAllText(path, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    private static string ToHex(int[] rgb)
    {
        int r = Math.Clamp(rgb.Length > 0 ? rgb[0] : 255, 0, 255);
        int g = Math.Clamp(rgb.Length > 1 ? rgb[1] : 255, 0, 255);
        int b = Math.Clamp(rgb.Length > 2 ? rgb[2] : 255, 0, 255);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static string ToLightenedHex(int[] rgb, float t)
    {
        int r = Math.Clamp((int)MathF.Round((rgb.Length > 0 ? rgb[0] : 255) + (255 - (rgb.Length > 0 ? rgb[0] : 255)) * t), 0, 255);
        int g = Math.Clamp((int)MathF.Round((rgb.Length > 1 ? rgb[1] : 255) + (255 - (rgb.Length > 1 ? rgb[1] : 255)) * t), 0, 255);
        int b = Math.Clamp((int)MathF.Round((rgb.Length > 2 ? rgb[2] : 255) + (255 - (rgb.Length > 2 ? rgb[2] : 255)) * t), 0, 255);
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    /// <summary>Imports one archive (.zip/.rar) or a collection of loose skin files into notestyles/.</summary>
    public static ImportResult ImportFromFiles(IReadOnlyList<string> filePaths, GraphicsDevice gd, string? preferredName = null)
    {
        if (filePaths == null || filePaths.Count == 0)
            return new ImportResult(false, null, NoteSystemKind.Atlas, "No files selected.");

        var existing = filePaths.Where(File.Exists).ToList();
        if (existing.Count == 0)
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Selected files could not be read.");

        // Single .osk skin archive: import directly via OsuLibrary.
        if (existing.Count == 1 && Osu.OsuLibrary.IsSkinArchive(existing[0]))
        {
            var osuRes = Osu.OsuLibrary.Import(existing[0]);
            if (!osuRes.Ok || string.IsNullOrEmpty(osuRes.Path))
                return new ImportResult(false, null, NoteSystemKind.Atlas, osuRes.Message);
            string installedName = Path.GetFileName(osuRes.Path);
            return new ImportResult(true, installedName, NoteSystemKind.Atlas, $"Imported osu!mania skin '{installedName}'!");
        }

        // Single archive (.zip / .rar): unpack safely and run the shared directory importer.
        if (existing.Count == 1 && IsArchivePath(existing[0]))
            return ImportFromArchive(existing[0], gd, preferredName);

        string staging = CreateTempDir("fmp_ns_files_");
        try
        {
            foreach (var src in existing)
            {
                string ext = Path.GetExtension(src);
                if (!AllowedExtensions.Contains(ext)) continue;
                string name = Path.GetFileName(src);
                File.Copy(src, Path.Combine(staging, name), overwrite: true);
            }

            string? guessed = preferredName;
            if (string.IsNullOrWhiteSpace(guessed))
                guessed = GuessStyleNameFromFiles(Directory.GetFiles(staging));

            return ImportPreparedDirectory(staging, gd, guessed, allowSinglePngAsNote: true);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    /// <summary>Imports a user-picked folder (FMM or Codename Atlas XML) into notestyles/.</summary>
    public static ImportResult ImportFromFolder(string folderPath, GraphicsDevice gd, string? preferredName = null)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Selected folder does not exist.");

        string staging = CreateTempDir("fmp_ns_dir_");
        try
        {
            CopyAllowedTree(folderPath, staging, depth: 0);
            string name = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName!
                : Path.GetFileName(folderPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            return ImportPreparedDirectory(staging, gd, name, allowSinglePngAsNote: false);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Folder import failed: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    private static ImportResult ImportFromArchive(string archivePath, GraphicsDevice gd, string? preferredName)
    {
        string staging = CreateTempDir("fmp_ns_arc_");
        try
        {
            ExtractArchiveSafe(archivePath, staging);
            string baseName = !string.IsNullOrWhiteSpace(preferredName)
                ? preferredName!
                : Path.GetFileNameWithoutExtension(archivePath);
            return ImportPreparedDirectory(staging, gd, baseName, allowSinglePngAsNote: true);
        }
        catch (Exception ex)
        {
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Archive error: {ex.Message}");
        }
        finally
        {
            TryDeleteDir(staging);
        }
    }

    private static ImportResult ImportPreparedDirectory(string rootDir, GraphicsDevice gd, string? preferredName, bool allowSinglePngAsNote)
    {
        var (skinRoot, unwrappedName) = FindSkinRoot(rootDir);
        if (skinRoot == null)
            return new ImportResult(false, null, NoteSystemKind.Atlas,
                "No valid FMM (note.png) or Atlas XML (PNG + XML) files found.");

        string chosenName = !string.IsNullOrWhiteSpace(unwrappedName) ? unwrappedName! : (preferredName ?? "");
        NoteSystemKind kind = DetectSkinKind(skinRoot, allowSinglePngAsNote);

        // Normalize staging copy so FMM filenames, XML pairing, and skin.json work on all OSes (case-sensitive Android).
        string normalized = CreateTempDir("fmp_ns_norm_");
        try
        {
            CopyAllowedTree(skinRoot, normalized, depth: 0);
            if (kind == NoteSystemKind.Fmm)
            {
                NormalizeFmmDirectory(normalized, allowSinglePngAsNote);
                if (string.IsNullOrWhiteSpace(chosenName)) chosenName = "Custom FMM";
            }
            else
            {
                if (!VSliceNoteSkin.IsVSliceFolder(normalized) && !PsychNoteSkin.IsPsychFolder(normalized) && !NightmareVisionNoteSkin.IsNmvFolder(normalized))
                    NormalizeAtlasDirectory(normalized);
                if (string.IsNullOrWhiteSpace(chosenName))
                    chosenName = GuessStyleNameFromFiles(Directory.GetFiles(normalized)) ?? "Custom Atlas";
            }

            string stylesRoot = PlatformPaths.GetNoteStylesPath();
            Directory.CreateDirectory(stylesRoot);
            // SAVE of an edited skin (ReplaceOnImport): built under a temporary name, swapped in once it loads
            var replace = TakeReplaceRequest();
            string finalName = replace != null ? SavingName(stylesRoot, chosenName) : PickUniqueStyleName(stylesRoot, chosenName);
            string destDir = Path.Combine(stylesRoot, finalName);

            CopyAllowedTree(normalized, destDir, depth: 0);
            if (replace != null) CopyManualConfig(replace, destDir);

            NoteStyle? loaded = NoteStyle.LoadFromFolder(destDir, gd);
            if (!IsLoadedStyleUsable(loaded))
            {
                TryDeleteDir(destDir);
                return new ImportResult(false, null, kind,
                    kind == NoteSystemKind.Fmm
                        ? "Failed to load FMM skin (note.png could not be decoded)."
                        : "Failed to load skin (missing valid arrow frames).");
            }

            string typeLabel = loaded!.NoteSystem == NoteSystemKind.Fmm ? "FMM"
                : loaded.IsNightmareVision ? "Nightmare Vision"
                : loaded.IsVSlice ? (loaded.IsPixel ? "V-Slice (Pixel)" : "V-Slice")
                : loaded.IsPsychEngine ? (loaded.IsPixel ? "Psych Engine (Pixel)" : "Psych Engine")
                : "Atlas XML";

            if (replace != null)
            {
                string? saved = SwapReplacedStyle(replace, stylesRoot, destDir, chosenName, out string swapError);
                return saved == null
                    ? new ImportResult(false, null, kind, swapError)
                    : new ImportResult(true, saved, loaded.NoteSystem, $"Saved '{saved}' ({typeLabel})");
            }

            return new ImportResult(true, finalName, loaded.NoteSystem,
                $"Added '{finalName}' ({typeLabel})");
        }
        finally
        {
            TryDeleteDir(normalized);
        }
    }

    private static bool IsLoadedStyleUsable(NoteStyle? style)
    {
        if (style == null) return false;
        if (style.NoteSystem == NoteSystemKind.Fmm)
            return style.Fmm?.Note != null;
        for (int lane = 0; lane < 4; lane++)
            if (style.NoteFrames[lane, 0] != null) return true;
        return false;
    }

    private static NoteSystemKind DetectSkinKind(string dir, bool allowSinglePngAsNote)
    {
        if (NightmareVisionNoteSkin.IsNmvFolder(dir) || VSliceNoteSkin.IsVSliceFolder(dir) || PsychNoteSkin.IsPsychFolder(dir))
            return NoteSystemKind.Atlas;

        if (HasAtlasPair(dir) || HasAtlasPair(Path.Combine(dir, "shared", "images")))
            return NoteSystemKind.Atlas;

        // If loose files have at least 1 PNG and 1 XML (even with different names), treat as Atlas XML.
        if (HasAnyExtension(dir, ".png") && HasAnyExtension(dir, ".xml"))
            return NoteSystemKind.Atlas;

        if (FmmNoteSystem.IsFmmFolder(dir) || HasNamedFile(dir, "note.png"))
            return NoteSystemKind.Fmm;

        if (allowSinglePngAsNote && Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly).Length > 0)
            return NoteSystemKind.Fmm;

        return NoteSystemKind.Atlas;
    }

    private static void NormalizeFmmDirectory(string dir, bool allowSinglePngAsNote)
    {
        // Enforce exact lowercase FMM asset names (case-sensitive on Android/Linux).
        foreach (var file in Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly))
        {
            string name = Path.GetFileName(file);
            if (FmmCanonicalNames.TryGetValue(name, out string? canonical) && name != canonical)
            {
                string target = Path.Combine(dir, canonical);
                if (!File.Exists(target)) File.Move(file, target);
            }
            else if (name.StartsWith("miss", StringComparison.OrdinalIgnoreCase))
            {
                string lower = Path.Combine(dir, name.ToLowerInvariant());
                if (lower != file && !File.Exists(lower)) File.Move(file, lower);
            }
        }

        // Single standalone PNG without note.png -> promote to note.png
        string notePath = Path.Combine(dir, FmmNoteSystem.NoteFile);
        if (!File.Exists(notePath) && allowSinglePngAsNote)
        {
            var pngs = Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly);
            if (pngs.Length == 1)
                File.Move(pngs[0], notePath);
        }

        // Ensure skin.json declares "noteSystem": "fmm" so GetAvailableStyles & NoteStyle recognize it.
        string skinJsonPath = Path.Combine(dir, "skin.json");
        JsonObject? obj = null;
        if (File.Exists(skinJsonPath))
        {
            try { obj = JsonNode.Parse(File.ReadAllText(skinJsonPath)) as JsonObject; }
            catch { obj = null; }
        }
        obj ??= new JsonObject();
        if (!obj.ContainsKey("noteSystem") || !string.Equals(obj["noteSystem"]?.ToString(), "fmm", StringComparison.OrdinalIgnoreCase))
        {
            obj["noteSystem"] = "fmm";
            File.WriteAllText(skinJsonPath, obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static void NormalizeAtlasDirectory(string dir)
    {
        var pngs = Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly)
            .Where(f => !IsReservedAtlasName(f)).ToArray();
        var xmls = Directory.GetFiles(dir, "*.xml", SearchOption.TopDirectoryOnly)
            .Where(f => !IsReservedAtlasName(f)).ToArray();
        bool hasMatchingPair = pngs.Any(p => File.Exists(Path.ChangeExtension(p, ".xml")));

        // Common user mistake when picking two loose files: arrow.png + notes.xml -> match XML name to PNG.
        if (!hasMatchingPair && pngs.Length == 1 && xmls.Length == 1)
        {
            string matchedXml = Path.ChangeExtension(pngs[0], ".xml");
            if (!File.Exists(matchedXml))
                File.Move(xmls[0], matchedXml);
        }

        // Normalize skin.json / config.json casing for Android/Linux.
        foreach (string targetName in new[] { "skin.json", "config.json", "funkin.json" })
        {
            var match = Directory.GetFiles(dir, "*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => string.Equals(Path.GetFileName(f), targetName, StringComparison.OrdinalIgnoreCase));
            if (match != null && Path.GetFileName(match) != targetName)
            {
                string dest = Path.Combine(dir, targetName);
                if (!File.Exists(dest)) File.Move(match, dest);
            }
        }
    }

    private static bool IsReservedAtlasName(string path)
    {
        string stem = Path.GetFileNameWithoutExtension(path);
        return string.Equals(stem, "negative", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "positive", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "badnote", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(stem, "goodnote", StringComparison.OrdinalIgnoreCase);
    }

    private static (string? Root, string? FolderName) FindSkinRoot(string rootDir)
    {
        string current = rootDir;
        string? unwrappedFolderName = null;

        for (int depth = 0; depth < 4; depth++)
        {
            if (IsCandidateSkinDir(current))
                return (current, unwrappedFolderName);

            var subdirs = Directory.GetDirectories(current)
                .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (subdirs.Length == 1 && Directory.GetFiles(current).Length == 0)
            {
                current = subdirs[0];
                unwrappedFolderName = Path.GetFileName(current);
                continue;
            }

            // Multiple folders inside an archive/pack: pick the first valid skin folder if top-level isn't one.
            foreach (var sub in subdirs)
            {
                if (IsCandidateSkinDir(sub))
                    return (sub, Path.GetFileName(sub));
            }
            break;
        }

        return (IsCandidateSkinDir(current) ? current : null, unwrappedFolderName);
    }

    private static bool IsCandidateSkinDir(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        if (NightmareVisionNoteSkin.IsNmvFolder(dir) || VSliceNoteSkin.IsVSliceFolder(dir) || PsychNoteSkin.IsPsychFolder(dir)) return true;
        if (HasAnyExtension(dir, ".png") && HasAnyExtension(dir, ".xml")) return true;
        if (HasAtlasPair(Path.Combine(dir, "shared", "images"))) return true;
        if (HasNamedFile(dir, "note.png") || FmmNoteSystem.IsFmmFolder(dir)) return true;
        return Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly).Length > 0;
    }

    private static bool HasAtlasPair(string dir)
    {
        if (!Directory.Exists(dir)) return false;
        foreach (var png in Directory.GetFiles(dir, "*.png", SearchOption.TopDirectoryOnly))
        {
            if (File.Exists(Path.ChangeExtension(png, ".xml")) ||
                Directory.GetFiles(dir, Path.GetFileNameWithoutExtension(png) + ".xml", SearchOption.TopDirectoryOnly).Length > 0)
                return true;
            string stem = Path.GetFileNameWithoutExtension(png);
            if (Directory.GetFiles(dir, "*.xml", SearchOption.TopDirectoryOnly)
                .Any(x => string.Equals(Path.GetFileNameWithoutExtension(x), stem, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static bool HasAnyExtension(string dir, string ext)
        => Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
            .Any(f => string.Equals(Path.GetExtension(f), ext, StringComparison.OrdinalIgnoreCase));

    private static bool HasNamedFile(string dir, string fileName)
        => Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly)
            .Any(f => string.Equals(Path.GetFileName(f), fileName, StringComparison.OrdinalIgnoreCase));

    private static bool IsArchivePath(string path)
    {
        string ext = Path.GetExtension(path);
        return string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(ext, ".rar", StringComparison.OrdinalIgnoreCase);
    }

    private static string? GuessStyleNameFromFiles(string[] files)
    {
        foreach (var f in files)
        {
            string ext = Path.GetExtension(f);
            if (!string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(ext, ".xml", StringComparison.OrdinalIgnoreCase))
                continue;
            string stem = Path.GetFileNameWithoutExtension(f);
            if (!string.IsNullOrWhiteSpace(stem) && !GenericAssetStems.Contains(stem))
                return stem;
        }
        return null;
    }

    private static string PickUniqueStyleName(string stylesRoot, string rawName)
    {
        string clean = SanitizeFolderName(rawName);
        if (string.IsNullOrWhiteSpace(clean)) clean = "Custom Arrows";

        string candidate = clean;
        int n = 2;
        while (DefaultMods.IsDefaultNoteStyle(candidate) ||
               Directory.EnumerateDirectories(stylesRoot)
                   .Any(d => string.Equals(Path.GetFileName(d), candidate, StringComparison.OrdinalIgnoreCase)))
        {
            candidate = $"{clean} ({n++})";
        }
        return candidate;
    }

    private static string SanitizeFolderName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "";
        char[] invalid = Path.GetInvalidFileNameChars();
        string cleaned = new string(raw.Trim().Select(c => Array.IndexOf(invalid, c) >= 0 ? '_' : c).ToArray()).Trim('.', ' ');
        return cleaned.Length > 48 ? cleaned[..48].Trim() : cleaned;
    }

    /// <summary>
    /// Extracts an .osk / .zip osu!mania skin (or copies an osu! skin folder) to a temporary
    /// preview directory and loads a live <see cref="NoteStyle"/> preview.
    /// </summary>
    public static OsuPreviewResult PrepareOsuPreview(string archiveOrFolder, GraphicsDevice gd)
    {
        if (string.IsNullOrWhiteSpace(archiveOrFolder))
            return new OsuPreviewResult { Error = "No .osk file or folder selected." };

        string staging = CreateTempDir("fmp_osk_prev_");
        try
        {
            bool isDir = Directory.Exists(archiveOrFolder);
            if (!isDir && !File.Exists(archiveOrFolder))
            {
                TryDeleteDir(staging);
                return new OsuPreviewResult { Error = "Selected file does not exist." };
            }

            if (isDir)
            {
                CopyTreeWithExtensions(archiveOrFolder, staging, OsuAllowedExtensions, depth: 0);
            }
            else
            {
                ExtractArchiveWithExtensions(archiveOrFolder, staging, OsuAllowedExtensions);
            }

            // Unwrap single wrapper folder if skin.ini / mania-note* lives one level down
            string skinRoot = staging;
            if (!Osu.OsuManiaSkin.IsSkinFolder(skinRoot))
            {
                var subDirs = Directory.GetDirectories(staging)
                    .Where(d => !string.Equals(Path.GetFileName(d), "__MACOSX", StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                foreach (var sub in subDirs)
                {
                    if (Osu.OsuManiaSkin.IsSkinFolder(sub))
                    {
                        skinRoot = sub;
                        break;
                    }
                }
            }

            if (!Osu.OsuManiaSkin.IsSkinFolder(skinRoot))
            {
                TryDeleteDir(staging);
                return new OsuPreviewResult { Error = "No osu!mania skin assets (skin.ini / mania-note*) found." };
            }

            // Read skin.ini metadata for suggested name & summary
            string suggested = isDir
                ? Path.GetFileName(archiveOrFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : Path.GetFileNameWithoutExtension(archiveOrFolder);
            string infoLine = "skin.ini: none (default 4K layout)";
            string? iniPath = CaseInsensitivePaths.ResolveFile(skinRoot, "skin.ini");
            if (iniPath != null)
            {
                var ini = Osu.OsuSkinIni.Parse(File.ReadAllText(iniPath));
                if (!string.IsNullOrWhiteSpace(ini.Name))
                    suggested = ini.Name;
                infoLine = $"skin.ini v{ini.Version}" + (ini.Mania.ContainsKey(4) ? " | [Mania] 4K config" : " | default 4K");
            }
            if (!suggested.StartsWith("osu!", StringComparison.OrdinalIgnoreCase))
                suggested = "osu! " + suggested;

            var previewStyle = Osu.OsuManiaSkin.Load(skinRoot, gd);
            if (previewStyle == null)
            {
                TryDeleteDir(staging);
                return new OsuPreviewResult { Error = "Could not load 4K mania notes from this skin." };
            }

            // Flatten into staging root if unwrapped from a subfolder
            if (!string.Equals(skinRoot, staging, StringComparison.OrdinalIgnoreCase))
            {
                string flat = CreateTempDir("fmp_osk_flat_");
                CopyTreeWithExtensions(skinRoot, flat, OsuAllowedExtensions, depth: 0);
                TryDeleteDir(staging);
                staging = flat;
            }

            return new OsuPreviewResult
            {
                Success = true,
                StagingDir = staging,
                PreviewStyle = previewStyle,
                SuggestedName = suggested,
                InfoLine = infoLine,
            };
        }
        catch (Exception ex)
        {
            TryDeleteDir(staging);
            return new OsuPreviewResult { Error = $"Failed to read .osk skin: {ex.Message}" };
        }
    }

    /// <summary>
    /// Installs a prepared osu!mania skin folder into mods/notestyles/ with optional custom miss sounds.
    /// Does NOT write skin.json so OsuManiaSkin.IsSkinFolder keeps recognizing it.
    /// </summary>
    public static ImportResult CreateOsuFromStaging(
        string stagingDir,
        string? skinName,
        IReadOnlyList<string> missSounds,
        GraphicsDevice gd)
    {
        if (string.IsNullOrWhiteSpace(stagingDir) || !Directory.Exists(stagingDir))
            return new ImportResult(false, null, NoteSystemKind.Atlas, "No .osk skin or folder selected.");

        if (!Osu.OsuManiaSkin.IsSkinFolder(stagingDir))
            return new ImportResult(false, null, NoteSystemKind.Atlas, "Selected folder does not contain valid osu!mania notes.");

        string stylesRoot = PlatformPaths.GetNoteStylesPath();
        Directory.CreateDirectory(stylesRoot);

        string preferred = !string.IsNullOrWhiteSpace(skinName) ? skinName.Trim() : "osu! Custom";
        string folderName = PickUniqueStyleName(stylesRoot, preferred);
        string destDir = Path.Combine(stylesRoot, folderName);

        try
        {
            CopyTreeWithExtensions(stagingDir, destDir, OsuAllowedExtensions, depth: 0);
            if (missSounds.Count > 0)
                CopyMissAudios(missSounds, destDir);

            var verify = Osu.OsuManiaSkin.Load(destDir, gd);
            if (verify == null)
            {
                TryDeleteDir(destDir);
                return new ImportResult(false, null, NoteSystemKind.Atlas, "Validation failed: could not load 4K notes from osu! skin.");
            }

            Console.WriteLine($"[NoteStyleImporter] Imported osu!mania skin '{folderName}'");
            return new ImportResult(true, folderName, NoteSystemKind.Atlas, $"Imported osu!mania skin '{folderName}'!");
        }
        catch (Exception ex)
        {
            TryDeleteDir(destDir);
            return new ImportResult(false, null, NoteSystemKind.Atlas, $"Failed to install osu! skin: {ex.Message}");
        }
    }

    private static void ExtractArchiveSafe(string archivePath, string outDir)
        => ExtractArchiveWithExtensions(archivePath, outDir, AllowedExtensions);

    private static void ExtractArchiveWithExtensions(string archivePath, string outDir, HashSet<string> allowed)
    {
        string rootFull = Path.GetFullPath(outDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                          + Path.DirectorySeparatorChar;
        string ext = Path.GetExtension(archivePath);
        if (string.Equals(ext, ".zip", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(ext, ".osk", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                using var zip = ZipFile.OpenRead(archivePath);
                foreach (var entry in zip.Entries)
                {
                    if (string.IsNullOrEmpty(entry.Name) || entry.FullName.EndsWith('/')) continue;
                    string rel = entry.FullName.Replace('\\', '/').TrimStart('/');
                    string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
                    if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!allowed.Contains(Path.GetExtension(destPath))) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                    entry.ExtractToFile(destPath, overwrite: true);
                }
                return;
            }
            catch { /* fall through to SharpCompress */ }
        }

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory || string.IsNullOrWhiteSpace(entry.Key)) continue;
            string rel = entry.Key.Replace('\\', '/').TrimStart('/');
            string destPath = Path.GetFullPath(Path.Combine(outDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!destPath.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue;
            if (!allowed.Contains(Path.GetExtension(destPath))) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.WriteToFile(destPath, new ExtractionOptions { Overwrite = true });
        }
    }

    private static void CopyAllowedTree(string srcDir, string dstDir, int depth)
        => CopyTreeWithExtensions(srcDir, dstDir, AllowedExtensions, depth);

    private static void CopyTreeWithExtensions(string srcDir, string dstDir, HashSet<string> allowed, int depth)
    {
        if (depth > 6) return;
        Directory.CreateDirectory(dstDir);
        foreach (var file in Directory.GetFiles(srcDir))
        {
            if (!allowed.Contains(Path.GetExtension(file))) continue;
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
        }
        foreach (var sub in Directory.GetDirectories(srcDir))
        {
            string name = Path.GetFileName(sub);
            if (string.Equals(name, "__MACOSX", StringComparison.OrdinalIgnoreCase)) continue;
            CopyTreeWithExtensions(sub, Path.Combine(dstDir, name), allowed, depth + 1);
        }
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { }
    }
}
