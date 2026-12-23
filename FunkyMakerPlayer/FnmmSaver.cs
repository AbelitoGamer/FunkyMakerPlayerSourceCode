using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace FunkyMakerPlayer;

/// <summary>
/// Saves FnmmLevel back to .FNMM (ZIP) format.
/// Preserves ALL properties from original level — compatible with FnmmLoader and Funky Maker:
///  • JSON properties the model does not know come back from each model's <c>Extra</c> dictionary;
///  • numbers the editor did not change are written with the double precision they were loaded
///    with (the model stores float), using <see cref="FnmmLevel.SourceJson"/>.
/// </summary>
public static class FnmmSaver
{
    private static readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Saves an FnmmLevel to a .FNMM ZIP archive.
    /// Uses flat layout (files at root) for maximum compatibility.
    /// <paramref name="writeSprites"/> (fork, <see cref="FmlConverter"/>): writes sprites/ itself instead of
    /// the current per-sprite folders, and the path is used as given (.fml included).
    /// </summary>
    public static void Save(FnmmLevel level, string outputPath, Action<ZipArchive>? writeSprites = null)
    {
        try
        {
            bool ownSprites = writeSprites == null;
            if (ownSprites)
                level.EnsureSpriteStrips(); // .FML atlas sprites are written as current-format strips
            // FnmmSaver always writes a ZIP container. A .rar path is a legacy
            // read-only source for us, so redirect to a sibling .fnmm file to
            // keep the extension matching the actual format.
            if (ownSprites && string.Equals(Path.GetExtension(outputPath), ".rar", StringComparison.OrdinalIgnoreCase))
            {
                string fnmmPath = Path.ChangeExtension(outputPath, ".fnmm");
                Console.WriteLine($"[FnmmSaver] .rar is a read-only legacy container; saving ZIP content to {fnmmPath}");
                outputPath = fnmmPath;
            }
            // .fml levels hold atlas sprites (FmlSprites); this saver writes the current per-sprite
            // folders, which FMM calls .fmp, and the two formats never share a level.
            else if (ownSprites && string.Equals(Path.GetExtension(outputPath), ".fml", StringComparison.OrdinalIgnoreCase))
            {
                string fmpPath = Path.ChangeExtension(outputPath, ".fmp");
                Console.WriteLine($"[FnmmSaver] .fml sprites are not written by this saver; saving to {fmpPath}");
                outputPath = fmpPath;
            }

            Console.WriteLine($"[FnmmSaver] Saving level to: {outputPath}");

            // Create temp file, then replace atomically
            string tempPath = outputPath + ".tmp";
            try
            {
                using (var fs = File.Create(tempPath))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    // 1. meta.json (optional)
                    if (!string.IsNullOrEmpty(level.Meta.Name) ||
                        !string.IsNullOrEmpty(level.Meta.UUID) ||
                        !string.IsNullOrEmpty(level.Meta.Version) ||
                        level.Meta.Extra is { Count: > 0 } ||
                        level.SourceJson.ContainsKey("meta.json"))
                    {
                        WriteJsonEntry(zip, level, "meta.json", level.Meta);
                    }

                    // 2. data.json (required)
                    WriteJsonEntry(zip, level, "data.json", SerializeData(level.Data));

                    // 3. scene.json
                    WriteJsonEntry(zip, level, "scene.json", SerializeScene(level.Scene));

                    // 4. events.json
                    WriteJsonEntry(zip, level, "events.json", level.Events);

                    // 5. music.ogg
                    if (level.MusicData != null && level.MusicData.Length > 0)
                    {
                        WriteBinaryEntry(zip, "music.ogg", level.MusicData);
                    }

                    // 6. Loose root PNGs
                    foreach (var kvp in level.LooseImages)
                    {
                        string filename = kvp.Key + ".png";
                        WriteBinaryEntry(zip, filename, kvp.Value);
                    }

                    // 7. sprites/
                    writeSprites?.Invoke(zip);
                    foreach (var spriteKvp in ownSprites ? level.Sprites : new())
                    {
                        string spriteName = spriteKvp.Key;
                        var (def, frames) = spriteKvp.Value;

                        // sprites/SpriteName/sprite.json
                        WriteJsonEntry(zip, level, $"sprites/{spriteName}/sprite.json", def);

                        // sprites/SpriteName/0.png, 1.png, 2.png, ...
                        for (int i = 0; i < frames.Count; i++)
                        {
                            if (frames[i] != null && frames[i].Length > 0)
                            {
                                WriteBinaryEntry(zip, $"sprites/{spriteName}/{i}.png", frames[i]);
                            }
                        }
                    }
                }

                // Atomic replace — never delete outputPath before Move succeeds
                File.Move(tempPath, outputPath, overwrite: true);
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                throw;
            }

            Console.WriteLine($"[FnmmSaver] ✅ Saved successfully");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[FnmmSaver] ❌ Save failed: {ex.Message}");
            throw;
        }
    }

    // ── Custom serialization to preserve exact format ──────────────────────

    /// <summary>
    /// Serialize FnmmData with the "strumLines" key exactly as Funky Maker writes it.
    /// </summary>
    private static object SerializeData(FnmmData data)
    {
        var d = new Dictionary<string, object?>
        {
            ["bpm"] = data.Bpm,
            ["version"] = data.Version,
            ["npb"] = data.Npb,
            ["speed"] = data.Speed,
            // Must be camelCase: Funky Maker (GameMaker) reads data.strumLines case-sensitively and
            // crashes on load when it finds "strumlines". Our loader accepts either spelling.
            ["strumLines"] = data.Strumlines,
        };
        AddExtra(d, data.Extra);
        return d;
    }

    /// <summary>
    /// Serialize FnmmScene, handling both V2 (legacy) and V3 (nested) camera formats.
    /// </summary>
    private static object SerializeScene(FnmmScene scene)
    {
        // Serialize cameras with correct format (nested or legacy)
        var serializedCameras = new List<object>();
        foreach (var cam in scene.Cameras)
        {
            var camData = new Dictionary<string, object?>();
            if (cam.UsesNestedPositionFormat)
            {
                // V3 format: {position: {x, y}, scale}
                var pos = new Dictionary<string, object?> { ["x"] = cam.X, ["y"] = cam.Y };
                AddExtra(pos, cam.NestedPosition?.Extra);
                camData["position"] = pos;
            }
            else
            {
                // V2 format: {x, y, scale}
                camData["x"] = cam.X;
                camData["y"] = cam.Y;
            }
            camData["scale"] = cam.Scale;
            AddExtra(camData, cam.Extra);
            serializedCameras.Add(camData);
        }

        // Serialize objects with all properties preserved
        var serializedObjects = new List<object>();
        foreach (var obj in scene.Objects)
        {
            var objData = new Dictionary<string, object?>();

            // Add all properties, preserving both V2 and V3 formats
            objData["spr"] = obj.Spr;
            objData["visible"] = obj.Visible;
            objData["fixed"] = obj.Fixed;
            objData["strumLine"] = obj.StrumLine;
            objData["camera"] = obj.Camera;

            // V2 format properties
            if (obj.Transform == null)
            {
                objData["x"] = obj.X;
                objData["y"] = obj.Y;
                if (obj.Scale != null)
                {
                    objData["scale"] = obj.Scale;
                }
            }

            // V3 format properties
            if (obj.Transform != null)
            {
                objData["transform"] = obj.Transform;
            }
            if (obj.Color != null)
            {
                objData["color"] = obj.Color;
            }
            if (obj.Opacity != null)
            {
                objData["opacity"] = obj.Opacity;
            }

            // Optional animation
            if (obj.Anim != null)
            {
                objData["anim"] = obj.Anim;
            }

            // FMM "SOBRE EL HUD" / "INTERCAMBIAR IZQ/DER" (only when the level has them)
            if (obj.AboveHud != null) objData["aboveHUD"] = obj.AboveHud;
            if (obj.SwapPosesLR != null) objData["swap_poses_lr"] = obj.SwapPosesLR;

            AddExtra(objData, obj.Extra);
            serializedObjects.Add(objData);
        }

        var sceneData = new Dictionary<string, object?>
        {
            ["objects"] = serializedObjects,
            ["cameras"] = serializedCameras,
            ["icons"] = scene.Icons,
            ["landscape"] = scene.Landscape,
        };
        AddExtra(sceneData, scene.Extra);
        return sceneData;
    }

    /// <summary>Appends properties the model did not know (never overriding one written above).</summary>
    private static void AddExtra(Dictionary<string, object?> target, Dictionary<string, JsonElement>? extra)
    {
        if (extra == null) return;
        foreach (var (key, value) in extra)
            target.TryAdd(key, value);
    }

    // ── Number precision ────────────────────────────────────────────────────

    /// <summary>
    /// The model stores numbers as float, so 13.363636363636363 would be written back as 13.363636.
    /// For every number in <paramref name="fresh"/> whose float value equals a number the source
    /// file had under the same property name, write the source's double instead. Matching by
    /// (property name, float value) rather than by position keeps it working after the editor
    /// inserts or deletes notes/events; any double that rounds to the same float is the value the
    /// game actually uses, so an edited number is never replaced by a different one.
    /// </summary>
    private static void RestorePrecision(JsonNode fresh, string sourceJson)
    {
        JsonNode? source;
        try { source = JsonNode.Parse(sourceJson); }
        catch { return; }
        if (source == null) return;

        var originals = new Dictionary<(string key, float value), double>();
        CollectNumbers(source, "", originals);
        if (originals.Count > 0)
            ReplaceNumbers(fresh, source, "", originals);
    }

    /// <summary>
    /// The original double for a fresh number: the one at the same position in the source when it
    /// rounds to the same float (exact even when several originals share a float), else any source
    /// number under the same property name with that float (positions shift after edits).
    /// </summary>
    private static bool TryOriginal(double fresh, JsonNode? sameSpot, string key,
        Dictionary<(string, float), double> map, out double orig)
    {
        if (TryGetNumber(sameSpot, out orig) && (float)orig == (float)fresh)
            return true;
        return map.TryGetValue((key, (float)fresh), out orig);
    }

    private static bool TryGetNumber(JsonNode? node, out double value)
    {
        value = 0;
        return node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out value);
    }

    private static void CollectNumbers(JsonNode node, string key, Dictionary<(string, float), double> map)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var (k, child) in o)
                    if (child != null) CollectNumbers(child, k, map);
                break;
            case JsonArray a:
                foreach (var child in a)
                    if (child != null) CollectNumbers(child, key, map);
                break;
            default:
                if (TryGetNumber(node, out double d))
                    map.TryAdd((key, (float)d), d);
                break;
        }
    }

    /// <summary>Property lookup that falls back to any casing (source has "strumlines", we write "strumLines").</summary>
    private static JsonNode? FindProperty(JsonObject? obj, string key)
    {
        if (obj == null) return null;
        if (obj.TryGetPropertyValue(key, out var exact)) return exact;
        foreach (var (k, v) in obj)
            if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) return v;
        return null;
    }

    /// <param name="src">The node at the same position in the source file (null if none).</param>
    private static void ReplaceNumbers(JsonNode node, JsonNode? src, string key, Dictionary<(string, float), double> map)
    {
        switch (node)
        {
            case JsonObject o:
                var srcObj = src as JsonObject;
                foreach (var k in new List<string>(((IDictionary<string, JsonNode?>)o).Keys))
                {
                    var child = o[k];
                    JsonNode? srcChild = FindProperty(srcObj, k);
                    if (TryGetNumber(child, out double d))
                    {
                        if (TryOriginal(d, srcChild, k, map, out double orig) && orig != d)
                            o[k] = JsonValue.Create(orig);
                    }
                    else if (child != null) ReplaceNumbers(child, srcChild, k, map);
                }
                break;
            case JsonArray a:
                var srcArr = src as JsonArray;
                for (int i = 0; i < a.Count; i++)
                {
                    var child = a[i];
                    JsonNode? srcChild = srcArr != null && i < srcArr.Count ? srcArr[i] : null;
                    if (TryGetNumber(child, out double d))
                    {
                        if (TryOriginal(d, srcChild, key, map, out double orig) && orig != d)
                            a[i] = JsonValue.Create(orig);
                    }
                    else if (child != null) ReplaceNumbers(child, srcChild, key, map);
                }
                break;
        }
    }

    // ── ZIP helper methods ──────────────────────────────────────────────────

    private static void WriteJsonEntry(ZipArchive zip, FnmmLevel level, string entryName, object data)
    {
        string json = JsonSerializer.Serialize(data, _json);
        if (level.SourceJson.TryGetValue(entryName, out var source))
        {
            var node = JsonNode.Parse(json);
            if (node != null)
            {
                RestorePrecision(node, source);
                json = node.ToJsonString(_json);
            }
        }

        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        // No BOM: Funky Maker never writes one, so keep the JSON byte-compatible with its own files.
        using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        writer.Write(json);
    }

    private static void WriteBinaryEntry(ZipArchive zip, string entryName, byte[] data)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }
}
