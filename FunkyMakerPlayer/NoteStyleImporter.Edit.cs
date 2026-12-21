#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace FunkyMakerPlayer;

/// <summary>
/// EDIT / DELETE of installed note styles from the ARROWS menu (fork, 2026-12-21). Works the same on
/// desktop and Android: everything stays inside <see cref="PlatformPaths.GetNoteStylesPath"/>.
/// <list type="bullet">
/// <item>Only the player's own skins: the ones shipped in DefaultMods (<see cref="DefaultMods.IsShippedNoteStyle"/>)
/// are restored at every start, so they are neither edited nor deleted.</item>
/// <item>EDIT is offered when the creator can rebuild the folder without losing anything: every file must map
/// to a creator slot (FMM images, Codename / Psych / NMV / V-Slice atlases, X / O atlases, the NMV or V-Slice
/// JSON, miss sounds, skin.json, an auto-generated config.json). osu!mania skins, sub-folder layouts and
/// folders with other files are delete-only.</item>
/// <item>The creator edits a copy in %TEMP% (<see cref="PrepareEdit"/>). SAVE builds the new folder next to
/// the old one, checks that it loads, then removes the old folder and gives the new one its name; when the
/// old folder can't be removed, it is completed from the copy and nothing changes.</item>
/// </list>
/// </summary>
public static partial class NoteStyleImporter
{
    public enum EditKind { Fmm, Codename, NightmareVision, Psych, VSlice }

    /// <summary>The files and options of an installed skin, mapped to the creator's slots.</summary>
    public sealed class EditSource
    {
        public string StyleName = "";
        /// <summary>Folder the paths below are in: the skin itself (analysis) or the temporary copy (editing).</summary>
        public string Folder = "";
        public EditKind Kind;
        public string? MainPng, MainXml, NegativePng, NegativeXml, PositivePng, PositiveXml;
        /// <summary>Nightmare Vision noteskin JSON or V-Slice NoteStyle JSON.</summary>
        public string? SkinJson;
        public string? StrumPng, StrumXml, HoldPng;
        public string? FmmNote, FmmGood, FmmBad, FmmTrail, FmmEnd;
        public List<string> MissSounds = new();
        /// <summary>A hand-written config.json (Codename frame mapping): kept on SAVE while the atlas is not replaced.</summary>
        public string? ManualConfig;
        public SkinOptions Options = SkinOptions.DefaultForAtlas();

        internal EditSource Rebased(string folder)
        {
            string? R(string? p) => p == null ? null : Path.Combine(folder, Path.GetFileName(p));
            return new EditSource
            {
                StyleName = StyleName, Folder = folder, Kind = Kind,
                MainPng = R(MainPng), MainXml = R(MainXml),
                NegativePng = R(NegativePng), NegativeXml = R(NegativeXml),
                PositivePng = R(PositivePng), PositiveXml = R(PositiveXml),
                SkinJson = R(SkinJson), StrumPng = R(StrumPng), StrumXml = R(StrumXml), HoldPng = R(HoldPng),
                FmmNote = R(FmmNote), FmmGood = R(FmmGood), FmmBad = R(FmmBad), FmmTrail = R(FmmTrail), FmmEnd = R(FmmEnd),
                MissSounds = MissSounds.Select(m => R(m)!).ToList(),
                ManualConfig = R(ManualConfig),
                Options = Options,
            };
        }
    }

    private const string EditCopyPrefix = "fmp_ns_edit_";
    private static readonly Regex MissSoundName =
        new(@"^miss(note)?(\d+)?\.(ogg|wav|mp3)$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The folder of a player-installed skin, or null (shipped skin, bad name, missing folder).</summary>
    public static string? UserStyleFolder(string? styleName)
    {
        if (string.IsNullOrWhiteSpace(styleName) || DefaultMods.IsShippedNoteStyle(styleName)) return null;
        if (styleName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || styleName is "." or "..") return null;
        string root = Path.GetFullPath(PlatformPaths.GetNoteStylesPath());
        string dir = Path.GetFullPath(Path.Combine(root, styleName));
        string? parent = Path.GetDirectoryName(dir);
        if (parent == null || !string.Equals(parent.TrimEnd('/', '\\'), root.TrimEnd('/', '\\'), StringComparison.OrdinalIgnoreCase))
            return null;
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>Deletes a player-installed skin folder. Shipped skins are refused.</summary>
    public static bool DeleteStyle(string styleName, out string error)
    {
        error = "";
        if (DefaultMods.IsShippedNoteStyle(styleName))
        {
            error = "Skins that come with the game can't be deleted.";
            return false;
        }
        string? dir = UserStyleFolder(styleName);
        if (dir == null)
        {
            error = $"'{styleName}' was not found.";
            return false;
        }
        try
        {
            Directory.Delete(dir, recursive: true);
            return true;
        }
        catch (Exception ex)
        {
            if (!Directory.Exists(dir)) return true;
            error = $"Could not delete '{styleName}': {ex.Message}";
            return false;
        }
    }

    /// <summary>
    /// Maps an installed skin to the creator's slots, or returns null with the reason it can only be deleted.
    /// <paramref name="loaded"/> is the skin as the game loads it (its type decides the creator section).
    /// Reads only file names and JSON, so it is cheap enough to run when the selection changes.
    /// </summary>
    public static EditSource? AnalyzeForEdit(string styleName, NoteStyle? loaded, out string reason)
    {
        reason = "";
        if (DefaultMods.IsShippedNoteStyle(styleName)) { reason = "Comes with the game"; return null; }
        string? dir = UserStyleFolder(styleName);
        if (dir == null) { reason = "Folder not found"; return null; }
        if (loaded == null) { reason = "It does not load"; return null; }
        if (loaded.OsuSkinFolder != null) { reason = "osu!mania skins can only be deleted"; return null; }

        try
        {
            if (Directory.EnumerateDirectories(dir).Any(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Any()))
            {
                reason = "Uses sub-folders (made outside the creator)";
                return null;
            }

            var files = Directory.GetFiles(dir).ToList();
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string? Take(string fileName)
            {
                string? f = files.FirstOrDefault(x => string.Equals(Path.GetFileName(x), fileName, StringComparison.OrdinalIgnoreCase));
                if (f != null) used.Add(f);
                return f;
            }
            bool TakePair(string stem, out string? png, out string? xml)
            {
                png = files.FirstOrDefault(x => string.Equals(Path.GetFileName(x), stem + ".png", StringComparison.OrdinalIgnoreCase));
                xml = files.FirstOrDefault(x => string.Equals(Path.GetFileName(x), stem + ".xml", StringComparison.OrdinalIgnoreCase));
                if (png == null || xml == null) { png = xml = null; return false; }
                used.Add(png); used.Add(xml);
                return true;
            }

            var src = new EditSource
            {
                StyleName = styleName,
                Folder = dir,
                Kind = loaded.NoteSystem == NoteSystemKind.Fmm ? EditKind.Fmm
                    : loaded.IsNightmareVision ? EditKind.NightmareVision
                    : loaded.IsVSlice ? EditKind.VSlice
                    : loaded.IsPsychEngine ? EditKind.Psych
                    : EditKind.Codename,
            };

            string? skinJson = Take("skin.json");
            foreach (string f in files.Where(f => MissSoundName.IsMatch(Path.GetFileName(f)))
                         .OrderBy(f => MissOrder(Path.GetFileName(f))))
            {
                used.Add(f);
                src.MissSounds.Add(f);
            }
            if (Take("config.json") is { } config && !IsAutoGeneratedConfig(config))
                src.ManualConfig = config;

            if (src.Kind == EditKind.Fmm)
            {
                src.FmmNote = Take(FmmNoteSystem.NoteFile);
                if (src.FmmNote == null) { reason = "note.png is missing"; return null; }
                src.FmmGood = Take(FmmNoteSystem.GoodNoteFile);
                src.FmmBad = Take(FmmNoteSystem.BadNoteFile);
                src.FmmTrail = Take(FmmNoteSystem.HoldTrailFile);
                src.FmmEnd = Take(FmmNoteSystem.HoldEndFile);
            }
            else
            {
                if (TakePair("negative", out var np, out var nx)) { src.NegativePng = np; src.NegativeXml = nx; }
                if (TakePair("positive", out var pp, out var px)) { src.PositivePng = pp; src.PositiveXml = px; }

                if (src.Kind == EditKind.VSlice)
                {
                    if (!TakePair("notes", out var mp, out var mx)) { reason = "Not laid out like a creator V-Slice skin"; return null; }
                    src.MainPng = mp; src.MainXml = mx;
                    if (TakePair("noteStrumline", out var sp, out var sx)) { src.StrumPng = sp; src.StrumXml = sx; }
                    src.HoldPng = Take("NOTE_hold_assets.png");
                    src.SkinJson = VSliceNoteSkin.FindVSliceJson(dir);
                    if (src.SkinJson != null) used.Add(src.SkinJson);
                }
                else
                {
                    if (src.Kind == EditKind.NightmareVision)
                    {
                        src.SkinJson = NightmareVisionNoteSkin.FindSkinJson(dir);
                        if (src.SkinJson != null) used.Add(src.SkinJson);
                        string? tex = ReadNoteTexture(src.SkinJson);
                        if (tex != null && TakePair(tex, out var tp, out var tx)) { src.MainPng = tp; src.MainXml = tx; }
                    }
                    if (src.MainPng == null)
                    {
                        // the one PNG + XML pair that isn't negative / positive
                        var stems = files.Where(f => !used.Contains(f) && f.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
                            .Select(f => Path.GetFileNameWithoutExtension(f))
                            .Where(s => files.Any(x => string.Equals(Path.GetFileName(x), s + ".xml", StringComparison.OrdinalIgnoreCase)))
                            .ToList();
                        if (stems.Count != 1)
                        {
                            reason = stems.Count == 0 ? "No PNG + XML atlas the creator can use" : "Has more than one note atlas";
                            return null;
                        }
                        TakePair(stems[0], out var ap, out var ax);
                        src.MainPng = ap; src.MainXml = ax;
                    }
                }
            }

            string? extra = files.FirstOrDefault(f => !used.Contains(f));
            if (extra != null)
            {
                reason = $"Has files the creator doesn't use ({Path.GetFileName(extra)})";
                return null;
            }

            src.Options = src.Kind switch
            {
                EditKind.Fmm => SkinOptions.DefaultForFmm(),
                EditKind.NightmareVision => NmvOptionsFor(src.SkinJson),
                EditKind.Psych => SkinOptions.DefaultForPsych(),
                EditKind.VSlice => SkinOptions.DefaultForVSlice(),
                _ => SkinOptions.DefaultForAtlas(),
            };
            if (skinJson != null) ReadSkinOptions(skinJson, src.Options);
            return src;
        }
        catch (Exception ex)
        {
            reason = $"Could not read the folder: {ex.Message}";
            return null;
        }
    }

    /// <summary>Copies the analysed skin to a temporary folder; the creator edits that copy.</summary>
    public static EditSource PrepareEdit(EditSource analysed)
    {
        string copy = CreateTempDir(EditCopyPrefix);
        try
        {
            foreach (string f in Directory.GetFiles(analysed.Folder))
                File.Copy(f, Path.Combine(copy, Path.GetFileName(f)), overwrite: true);
            return analysed.Rebased(copy);
        }
        catch
        {
            TryDeleteDir(copy);
            throw;
        }
    }

    /// <summary>Deletes the temporary copy made by <see cref="PrepareEdit"/> (never a skin folder).</summary>
    public static void DiscardEdit(EditSource? edit)
    {
        if (edit == null || string.IsNullOrEmpty(edit.Folder)) return;
        if (!Path.GetFileName(edit.Folder.TrimEnd('/', '\\')).StartsWith(EditCopyPrefix, StringComparison.Ordinal)) return;
        TryDeleteDir(edit.Folder);
    }

    /// <summary>
    /// Deletes edit copies left in %TEMP% when the game was closed (or killed, on Android) with the creator
    /// editing a skin. Copies younger than 30 minutes are kept, in case another copy of the game is editing.
    /// </summary>
    public static void CleanStaleEditCopies()
    {
        try
        {
            foreach (string dir in Directory.EnumerateDirectories(Path.GetTempPath(), EditCopyPrefix + "*"))
                if (DateTime.UtcNow - Directory.GetLastWriteTimeUtc(dir) > TimeSpan.FromMinutes(30))
                    TryDeleteDir(dir);
        }
        catch { }
    }

    // ── SAVE: the next import replaces the edited skin ──────────────────────────────────────────

    private sealed class ReplaceRequest
    {
        public string OldName = "";
        public string? ManualConfig;
        public string? Backup;
    }

    [ThreadStatic] private static ReplaceRequest? _replace;

    private sealed class ReplaceScope : IDisposable
    {
        public void Dispose() => _replace = null;
    }

    /// <summary>
    /// While the returned scope is open, the next creator import replaces <paramref name="oldName"/> instead of
    /// adding a new skin. <paramref name="manualConfig"/> (a hand-written config.json) is put in the new folder;
    /// <paramref name="backup"/> (the edit copy) restores the old folder if it can't be removed whole.
    /// </summary>
    public static IDisposable ReplaceOnImport(string oldName, string? manualConfig, string? backup)
    {
        _replace = new ReplaceRequest { OldName = oldName, ManualConfig = manualConfig, Backup = backup };
        return new ReplaceScope();
    }

    /// <summary>Takes the pending replace request (once), if it names an existing player skin.</summary>
    private static ReplaceRequest? TakeReplaceRequest()
    {
        var r = _replace;
        _replace = null;
        return r != null && UserStyleFolder(r.OldName) != null ? r : null;
    }

    /// <summary>
    /// The new folder (built under a temporary name and loaded fine) takes the edited skin's place: the old
    /// folder is removed and the new one renamed to <paramref name="chosenName"/>. Returns the final name, or
    /// null with an error when the old folder could not be removed (it is then completed from the backup).
    /// </summary>
    private static string? SwapReplacedStyle(ReplaceRequest r, string stylesRoot, string newDir, string chosenName, out string error)
    {
        error = "";
        string oldDir = Path.Combine(stylesRoot, r.OldName);
        try
        {
            Directory.Delete(oldDir, recursive: true);
        }
        catch (Exception ex)
        {
            if (Directory.Exists(oldDir))
            {
                if (r.Backup != null && Directory.Exists(r.Backup))
                    foreach (string f in Directory.GetFiles(r.Backup))
                    {
                        string dest = Path.Combine(oldDir, Path.GetFileName(f));
                        try { if (!File.Exists(dest)) File.Copy(f, dest); } catch { }
                    }
                TryDeleteDir(newDir);
                error = $"Could not replace '{r.OldName}' (in use?): {ex.Message}";
                return null;
            }
        }

        string finalName = PickUniqueStyleName(stylesRoot, chosenName);
        try
        {
            Directory.Move(newDir, Path.Combine(stylesRoot, finalName));
            return finalName;
        }
        catch
        {
            return Path.GetFileName(newDir); // still a working skin under its temporary name
        }
    }

    private static string SavingName(string stylesRoot, string chosenName)
        => PickUniqueStyleName(stylesRoot, (SanitizeFolderName(chosenName) is { Length: > 0 } n ? n : "Custom Arrows") + " (saving)");

    private static void CopyManualConfig(ReplaceRequest r, string destDir)
    {
        if (r.ManualConfig == null || !File.Exists(r.ManualConfig)) return;
        string dest = Path.Combine(destDir, "config.json");
        if (!File.Exists(dest)) File.Copy(r.ManualConfig, dest);
    }

    // ── Reading skin.json back into creator options ─────────────────────────────────────────────

    private static int MissOrder(string fileName)
    {
        var m = MissSoundName.Match(fileName);
        int n = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 0;
        return (m.Groups[1].Success ? 100 : 0) + n;
    }

    private static bool IsAutoGeneratedConfig(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path)) is JsonObject o &&
                   o["autoGenerated"] is JsonValue v && v.TryGetValue<bool>(out bool auto) && auto;
        }
        catch { return false; }
    }

    private static string? ReadNoteTexture(string? nmvJson)
    {
        if (nmvJson == null) return null;
        try
        {
            if (JsonNode.Parse(File.ReadAllText(nmvJson)) is JsonObject o &&
                o["noteTexture"] is JsonValue v && v.TryGetValue<string>(out string? tex) && !string.IsNullOrWhiteSpace(tex))
                return Path.GetFileNameWithoutExtension(tex.Replace('\\', '/').Split('/').Last());
        }
        catch { }
        return null;
    }

    private static SkinOptions NmvOptionsFor(string? json)
    {
        var opts = SkinOptions.DefaultForNmv();
        var rgb = NightmareVisionNoteSkin.ReadArrowRgb(json);
        for (int lane = 0; lane < 4; lane++)
            opts.NoteColors[lane] = new[] { (int)rgb[lane, 0].R, rgb[lane, 0].G, rgb[lane, 0].B };
        return opts;
    }

    /// <summary>Overlays what skin.json sets (as written by the creator, or by hand) on <paramref name="o"/>.</summary>
    private static void ReadSkinOptions(string skinJsonPath, SkinOptions o)
    {
        JsonObject? root;
        try { root = JsonNode.Parse(File.ReadAllText(skinJsonPath)) as JsonObject; }
        catch { return; }
        if (root == null) return;

        float? Num(string key) => NumOf(root[key]);
        bool? Bool(string key) => root[key] is JsonValue v && v.TryGetValue<bool>(out bool b) ? b : null;

        if (Num("noteScale") is float ns && ns > 0.01f) o.NoteScale = ns;
        if (Num("receptorScale") is float rs && rs > 0.01f) o.ReceptorScale = rs;
        if (Num("noteAlpha") is float na) o.NoteAlpha = Math.Clamp(na, 0f, 1f);
        if (Num("strumAlpha") is float sa) o.StrumAlpha = Math.Clamp(sa, 0f, 1f);
        if (Num("holdAlpha") is float ha) o.HoldAlpha = Math.Clamp(ha, 0f, 1f);
        if (Bool("dropShadow") is bool ds) o.DropShadow = ds;
        if (Bool("colorizeByLane") is bool cl) o.ColorizeByLane = cl;
        if (Bool("antialiasing") is bool aa) o.Antialiasing = aa;
        if (Bool("useRGBShader") is bool rgbShader) o.UseRgbShader = rgbShader;
        float? fps = root["fps"] is JsonArray fa && fa.Count > 0 ? NumOf(fa[0]) : Num("fps");
        if (fps is float f && f >= 1f) o.AnimFps = Math.Clamp(f, 1f, 120f);

        if (root["noteColors"] is JsonArray nc)
            for (int lane = 0; lane < 4 && lane < nc.Count; lane++)
                if (RgbOf(nc[lane]) is int[] c) o.NoteColors[lane] = c;
        if (root["arrowRGB"] is JsonArray arrowRgb) // Psych: [main, white, dark] per lane; the creator edits main
            for (int lane = 0; lane < 4 && lane < arrowRgb.Count; lane++)
                if ((arrowRgb[lane] is JsonArray trio && trio.Count > 0 ? RgbOf(trio[0]) : null) is int[] c)
                    o.NoteColors[lane] = c;
        if (RgbOf(root["strumColor"]) is int[] sc) o.StrumColor = sc;
        if (RgbOf(root["tintNegative"]) is int[] tn) o.TintNegative = tn;
        if (RgbOf(root["tintPositive"]) is int[] tp) o.TintPositive = tp;
    }

    private static float? NumOf(JsonNode? n)
        => n is JsonValue v && v.TryGetValue<double>(out double d) && double.IsFinite(d) ? (float)d : null;

    /// <summary>"#RRGGBB" / "RRGGBB" / "0xAARRGGBB", [r, g, b] or an ARGB integer.</summary>
    private static int[]? RgbOf(JsonNode? n)
    {
        if (n is JsonArray a && a.Count >= 3 && NumOf(a[0]) is float r && NumOf(a[1]) is float g && NumOf(a[2]) is float b)
            return new[] { Math.Clamp((int)r, 0, 255), Math.Clamp((int)g, 0, 255), Math.Clamp((int)b, 0, 255) };
        if (n is not JsonValue v) return null;
        uint argb;
        if (v.TryGetValue<string>(out string? s) && s != null)
        {
            s = s.Trim();
            if (s.StartsWith("#")) s = s[1..];
            else if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
            if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out argb))
                return null;
        }
        else if (v.TryGetValue<double>(out double d) && double.IsFinite(d))
            argb = unchecked((uint)(long)d);
        else return null;
        return new[] { (int)(argb >> 16) & 0xFF, (int)(argb >> 8) & 0xFF, (int)argb & 0xFF };
    }
}
