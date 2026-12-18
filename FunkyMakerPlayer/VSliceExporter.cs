using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Text.Json.Serialization;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace FunkyMakerPlayer;

/// <summary>
/// Converts a loaded <see cref="FnmmLevel"/> (.fnmm / .fmp / .fml) into a
/// complete Friday Night Funkin' V-Slice (Polymod) mod .zip package.
/// </summary>
public static class VSliceExporter
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private static readonly string[] CharAnimNames =
    {
        "idle", "singLEFT", "singDOWN", "singUP", "singRIGHT"
    };

    private static readonly SixLabors.ImageSharp.Formats.Png.PngEncoder FastLosslessPngEncoder = new()
    {
        CompressionLevel = SixLabors.ImageSharp.Formats.Png.PngCompressionLevel.Level3,
        FilterMethod = SixLabors.ImageSharp.Formats.Png.PngFilterMethod.Sub,
        ColorType = SixLabors.ImageSharp.Formats.Png.PngColorType.RgbWithAlpha
    };

    private sealed class FmlPageCache : IDisposable
    {
        private readonly FmlSprites? _fml;
        private readonly int _maxCached;
        private readonly LinkedList<int> _lru = new();
        private readonly Dictionary<int, (Image<Rgba32>? Img, LinkedListNode<int> Node)> _map = new();

        public FmlPageCache(FmlSprites? fml, int maxCached = 4)
        {
            _fml = fml;
            _maxCached = Math.Max(1, maxCached);
        }

        public Image<Rgba32>? GetPage(int index)
        {
            if (_fml == null || index < 0) return null;
            if (_map.TryGetValue(index, out var entry))
            {
                _lru.Remove(entry.Node);
                _lru.AddFirst(entry.Node);
                return entry.Img;
            }
            var bytes = _fml.GetPageBytes(index);
            if (bytes == null) return null;
            Image<Rgba32>? img = null;
            try { img = SixLabors.ImageSharp.Image.Load<Rgba32>(bytes); } catch { }
            while (_lru.Count >= _maxCached && _lru.Last != null)
            {
                int evictIdx = _lru.Last.Value;
                _lru.RemoveLast();
                if (_map.Remove(evictIdx, out var evicted))
                    evicted.Img?.Dispose();
            }
            var node = _lru.AddFirst(index);
            _map[index] = (img, node);
            return img;
        }

        public void Dispose()
        {
            foreach (var entry in _map.Values)
                entry.Img?.Dispose();
            _map.Clear();
            _lru.Clear();
        }
    }

    private sealed class ExtractedFrame : IDisposable
    {
        public Image<Rgba32> Image { get; set; } = null!;
        public int TrimX { get; set; }
        public int TrimY { get; set; }
        public int OrigW { get; set; }
        public int OrigH { get; set; }
        public string? DedupKey { get; set; }

        public void Dispose() => Image?.Dispose();
    }

    private sealed class HudSpriteSpec
    {
        public string Name { get; set; } = "";
        public string AssetPath { get; set; } = "";
        public List<string> ExtraAssetPaths { get; set; } = new();
        public bool IsAnim { get; set; }
        public string StartAnim { get; set; } = "idle";
        public List<(string Name, string Prefix, int Fps, bool Looped)> Anims { get; set; } = new();
        public double X { get; set; }
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public bool FlipX { get; set; }
        public bool FlipY { get; set; }
        public bool IsPixel { get; set; }
        public double Alpha { get; set; } = 1.0;
        public bool Visible { get; set; } = true;
        public int ZIndex { get; set; }
        public int R { get; set; } = 255;
        public int G { get; set; } = 255;
        public int B { get; set; } = 255;
    }

    private sealed class PropResetSpec
    {
        public string Name { get; set; } = "";
        public string AssetPath { get; set; } = "";
        public List<string> ExtraAssetPaths { get; set; } = new();
        public bool IsAnim { get; set; }
        public string StartAnim { get; set; } = "idle";
        public List<(string Name, string Prefix, int Fps, bool Looped)> Anims { get; set; } = new();
        public double X { get; set; }
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public bool FlipX { get; set; }
        public bool FlipY { get; set; }
        public bool IsPixel { get; set; }
        public bool Visible { get; set; } = true;
        public double Alpha { get; set; } = 1.0;
        public int R { get; set; } = 255;
        public int G { get; set; } = 255;
        public int B { get; set; } = 255;
    }

    private sealed class MultiPagePropSpec
    {
        public string Name { get; set; } = "";
        public string AssetPath { get; set; } = "";
        public List<string> ExtraAssetPaths { get; set; } = new();
        public string StartAnim { get; set; } = "idle";
        public double X { get; set; }
        public double Y { get; set; }
        public double ScaleX { get; set; } = 1.0;
        public double ScaleY { get; set; } = 1.0;
        public List<(string Name, string Prefix, int Fps, bool Looped)> Anims { get; set; } = new();
    }

    private sealed class InitialTargetState
    {
        public string Kind { get; set; } = "";
        public string Name { get; set; } = "";
        public bool Visible { get; set; } = true;
        public double Alpha { get; set; } = 1.0;
        public int R { get; set; } = 255;
        public int G { get; set; } = 255;
        public int B { get; set; } = 255;
    }

    private sealed class ExtraCharSpec
    {
        public string Name { get; set; } = "";
        public string CharId { get; set; } = "";
        public double FeetX { get; set; }
        public double FeetY { get; set; }
        public int ZIndex { get; set; }
        public double ScrollX { get; set; } = 1.0;
        public double ScrollY { get; set; } = 1.0;
        public bool Visible { get; set; } = true;
        public double Alpha { get; set; } = 1.0;
        public int R { get; set; } = 255;
        public int G { get; set; } = 255;
        public int B { get; set; } = 255;
    }

    private sealed class SwapCharInfo
    {
        public string CharId { get; set; } = "";
        public float OrigW { get; set; }
        public float OrigH { get; set; }
        public float EffOX { get; set; }
        public float EffOY { get; set; }
        public float AvgScale { get; set; }
    }

    private sealed class SwapPropInfo
    {
        public string AssetPath { get; set; } = "";
        public List<string> ExtraAssetPaths { get; set; } = new();
        public bool IsAnim { get; set; }
        public int OrigW { get; set; }
        public int OrigH { get; set; }
        public float AnimScale { get; set; } = 1f;
        public float AnimOffX { get; set; }
        public float AnimOffY { get; set; }
        public float AtlasDownscale { get; set; } = 1f;
        public bool IsPixel { get; set; }
        public List<(string Name, string Prefix, int Fps, bool Looped)> Anims { get; set; } = new();
    }

    /// <summary>
    /// Builds a complete V-Slice mod .zip in memory (including all sprites, characters,
    /// props, loose images, icons, audio, chart, metadata, and camera events).
    /// </summary>
    public static byte[] ExportZip(FnmmLevel level, string? fallbackTitle = null, Action<float, string>? onProgress = null)
        => ExportZipCore(level, fallbackTitle, onProgress, null).GetAwaiter().GetResult();

    public static Task<byte[]> ExportZipAsync(FnmmLevel level, string? fallbackTitle = null, Func<float, string, Task>? onProgressAsync = null)
        => ExportZipCore(level, fallbackTitle, null, onProgressAsync);

    private static async Task<byte[]> ExportZipCore(
        FnmmLevel level,
        string? fallbackTitle,
        Action<float, string>? onProgress,
        Func<float, string, Task>? onProgressAsync)
    {
        if (level == null) throw new ArgumentNullException(nameof(level));

        async ValueTask Report(float pct, string msg)
        {
            onProgress?.Invoke(pct, msg);
            if (onProgressAsync != null) await onProgressAsync(pct, msg);
        }

        await Report(0.05f, "Preparando metadatos de V-Slice...");

        string songTitle = !string.IsNullOrWhiteSpace(level.LevelName)
            ? level.LevelName.Trim()
            : (!string.IsNullOrWhiteSpace(fallbackTitle) ? fallbackTitle.Trim() : "FMM Song");
        string slug = ToSlug(songTitle);

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            ZipRootPrefix.Add(zip, slug);
            WriteJson(zip, "_polymod_meta.json", new
            {
                title = songTitle,
                description = "Converted from Funky Maker Mobile (.fnmm/.fmp/.fml) by FunkyMakerPlayer.",
                author = "FunkyMakerPlayer",
                api_version = "0.8.0",
                mod_version = "1.0.0",
                license = "MIT"
            });

            // Lazy LRU cache (max 4 decoded 4096x4096 FML atlas pages in RAM at once) so huge levels
            // like the lions mouth (119 pages) export cleanly even on mobile/WASM without OOM!
            using var fmlPages = new FmlPageCache(level.Fml, maxCached: 4);
            if (level.Fml != null)
                await Report(0.12f, "Preparando lector de atlas .FML...");

            try
            {
                if (level.MusicData is { Length: > 0 })
                {
                    await Report(0.16f, "Empaquetando audio (Inst.ogg)...");
                    WriteBytes(zip, $"songs/{slug}/Inst.ogg", level.MusicData);
                }

                var exportedSprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var exportedIconIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var barIconIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var iconFpsMap = new Dictionary<string, (int IdleFps, int LoseFps)>(StringComparer.OrdinalIgnoreCase);
                var charSwaps = new Dictionary<(int ObjIdx, string SprName), SwapCharInfo>();
                var sprToCharInfo = new Dictionary<string, SwapCharInfo>(StringComparer.OrdinalIgnoreCase);

                // Exclude Fixed (HUD) objects from world-space bf/dad/gf slots; Fixed objects always live on camHUD!
                int playerObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 0 && o.Visible && !string.IsNullOrWhiteSpace(o.Spr));
                if (playerObjIdx < 0) playerObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 0 && !string.IsNullOrWhiteSpace(o.Spr));
                int oppObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 1 && o.Visible && !string.IsNullOrWhiteSpace(o.Spr));
                if (oppObjIdx < 0) oppObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 1 && !string.IsNullOrWhiteSpace(o.Spr));
                int gfObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 2 && o.Visible && !string.IsNullOrWhiteSpace(o.Spr));
                if (gfObjIdx < 0) gfObjIdx = level.Scene.Objects.FindIndex(o => !o.Fixed && (int)o.StrumLine == 2 && !string.IsNullOrWhiteSpace(o.Spr));

                var playerObj = playerObjIdx >= 0 ? level.Scene.Objects[playerObjIdx] : null;
                var oppObj = oppObjIdx >= 0 ? level.Scene.Objects[oppObjIdx] : null;
                var gfObj = gfObjIdx >= 0 ? level.Scene.Objects[gfObjIdx] : null;

                var usedCharIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string MakeUniqueCharId(string? sprName, string fallbackRole)
                {
                    string baseId = $"{slug}-{ToSlug(string.IsNullOrWhiteSpace(sprName) ? fallbackRole : sprName)}";
                    string id = baseId;
                    int n = 2;
                    while (!usedCharIds.Add(id)) id = $"{baseId}-{n++}";
                    return id;
                }

                string playerCharId = playerObj != null ? MakeUniqueCharId(playerObj.Spr, "player") : "bf";
                string oppCharId = oppObj != null ? MakeUniqueCharId(oppObj.Spr, "opponent") : "dad";
                string gfCharId = gfObj != null ? MakeUniqueCharId(gfObj.Spr, "gf") : "";
                string initIconP1Id = playerObj != null ? playerCharId : $"{slug}-ic-init-p1";
                string initIconP2Id = oppObj != null ? oppCharId : $"{slug}-ic-init-p2";

                float bpm = level.Data.EffectiveBpm > 0 ? level.Data.EffectiveBpm : 120f;
                const float WorldToVSlice = 1280f / 1920f; // FMM 1920x1080 -> V-Slice 1280x720

                (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) bfMetrics = default, dadMetrics = default, gfMetrics = default;
                if (playerObj != null)
                {
                    await Report(0.24f, $"Exportando personaje jugador ({playerObj.Spr})...");
                    bfMetrics = ExportCharacter(zip, level, fmlPages, playerObj.Spr, playerObj.GetScale(), playerCharId, isPlayer: true, bpm, level.Scene.Icons.ElementAtOrDefault(1), WorldToVSlice, iconFpsMap, healthIconIdOverride: null, exportHealthIcon: true);
                    exportedIconIds.Add(initIconP1Id);
                    exportedSprites.Add(playerObj.Spr);
                    var info = new SwapCharInfo { CharId = playerCharId, OrigW = bfMetrics.OrigW, OrigH = bfMetrics.OrigH, EffOX = bfMetrics.EffOX, EffOY = bfMetrics.EffOY, AvgScale = bfMetrics.AvgScale };
                    charSwaps[(playerObjIdx, playerObj.Spr)] = info;
                    sprToCharInfo[playerObj.Spr] = info;
                }
                else
                {
                    ExportHealthIcon(zip, level, fmlPages, level.Scene.Icons.ElementAtOrDefault(1) ?? "", initIconP1Id, bpm, iconFpsMap);
                    exportedIconIds.Add(initIconP1Id);
                }
                if (oppObj != null)
                {
                    await Report(0.34f, $"Exportando oponente ({oppObj.Spr})...");
                    dadMetrics = ExportCharacter(zip, level, fmlPages, oppObj.Spr, oppObj.GetScale(), oppCharId, isPlayer: false, bpm, level.Scene.Icons.ElementAtOrDefault(0), WorldToVSlice, iconFpsMap, healthIconIdOverride: null, exportHealthIcon: true);
                    exportedIconIds.Add(initIconP2Id);
                    exportedSprites.Add(oppObj.Spr);
                    var info = new SwapCharInfo { CharId = oppCharId, OrigW = dadMetrics.OrigW, OrigH = dadMetrics.OrigH, EffOX = dadMetrics.EffOX, EffOY = dadMetrics.EffOY, AvgScale = dadMetrics.AvgScale };
                    charSwaps[(oppObjIdx, oppObj.Spr)] = info;
                    sprToCharInfo[oppObj.Spr] = info;
                }
                else
                {
                    ExportHealthIcon(zip, level, fmlPages, level.Scene.Icons.ElementAtOrDefault(0) ?? "", initIconP2Id, bpm, iconFpsMap);
                    exportedIconIds.Add(initIconP2Id);
                }
                if (gfObj != null)
                {
                    await Report(0.42f, $"Exportando GF ({gfObj.Spr})...");
                    gfMetrics = ExportCharacter(zip, level, fmlPages, gfObj.Spr, gfObj.GetScale(), gfCharId, isPlayer: false, bpm, null, WorldToVSlice, iconFpsMap, healthIconIdOverride: initIconP2Id, exportHealthIcon: false);
                    exportedSprites.Add(gfObj.Spr);
                    var info = new SwapCharInfo { CharId = gfCharId, OrigW = gfMetrics.OrigW, OrigH = gfMetrics.OrigH, EffOX = gfMetrics.EffOX, EffOY = gfMetrics.EffOY, AvgScale = gfMetrics.AvgScale };
                    charSwaps[(gfObjIdx, gfObj.Spr)] = info;
                    sprToCharInfo[gfObj.Spr] = info;
                }

                foreach (var ic in level.Scene.Icons)
                    if (!string.IsNullOrWhiteSpace(ic)) exportedSprites.Add(ic);

                // Export any extra icons referenced by BarIconChange events (including ActionPacks & empty/invisible icons)
                // and collect EVERY (objIdx, sprite) referenced by ObjectSpriteSet
                var swapCharRequests = new List<(int ObjIdx, string SprName, Vec2 Scale, bool IsBfSlot, bool IsPlayerSide)>();
                var swapCharReqSeen = new HashSet<(int, string)>();
                var swapPropSprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var singingSwapPropSprites = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in EnumerateAllActions(level))
                {
                    if (a.Type == "BarIconChange")
                    {
                        if (string.IsNullOrWhiteSpace(a.Props.Sprite))
                        {
                            if (!barIconIds.ContainsKey(""))
                            {
                                string baseIcId = $"{slug}-ic-empty";
                                string icId = baseIcId;
                                int icN = 2;
                                while (!exportedIconIds.Add(icId)) icId = $"{baseIcId}-{icN++}";
                                barIconIds[""] = icId;
                                WriteTransparentHealthIcon(zip, icId);
                            }
                        }
                        else
                        {
                            string iconKey = a.Props.Sprite.ToLowerInvariant();
                            if (!barIconIds.ContainsKey(iconKey))
                            {
                                string baseIcId = $"{slug}-ic-{ToSlug(a.Props.Sprite)}";
                                string icId = baseIcId;
                                int icN = 2;
                                while (!exportedIconIds.Add(icId)) icId = $"{baseIcId}-{icN++}";
                                barIconIds[iconKey] = icId;
                                ExportHealthIcon(zip, level, fmlPages, a.Props.Sprite, icId, bpm, iconFpsMap);
                            }
                            exportedSprites.Add(a.Props.Sprite);
                        }
                    }
                    else if (a.Type == "ObjectSpriteSet" && !string.IsNullOrWhiteSpace(a.Props.Sprite))
                    {
                        int oi = (int)(a.Props.Object ?? -1f);
                        if (oi >= 0 && oi < level.Scene.Objects.Count)
                        {
                            var scObj = level.Scene.Objects[oi];
                            bool isCharObj = oi == playerObjIdx || oi == oppObjIdx || oi == gfObjIdx ||
                                ((int)scObj.StrumLine >= 0 && !scObj.Fixed && level.Sprites.TryGetValue(scObj.Spr, out var initSp) && initSp.Def.Data.Count >= 4);
                            if (isCharObj)
                            {
                                string keySpr = a.Props.Sprite;
                                if (swapCharReqSeen.Add((oi, keySpr.ToLowerInvariant())))
                                    swapCharRequests.Add((oi, keySpr, scObj.GetScale(), oi == playerObjIdx, oi == playerObjIdx || (int)scObj.StrumLine == 0));
                            }
                            else
                            {
                                swapPropSprites.Add(a.Props.Sprite);
                                if (!string.IsNullOrWhiteSpace(scObj.Spr)) swapPropSprites.Add(scObj.Spr);
                                if ((int)scObj.StrumLine >= 0)
                                {
                                    singingSwapPropSprites.Add(a.Props.Sprite);
                                    if (!string.IsNullOrWhiteSpace(scObj.Spr)) singingSwapPropSprites.Add(scObj.Spr);
                                }
                            }
                        }
                    }
                }

                await Report(0.52f, "Exportando escenario y props...");
                var objTargets = new Dictionary<int, (string Kind, string Name, float OrigW, float OrigH, float EffOX, float EffOY, float AnimScale, float AtlasDownscale)>();
                if (playerObjIdx >= 0) objTargets[playerObjIdx] = ("bf", "boyfriend", bfMetrics.OrigW, bfMetrics.OrigH, bfMetrics.EffOX, bfMetrics.EffOY, 1f, 1f);
                if (oppObjIdx >= 0) objTargets[oppObjIdx] = ("dad", "dad", dadMetrics.OrigW, dadMetrics.OrigH, dadMetrics.EffOX, dadMetrics.EffOY, 1f, 1f);
                if (gfObjIdx >= 0) objTargets[gfObjIdx] = ("gf", "gf", gfMetrics.OrigW, gfMetrics.OrigH, gfMetrics.EffOX, gfMetrics.EffOY, 1f, 1f);
                var initialStates = new List<InitialTargetState>();
                var singingProps = new List<string>();
                var hudSprites = new List<HudSpriteSpec>();
                var multiPageProps = new List<MultiPagePropSpec>();
                var propResets = new List<PropResetSpec>();
                var extraChars = new List<ExtraCharSpec>();
                var sharedPropCache = new Dictionary<(string SprLower, bool IsSinger), SwapPropInfo>();

                static void TryAddCharInitialState(List<InitialTargetState> states, string kind, SceneObject? obj)
                {
                    if (obj == null) return;
                    int r = Math.Clamp((int)Math.Round(obj.Color?.R ?? 255f), 0, 255);
                    int g = Math.Clamp((int)Math.Round(obj.Color?.G ?? 255f), 0, 255);
                    int b = Math.Clamp((int)Math.Round(obj.Color?.B ?? 255f), 0, 255);
                    double alpha = Math.Round(obj.Opacity ?? 1f, 3);
                    states.Add(new InitialTargetState { Kind = kind, Name = kind, Visible = obj.Visible, Alpha = alpha, R = r, G = g, B = b });
                }
                TryAddCharInitialState(initialStates, "bf", playerObj);
                TryAddCharInitialState(initialStates, "dad", oppObj);
                TryAddCharInitialState(initialStates, "gf", gfObj);
                if (playerObj == null)
                    initialStates.Add(new InitialTargetState { Kind = "bf", Name = "bf", Visible = false, Alpha = 0.0, R = 255, G = 255, B = 255 });
                if (oppObj == null)
                    initialStates.Add(new InitialTargetState { Kind = "dad", Name = "dad", Visible = false, Alpha = 0.0, R = 255, G = 255, B = 255 });

                var (bfFeetInit, dadFeetInit, gfFeetInit) = ExportStage(zip, level, fmlPages, slug, songTitle, playerObj, oppObj, gfObj, playerObjIdx, oppObjIdx, gfObjIdx, bfMetrics, dadMetrics, gfMetrics, bpm, WorldToVSlice, initIconP1Id, initIconP2Id, exportedSprites, objTargets, initialStates, singingProps, hudSprites, multiPageProps, propResets, extraChars, usedCharIds, charSwaps, sprToCharInfo, sharedPropCache);

                // Explicitly export EVERY (objIdx, sprName) character swap requested by ObjectSpriteSet
                // (even if sprName was already used by another object or has < 4 animations!)
                for (int si = 0; si < swapCharRequests.Count; si++)
                {
                    var req = swapCharRequests[si];
                    if (charSwaps.ContainsKey((req.ObjIdx, req.SprName))) continue;
                    string swapId = MakeUniqueCharId(req.SprName, $"swap{si}");
                    string slotIconId = req.IsPlayerSide ? initIconP1Id : initIconP2Id;
                    var m = ExportCharacter(zip, level, fmlPages, req.SprName, req.Scale, swapId, isPlayer: req.IsBfSlot, bpm, null, WorldToVSlice, healthIconIdOverride: slotIconId, exportHealthIcon: false);
                    if (m.OrigW > 0f)
                    {
                        var info = new SwapCharInfo { CharId = swapId, OrigW = m.OrigW, OrigH = m.OrigH, EffOX = m.EffOX, EffOY = m.EffOY, AvgScale = m.AvgScale };
                        charSwaps[(req.ObjIdx, req.SprName)] = info;
                        if (!sprToCharInfo.ContainsKey(req.SprName)) sprToCharInfo[req.SprName] = info;
                        exportedSprites.Add(req.SprName);
                    }
                }

                // Explicitly export EVERY prop/HUD swap requested by ObjectSpriteSet (reusing sharedPropCache!)
                var swapPropAssets = new Dictionary<string, SwapPropInfo>(StringComparer.OrdinalIgnoreCase);
                foreach (var spName in swapPropSprites)
                {
                    bool isSinger = singingSwapPropSprites.Contains(spName);
                    var res = ExportSharedPropAsset(zip, level, fmlPages, slug, spName, bpm, isSinger, sharedPropCache);
                    if (res != null) swapPropAssets[spName] = res;
                    exportedSprites.Add(spName);
                }

                // Export ALL remaining unreferenced sprites in level.Sprites
                var remaining = level.Sprites.Keys.Where(k => !exportedSprites.Contains(k)).ToList();
                for (int ri = 0; ri < remaining.Count; ri++)
                {
                    string sprName = remaining[ri];
                    float pct = 0.62f + 0.22f * ((float)(ri + 1) / Math.Max(1, remaining.Count));
                    await Report(pct, $"Exportando sprite extra ({ri + 1}/{remaining.Count}): {sprName}");

                    if (level.Sprites.TryGetValue(sprName, out var pair) && pair.Def.Data.Count >= 4)
                    {
                        string extraCharId = MakeUniqueCharId(sprName, $"char{ri}");
                        var m = ExportCharacter(zip, level, fmlPages, sprName, oppObj?.GetScale() ?? new Vec2 { X = 1f, Y = 1f }, extraCharId, isPlayer: false, bpm, null, WorldToVSlice, healthIconIdOverride: initIconP2Id, exportHealthIcon: false);
                        if (m.OrigW > 0f)
                            sprToCharInfo[sprName] = new SwapCharInfo { CharId = extraCharId, OrigW = m.OrigW, OrigH = m.OrigH, EffOX = m.EffOX, EffOY = m.EffOY, AvgScale = m.AvgScale };
                    }
                    else
                    {
                        var res = ExportSharedPropAsset(zip, level, fmlPages, slug, sprName, bpm, isSingingProp: false, sharedPropCache);
                        if (res != null) swapPropAssets[sprName] = res;
                    }
                    exportedSprites.Add(sprName);
                }

                // Export all loose PNGs (deduplicated by slug)
                var exportedLooseSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in level.LooseImages)
                {
                    if (kv.Value is { Length: > 0 })
                    {
                        string lSlug = ToSlug(kv.Key);
                        if (exportedLooseSlugs.Add(lSlug))
                            WriteBytes(zip, $"images/stages/{slug}/loose/{lSlug}.png", kv.Value);
                    }
                }
                if (level.BackgroundImage is { Length: > 0 })
                    WriteBytes(zip, $"images/stages/{slug}/background.png", level.BackgroundImage);

                await Report(0.88f, "Generando level.json, metadata.json y chart.json...");

                // Required by V-Slice Freeplay: register the song inside data/levels/<slug>.json
                WriteJson(zip, $"data/levels/{slug}.json", new
                {
                    version = "1.0.0",
                    name = songTitle,
                    titleAsset = "storymenu/titles/week1",
                    visible = false,
                    background = "#161522",
                    props = Array.Empty<object>(),
                    songs = new[] { slug }
                });

                // Compute smart Freeplay previewStart and NPS-based difficulty rating from chart notes
                int previewStartMs = 0;
                double firstNoteSec = double.MaxValue;
                double lastNoteSec = 0.0;
                int playerNoteCount = 0;
                for (int sli = 0; sli < level.Data.Strumlines.Count; sli++)
                    foreach (var laneNotes in level.Data.Strumlines[sli])
                        foreach (var fn in laneNotes)
                        {
                            double sec = level.Data.ToSeconds(fn.Start);
                            if (sec >= 0 && sec < firstNoteSec) firstNoteSec = sec;
                            if (sec > lastNoteSec) lastNoteSec = sec;
                            if (sli == 0) playerNoteCount++;
                        }
                if (firstNoteSec < double.MaxValue && firstNoteSec > 1.0)
                    previewStartMs = (int)Math.Round(Math.Max(0.0, firstNoteSec - 0.5) * 1000.0);
                double songSpanSec = firstNoteSec < double.MaxValue ? Math.Max(10.0, lastNoteSec - firstNoteSec) : 60.0;
                double nps = playerNoteCount / songSpanSec;
                int hardRating = Math.Clamp((int)Math.Round(nps * 1.4), 1, 15);
                int normalRating = Math.Max(1, hardRating - 1);
                int easyRating = Math.Max(1, hardRating - 2);

                WriteJson(zip, $"data/songs/{slug}/{slug}-metadata.json", new
                {
                    version = "2.2.4",
                    songName = songTitle,
                    artist = "Funky Maker: Mobile!",
                    charter = "FunkyMakerPlayer",
                    generatedBy = "Friday Night Funkin' - v0.8.0",
                    timeFormat = "ms",
                    previewStart = previewStartMs,
                    previewEnd = previewStartMs + 15000,
                    offsets = new
                    {
                        instrumental = 0,
                        altInstrumentals = new Dictionary<string, int>(),
                        vocals = new Dictionary<string, int>(),
                        altVocals = new Dictionary<string, int>()
                    },
                    playData = new
                    {
                        difficulties = new[] { "easy", "normal", "hard" },
                        songVariations = Array.Empty<string>(),
                        characters = new
                        {
                            player = playerCharId,
                            girlfriend = gfCharId,
                            opponent = oppCharId,
                            instrumental = "",
                            altInstrumentals = Array.Empty<string>(),
                            opponentVocals = Array.Empty<string>(),
                            playerVocals = Array.Empty<string>()
                        },
                        stage = slug,
                        noteStyle = "funkin",
                        album = "volume1",
                        ratings = new Dictionary<string, int>
                        {
                            ["easy"] = easyRating,
                            ["normal"] = normalRating,
                            ["hard"] = hardRating
                        }
                    },
                    timeChanges = new[]
                    {
                        new
                        {
                            t = 0.0,
                            b = 0.0,
                            bpm = Math.Round(bpm, 3),
                            n = 4,
                            d = 4,
                            bt = new[] { 4, 4, 4, 4 }
                        }
                    }
                });

                var chartNotes = new List<Dictionary<string, object>>();
                var seenNotes = new Dictionary<(long TimeMs, int Dir), Dictionary<string, object>>();
                var extraSingEvents = new List<(double TimeMs, object EventObj)>();
                var data = level.Data;
                double stepMs = (15.0 / Math.Max(1.0, bpm)) * 1000.0;
                double minHoldMs = Math.Min(35.0, stepMs * 0.25);

                // Map extra singers:
                // - Secondary sl == 0 objects (HUD facecams like mark/gun, extraChars, or props) sing via onNoteHit
                // - Secondary sl >= 1 objects (including sl >= 2, extraChars, HUD, props) sing via extraSingEvents
                var playerSingers = new List<(string Kind, string Name)>();
                var strumTargets = new Dictionary<int, List<(string Kind, string Name)>>();
                for (int oi = 0; oi < level.Scene.Objects.Count; oi++)
                {
                    if (oi == playerObjIdx || oi == oppObjIdx || oi == gfObjIdx) continue;
                    int sl = (int)level.Scene.Objects[oi].StrumLine;
                    if (sl < 0 || !objTargets.TryGetValue(oi, out var tgt)) continue;
                    if (sl == 0)
                    {
                        playerSingers.Add((tgt.Kind, tgt.Name));
                    }
                    else
                    {
                        if (!strumTargets.TryGetValue(sl, out var list))
                        {
                            list = new List<(string Kind, string Name)>();
                            strumTargets[sl] = list;
                        }
                        list.Add((tgt.Kind, tgt.Name));
                    }
                }

                // Psych-style multi-strumline merge:
                // sl == 0 -> Player strumline (lanes 0..3)
                // sl >= 1 -> Opponent strumline (lanes 4..7), deduplicated, while sl >= 2 characters sing their own notes
                var usedNotePacks = new HashSet<int>();
                var usedNoteKinds = new Dictionary<string, (bool IsNeg, bool IsPos, bool IsAvoid)>(StringComparer.Ordinal);
                var oppPressPacks = new List<(double TimeMs, int PackIdx)>();
                var seenOppPacks = new HashSet<(long TimeMs, int PackIdx)>();
                var autoCamNotes = new List<(double TimeMs, int StrumLine)>();
                for (int sl = 0; sl < data.Strumlines.Count; sl++)
                {
                    int baseLane = sl == 0 ? 0 : 4;
                    var slLanes = data.Strumlines[sl];
                    for (int lane = 0; lane < Math.Min(4, slLanes.Count); lane++)
                    {
                        foreach (var n in slLanes[lane])
                        {
                            double tMs = Math.Max(0, Math.Round(data.ToSeconds(n.Start) * 1000.0, 2));
                            double lMs = Math.Max(0, Math.Round(data.ToSeconds(n.Duration) * 1000.0, 2));
                            if (lMs > 0.0 && lMs < minHoldMs) lMs = 0.0;
                            int dir = baseLane + lane;
                            if (sl == 0 || sl == 1) autoCamNotes.Add((tMs, sl));

                            int onPress = n.Props != null ? (int)Math.Round(n.Props.OnPressEvent) : -1;
                            int onMiss = n.Props != null ? (int)Math.Round(n.Props.OnMissEvent) : -1;
                            bool isNeg = n.Props?.IsNegative ?? false;
                            bool isPos = n.Props != null && MathF.Abs(n.Props.Skin - 2f) < 0.01f;
                            bool isAvoid = ShouldAvoidNote(level.Events, n.Props);
                            if (onPress < 0 || onPress >= level.Events.ActionPacks.Count) onPress = -1;
                            if (onMiss < 0 || onMiss >= level.Events.ActionPacks.Count) onMiss = -1;

                            string noteKind = "";
                            if (sl == 0)
                            {
                                // Player notes: fire onPressEvent on hit & onMissEvent on miss via namespaced noteData.kind
                                if (onPress >= 0) usedNotePacks.Add(onPress);
                                if (onMiss >= 0) usedNotePacks.Add(onMiss);
                                if (onPress >= 0 || onMiss >= 0 || isNeg || isPos || isAvoid)
                                {
                                    var kParts = new List<string> { "fmm", slug };
                                    if (onPress >= 0) kParts.Add($"p{onPress}");
                                    if (onMiss >= 0) kParts.Add($"m{onMiss}");
                                    if (isNeg) kParts.Add("neg");
                                    if (isPos) kParts.Add("pos");
                                    if (isAvoid) kParts.Add("avoid");
                                    noteKind = string.Join("_", kParts);
                                    if (!usedNoteKinds.ContainsKey(noteKind))
                                        usedNoteKinds[noteKind] = (isNeg, isPos, isAvoid);
                                }
                            }
                            else if (onPress >= 0)
                            {
                                // Opponent / extra-strumline notes: CPU always hits at tMs, so emit directly as native timed chart events!
                                // This guarantees 100% execution even when sl>=2 notes overlap sl==1 at the same (tMs, dir).
                                if (seenOppPacks.Add(((long)Math.Round(tMs), onPress)))
                                    oppPressPacks.Add((tMs, onPress));
                            }

                            var noteKey = ((long)Math.Round(tMs), dir);
                            if (!seenNotes.TryGetValue(noteKey, out var existingNote))
                            {
                                var noteDict = new Dictionary<string, object>
                                {
                                    ["t"] = tMs,
                                    ["d"] = dir,
                                    ["l"] = lMs,
                                    ["p"] = Array.Empty<object>()
                                };
                                if (!string.IsNullOrEmpty(noteKind)) noteDict["k"] = noteKind;
                                seenNotes[noteKey] = noteDict;
                                chartNotes.Add(noteDict);
                            }
                            else if (lMs > (double)existingNote["l"])
                            {
                                existingNote["l"] = lMs;
                            }
                            if (strumTargets.TryGetValue(sl, out var singers))
                            {
                                double holdDurSec = lMs > 0.0 ? Math.Round(lMs / 1000.0, 3) : 0.0;
                                foreach (var (sKind, sName) in singers)
                                {
                                    string animName = (sKind == "prop" || sKind == "hud") ? $"anim_{lane + 1}" : CharAnimNames[lane + 1];
                                    extraSingEvents.Add((tMs, new
                                    {
                                        t = tMs,
                                        e = "FmmEvent",
                                        v = new { kind = "sing", tKind = sKind, tName = sName, anim = animName, holdDur = holdDurSec }
                                    }));
                                }
                            }
                        }
                    }
                }
                chartNotes.Sort((a, b) =>
                {
                    int cmp = ((double)a["t"]).CompareTo((double)b["t"]);
                    return cmp != 0 ? cmp : ((int)a["d"]).CompareTo((int)b["d"]);
                });
                // Clamp overlapping hold notes on the same lane so V-Slice never spawns overlapping SustainTrails
                var lastNotePerDir = new Dictionary<int, Dictionary<string, object>>();
                foreach (var curNote in chartNotes)
                {
                    int d = (int)curNote["d"];
                    double curT = (double)curNote["t"];
                    if (lastNotePerDir.TryGetValue(d, out var prevNote))
                    {
                        double prevT = (double)prevNote["t"];
                        double prevL = (double)prevNote["l"];
                        if (prevL > 0.0 && prevT + prevL > curT - 30.0)
                        {
                            double clamped = Math.Max(0.0, Math.Round(curT - prevT - 30.0, 2));
                            prevNote["l"] = clamped < 35.0 ? 0.0 : clamped;
                        }
                    }
                    lastNotePerDir[d] = curNote;
                }

                var chartEvents = new List<object>();
                var curObjTransform = new Dictionary<int, (Vec2 Pos, Vec2 Scale)>();
                var curObjSprite = new Dictionary<int, string>();
                for (int oi = 0; oi < level.Scene.Objects.Count; oi++)
                {
                    curObjTransform[oi] = (level.Scene.Objects[oi].GetPosition(), level.Scene.Objects[oi].GetScale());
                    curObjSprite[oi] = level.Scene.Objects[oi].Spr ?? "";
                }

                int defaultCamIdx = level.Scene.Cameras.Count >= 2 ? 1 : 0;
                float lastCamScale = level.Scene.Cameras.Count > 0
                    ? GetEffectiveCamScale(level.Scene.Cameras[defaultCamIdx])
                    : 1f;
                var camModeRanges = new List<(double TimeMs, bool IsAuto)>();
                bool hasManualCameraEvent = false;
                foreach (var ev in level.Events.Events.OrderBy(e => e.Time))
                {
                    double tMs = Math.Max(0, Math.Round(data.ToSeconds(ev.Time) * 1000.0, 2));
                    bool hasExplicitZoom = ev.Actions.Any(a => a.Type == "CameraZoom");
                    foreach (var act in ev.Actions)
                    {
                        if (act.Type == "CameraSet")
                        {
                            bool isAuto = string.Equals(act.Props.Mode, "auto", StringComparison.OrdinalIgnoreCase);
                            camModeRanges.Add((tMs, isAuto));
                            if (!isAuto) hasManualCameraEvent = true;
                        }
                        EmitVSliceAction(level, slug, chartEvents, objTargets, charSwaps, sprToCharInfo, swapPropAssets, barIconIds, curObjTransform, curObjSprite, playerObj, oppObj, bpm, WorldToVSlice, tMs, act, 0, ref lastCamScale, skipCameraSetZoom: hasExplicitZoom);
                    }
                }

                // Emit opponent / extra-strumline note onPressEvent ActionPacks as native timed chart events
                if (oppPressPacks.Count > 0)
                {
                    oppPressPacks.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                    var oppTransform = new Dictionary<int, (Vec2 Pos, Vec2 Scale)>(curObjTransform);
                    var oppSprite = new Dictionary<int, string>(curObjSprite);
                    float oppCamScale = lastCamScale;
                    foreach (var (packT, packIdx) in oppPressPacks)
                    {
                        var packActs = level.Events.ActionPacks[packIdx].Actions;
                        bool packHasZoom = packActs.Any(a => a.Type == "CameraZoom");
                        foreach (var act in packActs)
                            EmitVSliceAction(level, slug, chartEvents, objTargets, charSwaps, sprToCharInfo, swapPropAssets, barIconIds, oppTransform, oppSprite, playerObj, oppObj, bpm, WorldToVSlice, packT, act, 0, ref oppCamScale, skipCameraSetZoom: packHasZoom);
                    }
                }

                // Also check ActionPacks for manual CameraSet (e.g. arrow cameras on onPressEvent)
                // so auto-camera doesn't fight with note-triggered camera events!
                if (!hasManualCameraEvent)
                {
                    foreach (var a in EnumerateAllActions(level))
                    {
                        if (a.Type == "CameraSet" && !string.Equals(a.Props.Mode, "auto", StringComparison.OrdinalIgnoreCase))
                        {
                            hasManualCameraEvent = true;
                            break;
                        }
                    }
                }

                // Auto-camera generation for levels without CameraSet events (or during mode="auto" segments)
                var autoCamEvents = new List<(double TimeMs, object EventObj)>();
                if (level.Scene.Cameras.Count >= 2 && (!hasManualCameraEvent || camModeRanges.Any(r => r.IsAuto)))
                {
                    autoCamNotes.Sort((a, b) => a.TimeMs.CompareTo(b.TimeMs));
                    int lastAutoSl = -1;
                    double lastSwitchMs = -9999.0;
                    int rangeIdx = 0;
                    bool isAutoNow = true;
                    float lastAutoCamScale = lastCamScale;
                    foreach (var (noteT, noteSl) in autoCamNotes)
                    {
                        while (rangeIdx < camModeRanges.Count && camModeRanges[rangeIdx].TimeMs <= noteT)
                        {
                            isAutoNow = camModeRanges[rangeIdx].IsAuto;
                            rangeIdx++;
                        }
                        if (!isAutoNow) { lastAutoSl = -1; continue; }
                        if (noteSl == lastAutoSl) { lastSwitchMs = noteT; continue; }
                        if (lastAutoSl >= 0 && (noteT - lastSwitchMs) < 350.0) continue;

                        lastAutoSl = noteSl;
                        lastSwitchMs = noteT;
                        int assignedCam = noteSl == 0 ? (playerObj?.Camera ?? -1) : (oppObj?.Camera ?? -1);
                        int targetCamIdx = (assignedCam >= 0 && assignedCam < level.Scene.Cameras.Count)
                            ? assignedCam
                            : (noteSl == 0 ? 1 : 0);
                        if (targetCamIdx >= level.Scene.Cameras.Count) targetCamIdx = 0;
                        var cam = level.Scene.Cameras[targetCamIdx];
                        autoCamEvents.Add((noteT, new
                        {
                            t = noteT,
                            e = "FocusCamera",
                            v = new
                            {
                                @char = -1,
                                x = Math.Round(cam.X * WorldToVSlice, 1),
                                y = Math.Round(cam.Y * WorldToVSlice, 1),
                                duration = 4,
                                ease = "CLASSIC"
                            }
                        }));
                        float effScale = GetEffectiveCamScale(cam);
                        if (MathF.Abs(effScale - lastAutoCamScale) > 0.01f)
                        {
                            lastAutoCamScale = effScale;
                            autoCamEvents.Add((noteT, new
                            {
                                t = noteT,
                                e = "ZoomCamera",
                                v = new
                                {
                                    zoom = Math.Round(Math.Clamp(1.0 / effScale, 0.2, 6.0), 3),
                                    duration = 4,
                                    mode = "direct",
                                    ease = "expo",
                                    easeDir = "Out"
                                }
                            }));
                        }
                    }
                }
                else if (level.Scene.Cameras.Count == 1 && !hasManualCameraEvent)
                {
                    var cam0 = level.Scene.Cameras[0];
                    autoCamEvents.Add((0.0, new
                    {
                        t = 0.0,
                        e = "FocusCamera",
                        v = new
                        {
                            @char = -1,
                            x = Math.Round(cam0.X * WorldToVSlice, 1),
                            y = Math.Round(cam0.Y * WorldToVSlice, 1),
                            duration = 4,
                            ease = "INSTANT"
                        }
                    }));
                }

                if (extraSingEvents.Count > 0 || autoCamEvents.Count > 0 || oppPressPacks.Count > 0)
                {
                    var merged = new List<(double T, object Ev)>();
                    foreach (var ce in chartEvents)
                    {
                        var tProp = ce.GetType().GetProperty("t");
                        double tVal = tProp != null ? Convert.ToDouble(tProp.GetValue(ce)) : 0.0;
                        merged.Add((tVal, ce));
                    }
                    merged.AddRange(extraSingEvents);
                    merged.AddRange(autoCamEvents);
                    merged.Sort((a, b) => a.T.CompareTo(b.T));
                    chartEvents = merged.Select(x => x.Ev).ToList();
                }

                // Pre-translate any ActionPacks referenced by note onPressEvent / onMissEvent
                var notePackActions = new Dictionary<int, List<object>>();
                foreach (int packIdx in usedNotePacks.OrderBy(i => i))
                {
                    var packList = new List<object>();
                    float dummyScale = lastCamScale;
                    var packTransform = new Dictionary<int, (Vec2 Pos, Vec2 Scale)>();
                    var packSprite = new Dictionary<int, string>();
                    for (int oi = 0; oi < level.Scene.Objects.Count; oi++)
                    {
                        packTransform[oi] = (level.Scene.Objects[oi].GetPosition(), level.Scene.Objects[oi].GetScale());
                        packSprite[oi] = level.Scene.Objects[oi].Spr ?? "";
                    }
                    foreach (var act in level.Events.ActionPacks[packIdx].Actions)
                        EmitVSliceAction(level, slug, packList, objTargets, charSwaps, sprToCharInfo, swapPropAssets, barIconIds, packTransform, packSprite, playerObj, oppObj, bpm, WorldToVSlice, 0.0, act, 0, ref dummyScale, skipCameraSetZoom: false);
                    notePackActions[packIdx] = packList;
                }

                // Export custom NoteStyles for Negative (badnote) / Positive (goodnote) notes & register NoteKinds
                bool hasAnyNegNote = usedNoteKinds.Values.Any(v => v.IsNeg);
                bool hasAnyPosNote = usedNoteKinds.Values.Any(v => v.IsPos);
                if (hasAnyNegNote) ExportFmmNoteStyle(zip, level, slug, isNegative: true);
                if (hasAnyPosNote) ExportFmmNoteStyle(zip, level, slug, isNegative: false);
                int nkIndex = 0;
                foreach (var kv in usedNoteKinds.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var (nkNeg, nkPos, nkAvoid) = kv.Value;
                    string? nkStyleId = nkNeg ? $"{slug}-neg" : (nkPos ? $"{slug}-pos" : null);
                    WriteText(zip, $"scripts/notekinds/{slug}-nk{nkIndex}.hxc", BuildFmmNoteKindScript(slug, nkIndex, kv.Key, nkStyleId, nkNeg, nkPos, nkAvoid));
                    nkIndex++;
                }

                // Register official SongEvent so V-Slice recognizes FmmEvent cleanly with processOldEvents: true
                WriteText(zip, "scripts/events/FmmEvent.hxc", BuildFmmEventScript());

                // Emit Stage script (scripts/stages/<slug>.hxc) for initial state, extra characters, HUD sprites, note packs & FMM events
                // (Official FNF v0.8.1 pattern used by sserafim.hxc & tankmanBattlefieldErect.hxc)
                WriteText(zip, $"scripts/stages/{slug}.hxc", BuildFmmStageScript(
                    slug,
                    bpm,
                    playerObj != null ? playerCharId : "",
                    oppObj != null ? oppCharId : "",
                    gfObj != null ? gfCharId : "",
                    initIconP1Id,
                    initIconP2Id,
                    playerObj == null,
                    oppObj == null,
                    bfFeetInit,
                    dadFeetInit,
                    gfFeetInit,
                    initialStates,
                    singingProps,
                    hudSprites,
                    multiPageProps,
                    propResets,
                    extraChars,
                    playerSingers,
                    notePackActions,
                    iconFpsMap));

                double scrollSpeed = Math.Round(Math.Clamp((data.Speed > 0 ? data.Speed : 1f) * 2.5f, 2.5f, 5.0f), 2);
                double easyScroll = Math.Round(Math.Max(2.0, scrollSpeed * 0.85), 2);
                double normalScroll = Math.Round(Math.Max(2.25, scrollSpeed * 0.95), 2);
                WriteJson(zip, $"data/songs/{slug}/{slug}-chart.json", new
                {
                    version = "2.0.0",
                    generatedBy = "Friday Night Funkin' - v0.8.0",
                    scrollSpeed = new Dictionary<string, double>
                    {
                        ["easy"] = easyScroll,
                        ["normal"] = normalScroll,
                        ["hard"] = scrollSpeed
                    },
                    events = chartEvents,
                    notes = new Dictionary<string, object>
                    {
                        ["easy"] = chartNotes,
                        ["normal"] = chartNotes,
                        ["hard"] = chartNotes
                    }
                });

                await Report(0.96f, "Finalizando archivo .zip...");
            }
            finally
            {
                fmlPages.Dispose();
            }
        }

        await Report(1.0f, "¡Exportación completada!");
        return ms.ToArray();
    }

    private static (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) ExportCharacter(
        ZipArchive zip,
        FnmmLevel level,
        FmlPageCache fmlPages,
        string sprName,
        Vec2 scl,
        string charId,
        bool isPlayer,
        float bpm,
        string? iconSprName,
        float worldToVSlice,
        Dictionary<string, (int IdleFps, int LoseFps)>? iconFpsMap = null,
        string? healthIconIdOverride = null,
        bool exportHealthIcon = true)
    {
        if (!level.Sprites.TryGetValue(sprName, out var sprPair)) return default;
        var (def, _) = sprPair;

        float idleAnimScale = def.Data.Count > 0 && def.Data[0].Scale > 0 ? def.Data[0].Scale : 1f;
        float avgScale = Math.Clamp(((Math.Abs(scl.X) + Math.Abs(scl.Y)) * 0.5f) * idleAnimScale * worldToVSlice, 0.05f, 5f);
        float idleOrigW = 0f, idleOrigH = 0f, idleEffOX = 0f, idleEffOY = 0f;
        bool isPixelChar = def.Data.Count > 0 && !def.Data[0].Bilinear;

        var animGroups = new List<(string Prefix, List<ExtractedFrame> Frames, float Fps, bool Loop, float[] Offsets)>();
        for (int ai = 0; ai < def.Data.Count; ai++)
        {
            var animData = def.Data[ai];
            var frames = ExtractAnimFrames(level, fmlPages, sprName, ai);
            if (frames.Count == 0) continue;

            float animScale = animData.Scale > 0 ? animData.Scale : idleAnimScale;
            float scaleRatio = Math.Clamp(animScale / Math.Max(0.01f, idleAnimScale), 0.1f, 10f);
            if (MathF.Abs(scaleRatio - 1f) > 0.01f)
                ScaleExtractedFrames(frames, scaleRatio, isPixelChar, tagDedupKey: true);

            float fw = frames[0].OrigW;
            float fh = frames[0].OrigH;
            float scaledOffX = animData.Offset.X * scaleRatio;
            float scaledOffY = animData.Offset.Y * scaleRatio;
            float effOX = scl.X < 0 ? (fw - scaledOffX) : scaledOffX;
            float effOY = scl.Y < 0 ? (fh - scaledOffY) : scaledOffY;

            if (ai == 0)
            {
                idleOrigW = fw;
                idleOrigH = fh;
                idleEffOX = effOX;
                idleEffOY = effOY;
            }

            float fps = animData.SpdFps
                ? Math.Clamp(animData.Spd, 1f, 120f)
                : Math.Clamp(frames.Count / (Math.Max(0.05f, animData.Spd) * (60f / Math.Max(1f, bpm))), 4f, 120f);

            // Use distinct "extra_N" prefix for ai >= 5 so Sparrow startsWith() never mixes them into singLEFT..singRIGHT
            string animName = ai < CharAnimNames.Length ? CharAnimNames[ai] : $"extra_{ai}";
            // In FMM (SpriteAnimator.cs), on a character:
            // - Loop=true means "play once / for max(SingHold, animDur), then auto-return to idle"
            // - Loop=false means "play once and freeze on the last frame"
            // Neither loops infinitely in V-Slice (looped:true prevented isAnimationFinished() & deadlocked Bopper.canPlayOtherAnims).
            bool vsliceLooped = false;
            // In V-Slice, anim offsets are in UNSCALED sprite pixels (V-Slice multiplies them by character.scale)
            float ox = ai == 0 ? 0f : (effOX - idleEffOX);
            float oy = ai == 0 ? 0f : (effOY - idleEffOY);

            animGroups.Add((
                animName,
                frames,
                MathF.Round(fps, 1),
                vsliceLooped,
                new[] { MathF.Round(ox, 1), MathF.Round(oy, 1) }
            ));
        }

        if (animGroups.Count == 0) return default;
        if (def.Data.Count == 0)
            isPixelChar = idleOrigW > 0f && idleOrigW <= 128f && idleOrigH <= 128f && avgScale >= 2.0f;

        try
        {
            // Pack frames at 100% native quality across as many 4096x4096 pages as needed (V-Slice Issue #6176: >4096px turns black).
            // Splits even single huge animations across pages and uses V-Slice's native "renderType": "multisparrow".
            var packed = PackFramesAcrossPages(
                pi => pi == 0 ? $"{charId}.png" : $"{charId}_p{pi}.png",
                animGroups.Select(g => (g.Prefix, g.Frames)).ToList(),
                maxDim: 4096,
                maxPages: 24,
                isPixelArt: isPixelChar,
                addMultiSparrowAnchors: true);
            bool isMultiSparrow = packed.Pages.Count > 1;
            float atlasDownscale = packed.Downscale;

            for (int pi = 0; pi < packed.Pages.Count; pi++)
            {
                string pageId = pi == 0 ? charId : $"{charId}_p{pi}";
                string pageAssetPath = $"characters/{pageId}";
                WriteBytes(zip, $"images/{pageAssetPath}.png", packed.Pages[pi].PngBytes);
                WriteText(zip, $"images/{pageAssetPath}.xml", packed.Pages[pi].XmlText);
            }

            var animJson = animGroups.Select(g =>
            {
                var d = new Dictionary<string, object>
                {
                    ["name"] = g.Prefix,
                    ["prefix"] = $"{g.Prefix}_",
                    ["frameRate"] = (int)Math.Round(g.Fps),
                    ["looped"] = g.Loop,
                    ["offsets"] = new[] { MathF.Round(g.Offsets[0] * atlasDownscale, 1), MathF.Round(g.Offsets[1] * atlasDownscale, 1) }
                };
                if (isMultiSparrow && packed.AnimAssignedPage.TryGetValue(g.Prefix, out int pIdx) && pIdx > 0)
                    d["assetPath"] = $"characters/{charId}_p{pIdx}";
                return (object)d;
            }).ToList();

            // Register anchor animations for any MultiSparrow extra page not referenced by a real animation
            foreach (var (anchorName, pIdx) in packed.ExtraPageAnchors)
            {
                animJson.Add(new Dictionary<string, object>
                {
                    ["name"] = anchorName,
                    ["prefix"] = $"{anchorName}_",
                    ["assetPath"] = $"characters/{charId}_p{pIdx}",
                    ["frameRate"] = 24,
                    ["looped"] = false,
                    ["offsets"] = new[] { 0f, 0f }
                });
            }

            // Playable characters need firstDeath / deathLoop / deathConfirm so V-Slice GameOverSubState never freezes
            if (isPlayer)
            {
                string deathPrefix = $"{animGroups[0].Prefix}_";
                animJson.Add(new { name = "firstDeath", prefix = deathPrefix, frameRate = 24, looped = false, offsets = new[] { 0f, 0f } });
                animJson.Add(new { name = "deathLoop", prefix = deathPrefix, frameRate = 24, looped = true, offsets = new[] { 0f, 0f } });
                animJson.Add(new { name = "deathConfirm", prefix = deathPrefix, frameRate = 24, looped = false, offsets = new[] { 0f, 0f } });
            }

            string resolvedIconId = !string.IsNullOrWhiteSpace(healthIconIdOverride) ? healthIconIdOverride : charId;
            int charDanceEvery = (def.Data.Count > 0 && !def.Data[0].Loop) ? 0 : 1;
            WriteJson(zip, $"data/characters/{charId}.json", new
            {
                version = "1.0.0",
                name = sprName,
                renderType = isMultiSparrow ? "multisparrow" : "sparrow",
                assetPath = $"characters/{charId}",
                scale = Math.Round(avgScale / Math.Max(0.05f, atlasDownscale), 3),
                isPixel = isPixelChar,
                singTime = 6.1,
                // In V-Slice, Stage.hx L425 inverts flipX ONLY for CharacterType.BF (isPlayer=true).
                // CharacterType.DAD / GF / OTHER use JSON flipX directly.
                flipX = isPlayer ? (scl.X >= 0) : (scl.X < 0),
                danceEvery = charDanceEvery,
                offsets = new[] { 0.0, 0.0 },
                cameraOffsets = new[] { 0, 0 },
                // BaseCharacter.initHealthIcon(false) toggles iconP1.flipX = !flipX, so flipX=isPlayer keeps exact FMM facing without pre-flipping PNGs.
                // isPixel must be false so HealthIcon.hx never slices 300x150 legacy icons at 32x32 (PIXEL_ICON_SIZE).
                healthIcon = new { id = resolvedIconId, scale = 1.0, flipX = isPlayer, isPixel = false },
                animations = animJson
            });

            if (exportHealthIcon)
                ExportHealthIcon(zip, level, fmlPages, iconSprName ?? "", resolvedIconId, bpm, iconFpsMap);

            return (idleOrigW, idleOrigH, idleEffOX, idleEffOY, avgScale);
        }
        finally
        {
            foreach (var g in animGroups)
                foreach (var f in g.Frames) f.Dispose();
        }
    }

    private static SwapPropInfo? ExportSharedPropAsset(
        ZipArchive zip,
        FnmmLevel level,
        FmlPageCache fmlPages,
        string slug,
        string sprName,
        float bpm,
        bool isSingingProp,
        Dictionary<(string SprLower, bool IsSinger), SwapPropInfo> sharedCache)
    {
        var cacheKey = (sprName.ToLowerInvariant(), isSingingProp);
        if (sharedCache.TryGetValue(cacheKey, out var cached))
            return cached;

        float animScale = 1f;
        float animOffX = 0f, animOffY = 0f;
        bool? bilinearFlag = null;
        var groups = new List<(string Prefix, List<ExtractedFrame> Frames, int Fps, bool Loop)>();

        if (level.Sprites.TryGetValue(sprName, out var pair))
        {
            if (pair.Def.Data.Count > 0)
            {
                if (pair.Def.Data[0].Scale > 0) animScale = pair.Def.Data[0].Scale;
                animOffX = pair.Def.Data[0].Offset.X;
                animOffY = pair.Def.Data[0].Offset.Y;
                bilinearFlag = pair.Def.Data[0].Bilinear;
            }
            for (int ai = 0; ai < pair.Def.Data.Count; ai++)
            {
                var ad = pair.Def.Data[ai];
                var frames = ExtractAnimFrames(level, fmlPages, sprName, ai);
                if (frames.Count == 0) continue;
                float adScale = ad.Scale > 0 ? ad.Scale : animScale;
                float ratio = Math.Clamp(adScale / Math.Max(0.01f, animScale), 0.1f, 10f);
                if (MathF.Abs(ratio - 1f) > 0.01f) ScaleExtractedFrames(frames, ratio, bilinearFlag.HasValue && !bilinearFlag.Value, tagDedupKey: true);
                float fps = ad.SpdFps
                    ? Math.Clamp(ad.Spd, 1f, 240f)
                    : Math.Clamp(frames.Count / (Math.Max(0.05f, ad.Spd) * (60f / Math.Max(1f, bpm))), 4f, 240f);
                bool propLooped = (isSingingProp && ai >= 1 && ai <= 4) ? false : ad.Loop;
                groups.Add((ai == 0 ? "idle" : $"anim_{ai}", frames, (int)Math.Round(fps), propLooped));
            }
        }
        else
        {
            var frames = ExtractAnimFrames(level, fmlPages, sprName, 0);
            if (frames.Count > 0) groups.Add(("idle", frames, 24, true));
        }

        if (groups.Count == 0) return null;

        string baseSafe = ToSlug(sprName) + (isSingingProp ? "_s" : "");
        string safe = baseSafe;
        int dupN = 2;
        while (sharedCache.Values.Any(v => v.AssetPath.Equals($"stages/{slug}/shared/{safe}", StringComparison.OrdinalIgnoreCase)))
            safe = $"{baseSafe}-{dupN++}";
        string assetPath = $"stages/{slug}/shared/{safe}";
        int origW = groups[0].Frames[0].OrigW;
        int origH = groups[0].Frames[0].OrigH;
        bool isPixelProp = bilinearFlag.HasValue ? !bilinearFlag.Value : (origW > 0 && origW <= 128 && origH <= 128);
        try
        {
            bool isAnim = groups.Count > 1 || groups[0].Frames.Count > 1;
            float atlasDownscale = 1f;
            var extraAssetPaths = new List<string>();
            if (!isAnim)
            {
                var img = groups[0].Frames[0].Image;
                int maxDim = Math.Max(img.Width, img.Height);
                if (maxDim > 4096)
                {
                    atlasDownscale = 4096f / maxDim;
                    int nw = Math.Max(1, (int)Math.Round(img.Width * atlasDownscale));
                    int nh = Math.Max(1, (int)Math.Round(img.Height * atlasDownscale));
                    var resampler = isPixelProp ? KnownResamplers.NearestNeighbor : KnownResamplers.Lanczos3;
                    img.Mutate(ctx => ctx.Resize(nw, nh, resampler));
                }
                using var pngMs = new MemoryStream();
                img.SaveAsPng(pngMs, FastLosslessPngEncoder);
                WriteBytes(zip, $"images/{assetPath}.png", pngMs.ToArray());
            }
            else
            {
                // Pack frames across up to 24 full-res 4096x4096 Sparrow pages (even splitting within a single video/cinematic anim!)
                // so props and videos retain 100% native quality without exceeding V-Slice's 4096px GPU texture limit.
                var packed = PackFramesAcrossPages(
                    pi => pi == 0 ? $"{safe}.png" : $"{safe}_p{pi}.png",
                    groups.Select(g => (g.Prefix, g.Frames)).ToList(),
                    maxDim: 4096,
                    maxPages: 24,
                    isPixelArt: isPixelProp,
                    addMultiSparrowAnchors: false);
                atlasDownscale = packed.Downscale;

                for (int pi = 0; pi < packed.Pages.Count; pi++)
                {
                    string pageFile = pi == 0 ? safe : $"{safe}_p{pi}";
                    string pageAssetPath = $"stages/{slug}/shared/{pageFile}";
                    if (pi > 0) extraAssetPaths.Add(pageAssetPath);
                    WriteBytes(zip, $"images/{pageAssetPath}.png", packed.Pages[pi].PngBytes);
                    WriteText(zip, $"images/{pageAssetPath}.xml", packed.Pages[pi].XmlText);
                }
            }

            var info = new SwapPropInfo
            {
                AssetPath = assetPath,
                ExtraAssetPaths = extraAssetPaths,
                IsAnim = isAnim,
                OrigW = origW,
                OrigH = origH,
                AnimScale = animScale,
                AnimOffX = animOffX,
                AnimOffY = animOffY,
                AtlasDownscale = atlasDownscale,
                IsPixel = isPixelProp,
                Anims = isAnim
                    ? groups.Select(g => (g.Prefix, $"{g.Prefix}_", g.Fps, g.Loop)).ToList()
                    : new List<(string, string, int, bool)>()
            };
            sharedCache[cacheKey] = info;
            return info;
        }
        finally
        {
            foreach (var g in groups)
                foreach (var f in g.Frames) f.Dispose();
        }
    }

    private static void WriteTransparentHealthIcon(ZipArchive zip, string iconId)
    {
        using var emptyStrip = new Image<Rgba32>(300, 150);
        using var outMs = new MemoryStream();
        emptyStrip.SaveAsPng(outMs);
        WriteBytes(zip, $"images/icons/icon-{iconId}.png", outMs.ToArray());
    }

    private static bool HasVisiblePixels(Image<Rgba32> img)
    {
        bool found = false;
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < accessor.Height && !found; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < row.Length; x++)
                {
                    if (row[x].A > 0) { found = true; break; }
                }
            }
        });
        return found;
    }

    private static void ExportHealthIcon(
        ZipArchive zip,
        FnmmLevel level,
        FmlPageCache fmlPages,
        string iconSprName,
        string charId,
        float bpm,
        Dictionary<string, (int IdleFps, int LoseFps)>? iconFpsMap = null)
    {
        if (string.IsNullOrWhiteSpace(iconSprName))
        {
            WriteTransparentHealthIcon(zip, charId);
            return;
        }

        var normalFrames = ExtractAnimFrames(level, fmlPages, iconSprName, 0);
        bool hasSpr = level.Sprites.TryGetValue(iconSprName, out var pair);
        var loseFrames = hasSpr && pair.Def.Data.Count > 1
            ? ExtractAnimFrames(level, fmlPages, iconSprName, 1)
            : new List<ExtractedFrame>();

        try
        {
            bool anyVisible = normalFrames.Any(f => HasVisiblePixels(f.Image)) || loseFrames.Any(f => HasVisiblePixels(f.Image));
            if (!anyVisible)
            {
                WriteTransparentHealthIcon(zip, charId);
                return;
            }

            if (normalFrames.Count > 1 || loseFrames.Count > 1)
            {
                // Official FNF V-Slice HealthIcon.hx supports animated Sparrow spritesheets when
                // images/icons/icon-<charId>.xml exists with prefixes 'idle' and 'losing'!
                var idleBoxed = NormalizeIconAnimFrames(normalFrames);
                var loseSource = loseFrames.Count > 0 ? loseFrames : normalFrames;
                var loseBoxed = NormalizeIconAnimFrames(loseSource);
                try
                {
                    var groups = new List<(string Prefix, List<ExtractedFrame> Frames)>
                    {
                        ("idle", idleBoxed),
                        ("losing", loseBoxed)
                    };
                    var packed = PackFramesAcrossPages(_ => $"icon-{charId}.png", groups, maxDim: 4096, maxPages: 1, isPixelArt: false, addMultiSparrowAnchors: false);
                    WriteBytes(zip, $"images/icons/icon-{charId}.png", packed.Pages[0].PngBytes);
                    WriteText(zip, $"images/icons/icon-{charId}.xml", packed.Pages[0].XmlText);

                    int idleFps = ComputeIconAnimFps(hasSpr && pair.Def.Data.Count > 0 ? pair.Def.Data[0] : null, normalFrames.Count, bpm);
                    int loseFps = ComputeIconAnimFps(hasSpr && pair.Def.Data.Count > 1 ? pair.Def.Data[1] : (hasSpr && pair.Def.Data.Count > 0 ? pair.Def.Data[0] : null), loseSource.Count, bpm);
                    if (iconFpsMap != null && (idleFps != 24 || loseFps != 24))
                        iconFpsMap[charId] = (idleFps, loseFps);
                }
                finally
                {
                    foreach (var f in idleBoxed) f.Dispose();
                    foreach (var f in loseBoxed) f.Dispose();
                }
                return;
            }

            using var iconStrip = new Image<Rgba32>(300, 150);
            if (normalFrames.Count > 0)
            {
                var f0 = normalFrames[0];
                var f1 = loseFrames.Count > 0 ? loseFrames[0] : f0;
                DrawIconFrameCentered(iconStrip, f0, 0, 0, 150, 150);
                DrawIconFrameCentered(iconStrip, f1, 150, 0, 150, 150);
            }
            using var outMs = new MemoryStream();
            iconStrip.SaveAsPng(outMs);
            WriteBytes(zip, $"images/icons/icon-{charId}.png", outMs.ToArray());
        }
        finally
        {
            foreach (var f in normalFrames) f.Dispose();
            foreach (var f in loseFrames) f.Dispose();
        }
    }

    private static int ComputeIconAnimFps(SpriteAnimData? animData, int frameCount, float bpm)
    {
        if (animData == null || frameCount <= 1) return 24;
        float fps = animData.SpdFps
            ? Math.Clamp(animData.Spd, 1f, 60f)
            : Math.Clamp(frameCount / (Math.Max(0.05f, animData.Spd) * (60f / Math.Max(1f, bpm))), 4f, 60f);
        return Math.Clamp((int)Math.Round(fps), 1, 60);
    }

    private static List<ExtractedFrame> NormalizeIconAnimFrames(List<ExtractedFrame> frames)
    {
        var result = new List<ExtractedFrame>(frames.Count);
        int maxOrigW = 1, maxOrigH = 1;
        foreach (var f in frames)
        {
            maxOrigW = Math.Max(maxOrigW, f.OrigW > 0 ? f.OrigW : f.Image.Width);
            maxOrigH = Math.Max(maxOrigH, f.OrigH > 0 ? f.OrigH : f.Image.Height);
        }
        float sc = Math.Min(150f / maxOrigW, 150f / maxOrigH);
        foreach (var f in frames)
        {
            var canvas = new Image<Rgba32>(150, 150);
            DrawIconFrameCentered(canvas, f, 0, 0, 150, 150, sc);
            result.Add(TrimExtractedFrame(canvas, 150, 150));
        }
        return result;
    }

    private static void DrawIconFrameCentered(Image<Rgba32> dst, ExtractedFrame f, int ox, int oy, int boxW, int boxH, float? forcedScale = null)
    {
        int origW = Math.Max(1, f.OrigW > 0 ? f.OrigW : f.Image.Width);
        int origH = Math.Max(1, f.OrigH > 0 ? f.OrigH : f.Image.Height);
        float sc = forcedScale ?? Math.Min((float)boxW / origW, (float)boxH / origH);
        int nw = Math.Max(1, (int)Math.Round(f.Image.Width * sc));
        int nh = Math.Max(1, (int)Math.Round(f.Image.Height * sc));
        var sampler = (origW <= 48 && origH <= 48 && sc >= 2f) ? KnownResamplers.NearestNeighbor : KnownResamplers.Bicubic;
        using var resized = f.Image.Clone(ctx => ctx.Resize(nw, nh, sampler));
        float frameBoxX = ox + (boxW - origW * sc) * 0.5f;
        float frameBoxY = oy + (boxH - origH * sc) * 0.5f;
        int dx = (int)Math.Round(frameBoxX + f.TrimX * sc);
        int dy = (int)Math.Round(frameBoxY + f.TrimY * sc);
        dst.Mutate(ctx => ctx.DrawImage(resized, new Point(dx, dy), 1f));
    }

    private static void ScaleExtractedFrames(List<ExtractedFrame> frames, float ratio, bool isPixelArt = false, bool tagDedupKey = false)
    {
        var sampler = (isPixelArt || ratio >= 2f) ? KnownResamplers.NearestNeighbor : KnownResamplers.Lanczos3;
        string scaleTag = tagDedupKey ? $"@s{ratio.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)}" : "";
        foreach (var f in frames)
        {
            int nw = Math.Max(1, (int)Math.Round(f.Image.Width * ratio));
            int nh = Math.Max(1, (int)Math.Round(f.Image.Height * ratio));
            f.Image.Mutate(ctx => ctx.Resize(nw, nh, sampler));
            f.OrigW = Math.Max(1, (int)Math.Round(f.OrigW * ratio));
            f.OrigH = Math.Max(1, (int)Math.Round(f.OrigH * ratio));
            f.TrimX = (int)Math.Round(f.TrimX * ratio);
            f.TrimY = (int)Math.Round(f.TrimY * ratio);
            if (tagDedupKey && !string.IsNullOrEmpty(f.DedupKey))
                f.DedupKey += scaleTag;
        }
    }

    private static (double[] BfFeet, double[] DadFeet, double[] GfFeet) ExportStage(
        ZipArchive zip,
        FnmmLevel level,
        FmlPageCache fmlPages,
        string slug,
        string songTitle,
        SceneObject? playerObj,
        SceneObject? oppObj,
        SceneObject? gfObj,
        int playerObjIdx,
        int oppObjIdx,
        int gfObjIdx,
        (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) bfMetrics,
        (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) dadMetrics,
        (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) gfMetrics,
        float bpm,
        float worldToVSlice,
        string initIconP1Id,
        string initIconP2Id,
        HashSet<string> exportedSprites,
        Dictionary<int, (string Kind, string Name, float OrigW, float OrigH, float EffOX, float EffOY, float AnimScale, float AtlasDownscale)> objTargets,
        List<InitialTargetState> initialStates,
        List<string> singingProps,
        List<HudSpriteSpec> hudSprites,
        List<MultiPagePropSpec> multiPageProps,
        List<PropResetSpec> propResets,
        List<ExtraCharSpec> extraChars,
        HashSet<string> usedCharIds,
        Dictionary<(int ObjIdx, string SprName), SwapCharInfo> charSwaps,
        Dictionary<string, SwapCharInfo> sprToCharInfo,
        Dictionary<(string SprLower, bool IsSinger), SwapPropInfo> sharedPropCache)
    {
        var props = new List<object>();
        int propIdx = 0;

        for (int i = 0; i < level.Scene.Objects.Count; i++)
        {
            var o = level.Scene.Objects[i];
            if (i == playerObjIdx || i == oppObjIdx || i == gfObjIdx || string.IsNullOrWhiteSpace(o.Spr)) continue;

            // Secondary singing characters (StrumLine >= 0, non-Fixed, with character animations):
            // Export as real V-Slice BaseCharacter (CharacterType.OTHER) just like official sserafim.hxc!
            // NOTE: Stage.hx ONLY inverts flipX for CharacterType.BF (NEVER CharacterType.OTHER), so isPlayer MUST be false here!
            if (!o.Fixed && (int)o.StrumLine >= 0 && level.Sprites.TryGetValue(o.Spr, out var extraCharSpr) && extraCharSpr.Def.Data.Count >= 4)
            {
                string baseId = $"{slug}-{ToSlug(o.Spr)}";
                string extraCharId = baseId;
                int n = 2;
                while (!usedCharIds.Add(extraCharId)) extraCharId = $"{baseId}-{n++}";

                string slotIconId = (int)o.StrumLine == 0 ? initIconP1Id : initIconP2Id;
                var ecMetrics = ExportCharacter(zip, level, fmlPages, o.Spr, o.GetScale(), extraCharId, isPlayer: false, bpm, null, worldToVSlice, healthIconIdOverride: slotIconId, exportHealthIcon: false);
                if (ecMetrics.OrigW > 0f)
                {
                    exportedSprites.Add(o.Spr);
                    var ecInfo = new SwapCharInfo { CharId = extraCharId, OrigW = ecMetrics.OrigW, OrigH = ecMetrics.OrigH, EffOX = ecMetrics.EffOX, EffOY = ecMetrics.EffOY, AvgScale = ecMetrics.AvgScale };
                    charSwaps[(i, o.Spr)] = ecInfo;
                    if (!sprToCharInfo.ContainsKey(o.Spr)) sprToCharInfo[o.Spr] = ecInfo;
                    var ecPos = o.GetPosition();
                    var ecSf = o.GetScrollFactor();
                    float topX = ecPos.X * worldToVSlice - ecMetrics.EffOX * ecMetrics.AvgScale;
                    float topY = ecPos.Y * worldToVSlice - ecMetrics.EffOY * ecMetrics.AvgScale;
                    double feetX = Math.Round(topX + (ecMetrics.OrigW * ecMetrics.AvgScale) * 0.5f, 1);
                    double feetY = Math.Round(topY + (ecMetrics.OrigH * ecMetrics.AvgScale), 1);

                    string ecName = $"extra_{i}_{ToSlug(o.Spr)}";
                    objTargets[i] = ("extraChar", ecName, ecMetrics.OrigW, ecMetrics.OrigH, ecMetrics.EffOX, ecMetrics.EffOY, 1f, 1f);
                    extraChars.Add(new ExtraCharSpec
                    {
                        Name = ecName,
                        CharId = extraCharId,
                        FeetX = feetX,
                        FeetY = feetY,
                        ZIndex = i * 10,
                        ScrollX = Math.Round(ecSf.X, 3),
                        ScrollY = Math.Round(ecSf.Y, 3),
                        Visible = o.Visible,
                        Alpha = Math.Round(o.Opacity ?? 1f, 3),
                        R = Math.Clamp((int)Math.Round(o.Color?.R ?? 255f), 0, 255),
                        G = Math.Clamp((int)Math.Round(o.Color?.G ?? 255f), 0, 255),
                        B = Math.Clamp((int)Math.Round(o.Color?.B ?? 255f), 0, 255)
                    });
                    continue;
                }
            }

            // Share exported sprite assets across objects that reference the same sprite name
            // (so 17 objects using "penenota" share 1 single PNG/XML instead of 17 duplicates!)
            bool isExtraSinger = (int)o.StrumLine >= 0;
            var sharedAsset = ExportSharedPropAsset(zip, level, fmlPages, slug, o.Spr, bpm, isExtraSinger, sharedPropCache);
            if (sharedAsset == null) continue;
            exportedSprites.Add(o.Spr);

            string propName = o.Fixed ? $"hud_{propIdx++}_{ToSlug(o.Spr)}" : $"prop_{propIdx++}_{ToSlug(o.Spr)}";
            int firstOrigW = sharedAsset.OrigW;
            int firstOrigH = sharedAsset.OrigH;
            float animScale = sharedAsset.AnimScale;
            float animOffX = sharedAsset.AnimOffX;
            float animOffY = sharedAsset.AnimOffY;
            float atlasDownscale = sharedAsset.AtlasDownscale;
            bool isAnim = sharedAsset.IsAnim;

            // Exact SpriteAnimator formula: drawPos = Position - effOffset * absScale * animScale
            var pos = o.GetPosition();
            var scl = o.GetScale();
            var sf = o.GetScrollFactor();
            float vsScaleX = Math.Abs(scl.X) * animScale * worldToVSlice;
            float vsScaleY = Math.Abs(scl.Y) * animScale * worldToVSlice;
            float effOX = scl.X < 0 ? (firstOrigW - animOffX) : animOffX;
            float effOY = scl.Y < 0 ? (firstOrigH - animOffY) : animOffY;

            // Fixed objects ALWAYS use normalized screen coords (even when off-screen like -0.1 or 1.45)
            bool isNormFixed = o.Fixed && MathF.Abs(pos.X) <= 20f && MathF.Abs(pos.Y) <= 20f;
            float baseX = isNormFixed ? pos.X * 1280f : pos.X * worldToVSlice;
            float baseY = isNormFixed ? pos.Y * 720f : pos.Y * worldToVSlice;
            float vsX = baseX - effOX * vsScaleX;
            float vsY = baseY - effOY * vsScaleY;

            int initR = Math.Clamp((int)Math.Round(o.Color?.R ?? 255f), 0, 255);
            int initG = Math.Clamp((int)Math.Round(o.Color?.G ?? 255f), 0, 255);
            int initB = Math.Clamp((int)Math.Round(o.Color?.B ?? 255f), 0, 255);
            double alphaVal = Math.Round(o.Opacity ?? 1f, 3);
            float outScaleX = vsScaleX / Math.Max(0.05f, atlasDownscale);
            float outScaleY = vsScaleY / Math.Max(0.05f, atlasDownscale);
            bool isPixelProp = sharedAsset.IsPixel;

            if (o.Fixed)
            {
                objTargets[i] = ("hud", propName, firstOrigW, firstOrigH, effOX, effOY, animScale, atlasDownscale);
                if (isExtraSinger && isAnim) singingProps.Add(propName);
                int startAnimIdx = isAnim && sharedAsset.Anims.Count > 0 ? Math.Clamp((int)(o.Anim ?? 0), 0, sharedAsset.Anims.Count - 1) : 0;
                hudSprites.Add(new HudSpriteSpec
                {
                    Name = propName,
                    AssetPath = sharedAsset.AssetPath,
                    ExtraAssetPaths = sharedAsset.ExtraAssetPaths,
                    IsAnim = isAnim,
                    StartAnim = isAnim && sharedAsset.Anims.Count > 0 ? sharedAsset.Anims[startAnimIdx].Name : "idle",
                    Anims = sharedAsset.Anims,
                    X = Math.Round(vsX, 1),
                    Y = Math.Round(vsY, 1),
                    ScaleX = Math.Round(outScaleX, 3),
                    ScaleY = Math.Round(outScaleY, 3),
                    FlipX = scl.X < 0,
                    FlipY = scl.Y < 0,
                    IsPixel = isPixelProp,
                    Alpha = alphaVal,
                    Visible = o.Visible,
                    ZIndex = i * 10,
                    R = initR,
                    G = initG,
                    B = initB
                });
                continue;
            }

            objTargets[i] = ("prop", propName, firstOrigW, firstOrigH, effOX, effOY, animScale, atlasDownscale);

            if (!o.Visible || alphaVal < 0.999 || initR < 255 || initG < 255 || initB < 255)
            {
                initialStates.Add(new InitialTargetState
                {
                    Kind = "prop",
                    Name = propName,
                    Visible = o.Visible,
                    Alpha = alphaVal,
                    R = initR,
                    G = initG,
                    B = initB
                });
            }
            if (isExtraSinger && isAnim) singingProps.Add(propName);

            var propDict = new Dictionary<string, object>
            {
                ["name"] = propName,
                ["assetPath"] = sharedAsset.AssetPath,
                ["position"] = new[] { Math.Round(vsX, 1), Math.Round(vsY, 1) },
                ["scale"] = new[] { Math.Round(outScaleX, 3), Math.Round(outScaleY, 3) },
                ["scroll"] = new[] { Math.Round(sf.X, 3), Math.Round(sf.Y, 3) },
                ["zIndex"] = i * 10,
                ["alpha"] = alphaVal,
                ["color"] = $"#{initR:X2}{initG:X2}{initB:X2}",
                ["flipX"] = scl.X < 0,
                ["flipY"] = scl.Y < 0,
                ["isPixel"] = isPixelProp,
                ["danceEvery"] = 0,
                ["animType"] = "sparrow"
            };
            if (isAnim && sharedAsset.Anims.Count > 0)
            {
                int startAnim = Math.Clamp((int)(o.Anim ?? 0), 0, sharedAsset.Anims.Count - 1);
                if (sharedAsset.ExtraAssetPaths.Count > 0)
                {
                    // Multi-page prop: attach extra Sparrow pages & animations via HScript addAtlas() in buildStage()
                    propDict["animations"] = Array.Empty<object>();
                    multiPageProps.Add(new MultiPagePropSpec
                    {
                        Name = propName,
                        AssetPath = sharedAsset.AssetPath,
                        ExtraAssetPaths = sharedAsset.ExtraAssetPaths,
                        StartAnim = sharedAsset.Anims[startAnim].Name,
                        X = Math.Round(vsX, 1),
                        Y = Math.Round(vsY, 1),
                        ScaleX = Math.Round(outScaleX, 3),
                        ScaleY = Math.Round(outScaleY, 3),
                        Anims = sharedAsset.Anims
                    });
                }
                else
                {
                    propDict["startingAnimation"] = sharedAsset.Anims[startAnim].Name;
                    propDict["animations"] = sharedAsset.Anims.Select(a => new
                    {
                        name = a.Name,
                        prefix = a.Prefix,
                        frameRate = a.Fps,
                        looped = a.Looped,
                        flipX = false,
                        flipY = false
                    }).ToList();
                }
            }
            else
            {
                propDict["animations"] = Array.Empty<object>();
            }
            int propStartAnim = isAnim && sharedAsset.Anims.Count > 0 ? Math.Clamp((int)(o.Anim ?? 0), 0, sharedAsset.Anims.Count - 1) : 0;
            propResets.Add(new PropResetSpec
            {
                Name = propName,
                AssetPath = sharedAsset.AssetPath,
                ExtraAssetPaths = sharedAsset.ExtraAssetPaths,
                IsAnim = isAnim,
                StartAnim = isAnim && sharedAsset.Anims.Count > 0 ? sharedAsset.Anims[propStartAnim].Name : "idle",
                Anims = sharedAsset.Anims,
                X = Math.Round(vsX, 1),
                Y = Math.Round(vsY, 1),
                ScaleX = Math.Round(outScaleX, 3),
                ScaleY = Math.Round(outScaleY, 3),
                FlipX = scl.X < 0,
                FlipY = scl.Y < 0,
                IsPixel = isPixelProp,
                Visible = o.Visible,
                Alpha = alphaVal,
                R = initR,
                G = initG,
                B = initB
            });
            props.Add(propDict);
        }

        if (props.Count == 0 && level.BackgroundImage is { Length: > 0 })
        {
            props.Add(new Dictionary<string, object>
            {
                ["name"] = "prop_bg",
                ["assetPath"] = $"stages/{slug}/background",
                ["position"] = new[] { 0.0, 0.0 },
                ["scale"] = new[] { 1.0, 1.0 },
                ["scroll"] = new[] { 1.0, 1.0 },
                ["zIndex"] = 0,
                ["alpha"] = 1.0
            });
        }
        else if (props.Count == 0 && level.LooseImages.Count > 0)
        {
            var firstBg = level.LooseImages.FirstOrDefault(kv => kv.Value is { Length: > 0 });
            if (firstBg.Value != null)
            {
                props.Add(new Dictionary<string, object>
                {
                    ["name"] = "prop_bg",
                    ["assetPath"] = $"stages/{slug}/loose/{ToSlug(firstBg.Key)}",
                    ["position"] = new[] { 0.0, 0.0 },
                    ["scale"] = new[] { 1.0, 1.0 },
                    ["scroll"] = new[] { 1.0, 1.0 },
                    ["zIndex"] = 0,
                    ["alpha"] = 1.0
                });
            }
        }

        int initCamIdx = level.Scene.Cameras.Count >= 2 ? 1 : 0;
        double baseZoom = level.Scene.Cameras.Count > 0
            ? Math.Round(Math.Clamp(1.0 / GetEffectiveCamScale(level.Scene.Cameras[initCamIdx]), 0.2, 6.0), 3)
            : 1.0;

        // Exact conversion: topLeft = pos * K - effOffset * avgScale; feet = (topLeftX + W/2, topLeftY + H)
        static double[] ToVSliceFeet(SceneObject? obj, (float OrigW, float OrigH, float EffOX, float EffOY, float AvgScale) m, float defX, float defY, float k)
        {
            if (obj == null || m.OrigW <= 0f) return new[] { Math.Round(defX * k, 1), Math.Round(defY * k, 1) };
            var pos = obj.GetPosition();
            float baseX = obj.Fixed ? pos.X * 1280f : pos.X * k;
            float baseY = obj.Fixed ? pos.Y * 720f : pos.Y * k;
            float topX = baseX - m.EffOX * m.AvgScale;
            float topY = baseY - m.EffOY * m.AvgScale;
            return new[]
            {
                Math.Round(topX + (m.OrigW * m.AvgScale) * 0.5f, 1),
                Math.Round(topY + (m.OrigH * m.AvgScale), 1)
            };
        }

        var bfFeet = ToVSliceFeet(playerObj, bfMetrics, 1485, 950, worldToVSlice);
        var dadFeet = ToVSliceFeet(oppObj, dadMetrics, 500, 950, worldToVSlice);
        var gfFeet = ToVSliceFeet(gfObj, gfMetrics, 1080, 850, worldToVSlice);

        var bfSf = playerObj?.GetScrollFactor() ?? new Vec2 { X = 1f, Y = 1f };
        var dadSf = oppObj?.GetScrollFactor() ?? new Vec2 { X = 1f, Y = 1f };
        var gfSf = gfObj?.GetScrollFactor() ?? new Vec2 { X = 1f, Y = 1f };

        WriteJson(zip, $"data/stages/{slug}.json", new
        {
            version = "1.0.0",
            name = songTitle,
            directory = "shared",
            cameraZoom = baseZoom,
            props,
            characters = new
            {
                dad = new { zIndex = oppObjIdx >= 0 ? oppObjIdx * 10 : 200, position = dadFeet, scroll = new[] { Math.Round(dadSf.X, 3), Math.Round(dadSf.Y, 3) }, cameraOffsets = new[] { 0, 0 } },
                bf = new { zIndex = playerObjIdx >= 0 ? playerObjIdx * 10 : 300, position = bfFeet, scroll = new[] { Math.Round(bfSf.X, 3), Math.Round(bfSf.Y, 3) }, cameraOffsets = new[] { 0, 0 } },
                gf = new { zIndex = gfObjIdx >= 0 ? gfObjIdx * 10 : 100, position = gfFeet, scroll = new[] { Math.Round(gfSf.X, 3), Math.Round(gfSf.Y, 3) }, cameraOffsets = new[] { 0, 0 } }
            }
        });
        return (bfFeet, dadFeet, gfFeet);
    }

    private static List<ExtractedFrame> ExtractAnimFrames(
        FnmmLevel level,
        FmlPageCache fmlPages,
        string sprName,
        int animIdx)
    {
        var result = new List<ExtractedFrame>();
        if (!level.Sprites.TryGetValue(sprName, out var pair))
        {
            if (animIdx == 0 && level.LooseImages.TryGetValue(sprName, out var looseBytes) && looseBytes is { Length: > 0 })
            {
                try
                {
                    var img = SixLabors.ImageSharp.Image.Load<Rgba32>(looseBytes);
                    result.Add(new ExtractedFrame { Image = img, OrigW = img.Width, OrigH = img.Height });
                }
                catch { }
            }
            return result;
        }
        var (def, rawFrames) = pair;
        if (animIdx < 0 || animIdx >= def.Data.Count) return result;
        var anim = def.Data[animIdx];

        if (level.Fml != null && level.Fml.Owns(sprName, rawFrames))
        {
            var rects = level.Fml.BuildFrameRects(sprName, animIdx);
            foreach (var r in rects)
            {
                var page = (r.Width > 0 && r.Height > 0 && r.AtlasIndex >= 0) ? fmlPages.GetPage(r.AtlasIndex) : null;
                if (page == null)
                {
                    // Preserve FML null/blank frames (e.g. fade-out end frames, empty intro/bars frames) as 1x1 transparent frames!
                    result.Add(new ExtractedFrame
                    {
                        Image = new Image<Rgba32>(1, 1),
                        TrimX = 0,
                        TrimY = 0,
                        OrigW = Math.Max(1, r.OrigWidth),
                        OrigH = Math.Max(1, r.OrigHeight),
                        DedupKey = "__blank__"
                    });
                    continue;
                }
                int rx = Math.Clamp(r.X, 0, Math.Max(0, page.Width - 1));
                int ry = Math.Clamp(r.Y, 0, Math.Max(0, page.Height - 1));
                int rw = Math.Clamp(r.Width, 1, page.Width - rx);
                int rh = Math.Clamp(r.Height, 1, page.Height - ry);
                var crop = page.Clone(ctx => ctx.Crop(new Rectangle(rx, ry, rw, rh)));
                result.Add(new ExtractedFrame
                {
                    Image = crop,
                    TrimX = r.TrimX,
                    TrimY = r.TrimY,
                    OrigW = r.OrigWidth > 0 ? r.OrigWidth : rw,
                    OrigH = r.OrigHeight > 0 ? r.OrigHeight : rh,
                    DedupKey = $"{r.AtlasIndex}:{rx},{ry},{rw},{rh}"
                });
            }
            return result;
        }

        int texIdx = anim.TextureIndex >= 0
            ? anim.TextureIndex
            : ((int)def.Type == 2 ? 0 : animIdx);
        byte[]? pngBytes = rawFrames.ElementAtOrDefault(texIdx);
        if ((pngBytes == null || pngBytes.Length == 0) && rawFrames.Count == 1)
            pngBytes = rawFrames[0];
        if (pngBytes == null || pngBytes.Length == 0) return result;

        try
        {
            using var strip = SixLabors.ImageSharp.Image.Load<Rgba32>(pngBytes);
            // Type 3 (icons) can ALSO be horizontal animated strips when num > 1 (matches SpriteAnimator.cs L235)!
            int num = Math.Max(1, anim.FrameCount);
            int fw = Math.Max(1, strip.Width / num);
            int fh = strip.Height;
            for (int fi = 0; fi < num; fi++)
            {
                int sx = Math.Min(strip.Width - 1, fi * fw);
                int cw = Math.Clamp(fw, 1, strip.Width - sx);
                var frameImg = strip.Clone(ctx => ctx.Crop(new Rectangle(sx, 0, cw, fh)));
                result.Add(TrimExtractedFrame(frameImg, cw, fh));
            }
        }
        catch { }

        return result;
    }

    /// <summary>
    /// Losslessly crops empty transparent borders from a frame while preserving OrigW/OrigH/TrimX/TrimY
    /// for Sparrow XML (frameX/frameY/frameWidth/frameHeight), cutting atlas area 50-75% with zero quality loss.
    /// </summary>
    private static ExtractedFrame TrimExtractedFrame(Image<Rgba32> img, int origW, int origH)
    {
        int w = img.Width, h = img.Height;
        int minX = w, minY = h, maxX = -1, maxY = -1;
        img.ProcessPixelRows(accessor =>
        {
            for (int y = 0; y < h; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (int x = 0; x < w; x++)
                {
                    if (row[x].A > 0)
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
        });

        if (maxX < minX || maxY < minY)
        {
            img.Dispose();
            return new ExtractedFrame { Image = new Image<Rgba32>(1, 1), TrimX = 0, TrimY = 0, OrigW = origW, OrigH = origH };
        }

        int tw = maxX - minX + 1;
        int th = maxY - minY + 1;
        if (minX == 0 && minY == 0 && tw == w && th == h)
            return new ExtractedFrame { Image = img, TrimX = 0, TrimY = 0, OrigW = origW, OrigH = origH };

        var cropped = img.Clone(ctx => ctx.Crop(new Rectangle(minX, minY, tw, th)));
        img.Dispose();
        return new ExtractedFrame { Image = cropped, TrimX = minX, TrimY = minY, OrigW = origW, OrigH = origH };
    }

    private sealed class AtlasBlock
    {
        public string Key { get; set; } = "";
        public Image<Rgba32> Image { get; set; } = null!;
        public List<(string Prefix, int FrameIdx, string SubName, ExtractedFrame Frame)> Refs { get; } = new();
    }

    private sealed class AtlasShelf
    {
        public int Y;
        public int Height;
        public int CurX;
    }

    private sealed class AtlasPageLayout
    {
        public List<AtlasShelf> Shelves { get; } = new();
        public List<(AtlasBlock Block, int X, int Y)> Placed { get; } = new();
        public int NextY;
        public int Width = 1;
        public int Height = 1;
    }

    private sealed class MultiPagePackResult
    {
        public List<(byte[] PngBytes, string XmlText)> Pages { get; } = new();
        public float Downscale { get; set; } = 1f;
        public Dictionary<string, int> AnimAssignedPage { get; } = new(StringComparer.Ordinal);
        public List<(string Name, int PageIdx)> ExtraPageAnchors { get; } = new();
    }

    private static void ScaleAtlasBlocks(List<AtlasBlock> blocks, float ratio, bool isPixelArt)
    {
        var sampler = isPixelArt ? KnownResamplers.NearestNeighbor : KnownResamplers.Lanczos3;
        foreach (var b in blocks)
        {
            int nw = Math.Max(1, (int)Math.Round(b.Image.Width * ratio));
            int nh = Math.Max(1, (int)Math.Round(b.Image.Height * ratio));
            b.Image.Mutate(ctx => ctx.Resize(nw, nh, sampler));
            foreach (var r in b.Refs)
            {
                r.Frame.OrigW = Math.Max(1, (int)Math.Round(r.Frame.OrigW * ratio));
                r.Frame.OrigH = Math.Max(1, (int)Math.Round(r.Frame.OrigH * ratio));
                r.Frame.TrimX = (int)Math.Round(r.Frame.TrimX * ratio);
                r.Frame.TrimY = (int)Math.Round(r.Frame.TrimY * ratio);
            }
        }
    }

    private static List<AtlasPageLayout> LayoutBlocksAcrossPages(List<AtlasBlock> blocks, int maxDim)
    {
        const int pad = 2;
        var sorted = blocks
            .OrderByDescending(b => b.Image.Height)
            .ThenByDescending(b => b.Image.Width)
            .ToList();
        var pages = new List<AtlasPageLayout>();

        foreach (var b in sorted)
        {
            int w = Math.Clamp(b.Image.Width, 1, maxDim);
            int h = Math.Clamp(b.Image.Height, 1, maxDim);

            AtlasPageLayout? bestPage = null;
            AtlasShelf? bestShelf = null;
            int bestWaste = int.MaxValue;

            foreach (var page in pages)
            {
                foreach (var shelf in page.Shelves)
                {
                    if (h <= shelf.Height && shelf.CurX + w <= maxDim)
                    {
                        int waste = shelf.Height - h;
                        if (waste < bestWaste)
                        {
                            bestWaste = waste;
                            bestPage = page;
                            bestShelf = shelf;
                            if (waste == 0) break;
                        }
                    }
                }
                if (bestWaste == 0) break;
            }

            if (bestPage != null && bestShelf != null)
            {
                int px = bestShelf.CurX;
                int py = bestShelf.Y;
                bestPage.Placed.Add((b, px, py));
                bestPage.Width = Math.Max(bestPage.Width, px + w);
                bestPage.Height = Math.Max(bestPage.Height, py + h);
                bestShelf.CurX = px + w + pad;
                continue;
            }

            AtlasPageLayout? newShelfPage = null;
            foreach (var page in pages)
            {
                if (page.NextY + h <= maxDim)
                {
                    newShelfPage = page;
                    break;
                }
            }
            if (newShelfPage == null)
            {
                newShelfPage = new AtlasPageLayout();
                pages.Add(newShelfPage);
            }

            int sy = newShelfPage.NextY;
            var ns = new AtlasShelf { Y = sy, Height = h, CurX = w + pad };
            newShelfPage.Shelves.Add(ns);
            newShelfPage.NextY = sy + h + pad;
            newShelfPage.Placed.Add((b, 0, sy));
            newShelfPage.Width = Math.Max(newShelfPage.Width, w);
            newShelfPage.Height = Math.Max(newShelfPage.Height, sy + h);
        }

        if (pages.Count == 0) pages.Add(new AtlasPageLayout());
        return pages;
    }

    private static MultiPagePackResult PackFramesAcrossPages(
        Func<int, string> getImageFileName,
        List<(string Prefix, List<ExtractedFrame> Frames)> groups,
        int maxDim,
        int maxPages,
        bool isPixelArt,
        bool addMultiSparrowAnchors)
    {
        var blocks = new List<AtlasBlock>();
        var blockMap = new Dictionary<string, AtlasBlock>(StringComparer.Ordinal);
        int uniqueCounter = 0;

        foreach (var (prefix, frames) in groups)
        {
            for (int fi = 0; fi < frames.Count; fi++)
            {
                var f = frames[fi];
                string key = !string.IsNullOrEmpty(f.DedupKey) ? f.DedupKey : $"__u_{uniqueCounter++}";
                if (!blockMap.TryGetValue(key, out var block))
                {
                    block = new AtlasBlock { Key = key, Image = f.Image };
                    blockMap[key] = block;
                    blocks.Add(block);
                }
                block.Refs.Add((prefix, fi, $"{prefix}_{fi:D4}", f));
            }
        }

        float totalDownscale = 1f;
        if (blocks.Count > 0)
        {
            int maxSingle = 1;
            foreach (var b in blocks)
            {
                if (b.Image.Width > maxSingle) maxSingle = b.Image.Width;
                if (b.Image.Height > maxSingle) maxSingle = b.Image.Height;
            }
            if (maxSingle > maxDim)
            {
                float s = Math.Min(0.999f, (float)maxDim / maxSingle);
                ScaleAtlasBlocks(blocks, s, isPixelArt);
                totalDownscale *= s;
                var clampSampler = isPixelArt ? KnownResamplers.NearestNeighbor : KnownResamplers.Lanczos3;
                foreach (var b in blocks)
                {
                    if (b.Image.Width > maxDim || b.Image.Height > maxDim)
                        b.Image.Mutate(ctx => ctx.Resize(Math.Min(b.Image.Width, maxDim), Math.Min(b.Image.Height, maxDim), clampSampler));
                }
            }
        }

        var pageLayouts = LayoutBlocksAcrossPages(blocks, maxDim);
        for (int attempt = 0; attempt < 10 && pageLayouts.Count > maxPages; attempt++)
        {
            float ratio = Math.Clamp(MathF.Sqrt((float)maxPages / pageLayouts.Count) * 0.94f, 0.35f, 0.92f);
            ScaleAtlasBlocks(blocks, ratio, isPixelArt);
            totalDownscale *= ratio;
            pageLayouts = LayoutBlocksAcrossPages(blocks, maxDim);
        }

        var result = new MultiPagePackResult { Downscale = totalDownscale };

        // Map which animations reference which extra pages for MultiSparrowCharacter.hx
        var pageNeedsAnchor = new Dictionary<int, string>();
        if (addMultiSparrowAnchors && pageLayouts.Count > 1)
        {
            var animPages = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            for (int pi = 0; pi < pageLayouts.Count; pi++)
            {
                foreach (var (block, _, _) in pageLayouts[pi].Placed)
                {
                    foreach (var r in block.Refs)
                    {
                        if (!animPages.TryGetValue(r.Prefix, out var pset))
                        {
                            pset = new HashSet<int>();
                            animPages[r.Prefix] = pset;
                        }
                        pset.Add(pi);
                    }
                }
            }
            var coveredPages = new HashSet<int> { 0 };
            foreach (var (prefix, _) in groups)
            {
                if (!animPages.TryGetValue(prefix, out var pset)) continue;
                int chosen = -1;
                foreach (int pi in pset.OrderBy(x => x))
                {
                    if (pi > 0 && !coveredPages.Contains(pi)) { chosen = pi; break; }
                }
                if (chosen < 0)
                {
                    foreach (int pi in pset.OrderBy(x => x))
                    {
                        if (pi > 0) { chosen = pi; break; }
                    }
                }
                if (chosen > 0)
                {
                    result.AnimAssignedPage[prefix] = chosen;
                    coveredPages.Add(chosen);
                }
            }
            for (int pi = 1; pi < pageLayouts.Count; pi++)
            {
                if (!coveredPages.Contains(pi))
                {
                    string anchorName = $"__page_{pi}";
                    pageNeedsAnchor[pi] = anchorName;
                    result.ExtraPageAnchors.Add((anchorName, pi));
                }
            }
        }

        for (int pi = 0; pi < pageLayouts.Count; pi++)
        {
            var layout = pageLayouts[pi];
            int aw = Math.Clamp(layout.Width, 1, maxDim);
            int ah = Math.Clamp(layout.Height, 1, maxDim);
            string imgName = getImageFileName(pi);

            using var atlas = new Image<Rgba32>(aw, ah);
            var xml = new StringBuilder();
            xml.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            xml.AppendLine($"<TextureAtlas imagePath=\"{EscapeXml(imgName)}\">");

            foreach (var (block, x, y) in layout.Placed)
            {
                if (x >= aw || y >= ah) continue;
                atlas.Mutate(ctx => ctx.DrawImage(block.Image, new Point(x, y), 1f));
                int bw = Math.Min(block.Image.Width, aw - x);
                int bh = Math.Min(block.Image.Height, ah - y);
                foreach (var r in block.Refs)
                {
                    xml.Append("  <SubTexture name=\"").Append(EscapeXml(r.SubName))
                       .Append("\" x=\"").Append(x)
                       .Append("\" y=\"").Append(y)
                       .Append("\" width=\"").Append(bw)
                       .Append("\" height=\"").Append(bh)
                       .Append("\" frameX=\"").Append(-r.Frame.TrimX)
                       .Append("\" frameY=\"").Append(-r.Frame.TrimY)
                       .Append("\" frameWidth=\"").Append(r.Frame.OrigW)
                       .Append("\" frameHeight=\"").Append(r.Frame.OrigH)
                       .AppendLine("\"/>");
                }
            }

            if (pageNeedsAnchor.TryGetValue(pi, out var anchorName))
            {
                xml.Append("  <SubTexture name=\"").Append(EscapeXml($"{anchorName}_0000"))
                   .AppendLine("\" x=\"0\" y=\"0\" width=\"1\" height=\"1\" frameX=\"0\" frameY=\"0\" frameWidth=\"1\" frameHeight=\"1\"/>");
            }

            xml.AppendLine("</TextureAtlas>");
            using var pngMs = new MemoryStream();
            atlas.SaveAsPng(pngMs, FastLosslessPngEncoder);
            result.Pages.Add((pngMs.ToArray(), xml.ToString()));
        }

        return result;
    }

    private static int GuessCameraCharacter(FnmmLevel level, int camIdx, SceneObject? playerObj, SceneObject? oppObj)
    {
        if (camIdx < 0 || camIdx >= level.Scene.Cameras.Count) return 0;
        if (playerObj == null && oppObj == null) return 0;
        if (playerObj == null) return 1;
        if (oppObj == null) return 0;

        var cam = level.Scene.Cameras[camIdx];
        var pPos = playerObj.GetPosition();
        var oPos = oppObj.GetPosition();
        float dp = MathF.Pow(cam.X - pPos.X, 2) + MathF.Pow(cam.Y - pPos.Y, 2);
        float do2 = MathF.Pow(cam.X - oPos.X, 2) + MathF.Pow(cam.Y - oPos.Y, 2);
        return dp <= do2 ? 0 : 1;
    }

    private static void EmitVSliceAction(
        FnmmLevel level,
        string slug,
        List<object> chartEvents,
        Dictionary<int, (string Kind, string Name, float OrigW, float OrigH, float EffOX, float EffOY, float AnimScale, float AtlasDownscale)> objTargets,
        Dictionary<(int ObjIdx, string SprName), SwapCharInfo> charSwaps,
        Dictionary<string, SwapCharInfo> sprToCharInfo,
        Dictionary<string, SwapPropInfo> swapPropAssets,
        Dictionary<string, string> barIconIds,
        Dictionary<int, (Vec2 Pos, Vec2 Scale)> curObjTransform,
        Dictionary<int, string> curObjSprite,
        SceneObject? playerObj,
        SceneObject? oppObj,
        float bpm,
        float worldToVSlice,
        double tMs,
        EventAction act,
        int depth,
        ref float lastCamScale,
        bool skipCameraSetZoom = false)
    {
        if (act == null || string.IsNullOrEmpty(act.Type) || depth > 3) return;
        var p = act.Props;

        if (act.Type == "RunActionPack")
        {
            int packIdx = (int)(p.ActionPack ?? p.Target ?? -1f);
            if (packIdx >= 0 && packIdx < level.Events.ActionPacks.Count)
            {
                var packActs = level.Events.ActionPacks[packIdx].Actions;
                bool packHasZoom = skipCameraSetZoom || packActs.Any(a => a.Type == "CameraZoom");
                foreach (var sub in packActs)
                    EmitVSliceAction(level, slug, chartEvents, objTargets, charSwaps, sprToCharInfo, swapPropAssets, barIconIds, curObjTransform, curObjSprite, playerObj, oppObj, bpm, worldToVSlice, tMs, sub, depth + 1, ref lastCamScale, packHasZoom);
            }
            return;
        }

        if (act.Type == "CameraSet")
        {
            if (string.Equals(p.Mode, "auto", StringComparison.OrdinalIgnoreCase))
                return;

            int camIdx = Math.Clamp((int)Math.Round(p.Target ?? 0f), 0, Math.Max(0, level.Scene.Cameras.Count - 1));
            float durSec = ResolveActionDuration(p, bpm, 0.5f);
            bool isInstant = durSec <= 0.01f;
            int steps = Math.Clamp((int)Math.Round(durSec / (15f / bpm)), 1, 64);
            var (camEase, camEaseDir) = isInstant
                ? ("INSTANT", (string?)null)
                : (string.IsNullOrEmpty(p.EasingType) || p.EasingType == "default"
                    ? ("CLASSIC", (string?)null)
                    : SplitVSliceEase(p.EasingType));

            if (camIdx >= 0 && camIdx < level.Scene.Cameras.Count)
            {
                var cam = level.Scene.Cameras[camIdx];
                chartEvents.Add(new
                {
                    t = tMs,
                    e = "FocusCamera",
                    v = new
                    {
                        @char = -1,
                        x = Math.Round(cam.X * worldToVSlice, 1),
                        y = Math.Round(cam.Y * worldToVSlice, 1),
                        duration = camEase == "CLASSIC" ? 4 : steps,
                        ease = camEase,
                        easeDir = camEaseDir
                    }
                });
                // Only emit ZoomCamera from CameraSet if the camera preset's effective Scale actually changed,
                // so panning between two cameras with the same Scale never overrides an active CameraZoom!
                float camEffScale = GetEffectiveCamScale(cam);
                if (!skipCameraSetZoom && MathF.Abs(camEffScale - lastCamScale) > 0.01f)
                {
                    lastCamScale = camEffScale;
                    var (zEase, zEaseDir) = isInstant ? ("INSTANT", (string?)null) : SplitVSliceEase(p.EasingType);
                    chartEvents.Add(new
                    {
                        t = tMs,
                        e = "ZoomCamera",
                        v = new
                        {
                            zoom = Math.Round(Math.Clamp(1.0 / camEffScale, 0.2, 6.0), 3),
                            duration = steps,
                            mode = "direct",
                            ease = zEase,
                            easeDir = zEaseDir
                        }
                    });
                }
            }
            else
            {
                int targetChar = GuessCameraCharacter(level, camIdx, playerObj, oppObj);
                chartEvents.Add(new { t = tMs, e = "FocusCamera", v = new { @char = targetChar, duration = camEase == "CLASSIC" ? 4 : steps, ease = camEase, easeDir = camEaseDir } });
            }
            return;
        }

        if (act.Type == "CameraZoom")
        {
            float zv = Math.Max(0.1f, p.ValueFloat ?? 1f);
            float effectiveScale = Math.Max(0.1f, lastCamScale * zv);
            double vsliceZoom = Math.Round(Math.Clamp(1.0 / effectiveScale, 0.2, 6.0), 3);
            float durSec = ResolveActionDuration(p, bpm, 0f);
            bool isInstant = durSec <= 0.01f;
            int steps = Math.Clamp((int)Math.Round(durSec / (15f / bpm)), 1, 64);
            var (zEase, zEaseDir) = isInstant ? ("INSTANT", (string?)null) : SplitVSliceEase(p.EasingType);
            chartEvents.Add(new
            {
                t = tMs,
                e = "ZoomCamera",
                v = new { zoom = vsliceZoom, duration = steps, mode = "direct", ease = zEase, easeDir = zEaseDir }
            });
            return;
        }

        int objIdx = (int)(p.Object ?? -1f);
        objTargets.TryGetValue(objIdx, out var target);
        string tKind = target.Kind ?? "";
        string tName = target.Name ?? "";

        switch (act.Type)
        {
            case "ObjectVisibilitySet":
                if (!string.IsNullOrEmpty(tKind))
                    chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "vis", tKind, tName, val = p.Value ?? p.VisibleBool ?? true } });
                break;

            case "ObjectOpacitySet":
                if (!string.IsNullOrEmpty(tKind))
                {
                    float alpha = ReadOpacityValue(p);
                    float dur = ResolveActionDuration(p, bpm, 0f);
                    chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "alpha", tKind, tName, val = Math.Round(alpha, 3), dur = Math.Round(dur, 3), ease = MapVSliceEase(p.EasingType) } });
                }
                break;

            case "ObjectAnimationSet":
                if (!string.IsNullOrEmpty(tKind))
                {
                    int ai = Math.Max(0, (int)(p.Anim ?? 0f));
                    string animName = (tKind == "prop" || tKind == "hud")
                        ? (ai == 0 ? "idle" : $"anim_{ai}")
                        : (ai < CharAnimNames.Length ? CharAnimNames[ai] : $"extra_{ai}");
                    bool holdLast = false;
                    int origDance = 1;
                    double minHold = 0.0;
                    string activeSprName = curObjSprite.TryGetValue(objIdx, out var cs) && !string.IsNullOrWhiteSpace(cs)
                        ? cs
                        : (objIdx >= 0 && objIdx < level.Scene.Objects.Count ? level.Scene.Objects[objIdx].Spr : "");
                    if (!string.IsNullOrWhiteSpace(activeSprName) &&
                        level.Sprites.TryGetValue(activeSprName, out var animSpr))
                    {
                        if (animSpr.Def.Data.Count > 0)
                            origDance = animSpr.Def.Data[0].Loop ? 1 : 0;
                        if (ai < animSpr.Def.Data.Count)
                        {
                            var ad = animSpr.Def.Data[ai];
                            holdLast = !ad.Loop;
                            if (!holdLast && ai > 0)
                            {
                                int fc = Math.Max(1, ad.FrameCount);
                                float aFps = ad.SpdFps
                                    ? Math.Clamp(ad.Spd, 1f, 120f)
                                    : Math.Clamp(fc / (Math.Max(0.05f, ad.Spd) * (60f / Math.Max(1f, bpm))), 4f, 120f);
                                float animDur = fc / Math.Max(1f, aFps);
                                float singHold = Math.Max(0.5f, 60f / Math.Max(1f, bpm));
                                minHold = Math.Round(Math.Max(singHold, animDur), 3);
                            }
                        }
                    }
                    chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "anim", tKind, tName, anim = animName, holdLast, origDance, minHold } });
                }
                break;

            case "ObjectBlendColor":
                if (!string.IsNullOrEmpty(tKind))
                {
                    int r = Math.Clamp((int)Math.Round(p.ColorR ?? 255f), 0, 255);
                    int g = Math.Clamp((int)Math.Round(p.ColorG ?? 255f), 0, 255);
                    int b = Math.Clamp((int)Math.Round(p.ColorB ?? 255f), 0, 255);
                    chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "tint", tKind, tName, r, g, b } });
                }
                break;

            case "ObjectTransformSet":
            case "ObjectPositionSet":
                if (!string.IsNullOrEmpty(tKind) && objIdx >= 0 && objIdx < level.Scene.Objects.Count)
                {
                    var scObj = level.Scene.Objects[objIdx];
                    if (scObj.Transform is { Count: > 0 })
                    {
                        int ti = Math.Clamp((int)(p.Transform ?? p.Position ?? 0f), 0, scObj.Transform.Count - 1);
                        var tr = scObj.Transform[ti];
                        curObjTransform[objIdx] = (tr.Position, tr.Scale);
                        float dur = ResolveActionDuration(p, bpm, 0f);
                        bool isCharTarget = tKind == "bf" || tKind == "dad" || tKind == "gf" || tKind == "extraChar";
                        string curSpr = curObjSprite.TryGetValue(objIdx, out var spn) && !string.IsNullOrWhiteSpace(spn) ? spn : scObj.Spr;
                        if (isCharTarget)
                        {
                            float baseX = scObj.Fixed ? tr.Position.X * 1280f : tr.Position.X * worldToVSlice;
                            float baseY = scObj.Fixed ? tr.Position.Y * 720f : tr.Position.Y * worldToVSlice;
                            var initScl = scObj.GetScale();
                            float initMagX = Math.Max(0.01f, Math.Abs(initScl.X));
                            float initMagY = Math.Max(0.01f, Math.Abs(initScl.Y));
                            float ratioX = Math.Clamp(Math.Abs(tr.Scale.X) / initMagX, 0.05f, 10f);
                            float ratioY = Math.Clamp(Math.Abs(tr.Scale.Y) / initMagY, 0.05f, 10f);
                            SwapCharInfo? curCi = null;
                            if (!charSwaps.TryGetValue((objIdx, curSpr), out curCi))
                                sprToCharInfo.TryGetValue(curSpr, out curCi);
                            float useOrigW = curCi != null && curCi.OrigW > 0f ? curCi.OrigW : target.OrigW;
                            float useOrigH = curCi != null && curCi.OrigH > 0f ? curCi.OrigH : target.OrigH;
                            float useEffOX = curCi != null && curCi.OrigW > 0f ? curCi.EffOX : target.EffOX;
                            float useEffOY = curCi != null && curCi.OrigW > 0f ? curCi.EffOY : target.EffOY;
                            float baseAvgScl = curCi != null && curCi.AvgScale > 0f
                                ? curCi.AvgScale
                                : (((initMagX + initMagY) * 0.5f) * worldToVSlice);
                            float effAvgScl = baseAvgScl * ((ratioX + ratioY) * 0.5f);
                            float topX = baseX - useEffOX * effAvgScl;
                            float topY = baseY - useEffOY * effAvgScl;
                            double fx = Math.Round(topX + (useOrigW * effAvgScl) * 0.5f, 1);
                            double fy = Math.Round(topY + (useOrigH * effAvgScl), 1);
                            chartEvents.Add(new
                            {
                                t = tMs,
                                e = "FmmEvent",
                                v = new
                                {
                                    kind = "move",
                                    tKind,
                                    tName,
                                    isChar = true,
                                    fx,
                                    fy,
                                    sMulX = Math.Round(ratioX, 3),
                                    sMulY = Math.Round(ratioY, 3),
                                    flipY = tr.Scale.Y < 0,
                                    dur = Math.Round(dur, 3),
                                    ease = MapVSliceEase(p.Interpolation ?? p.EasingType)
                                }
                            });
                        }
                        else
                        {
                            float useAnimScale = target.AnimScale;
                            float useDownscale = target.AtlasDownscale;
                            float useEffOX = target.EffOX;
                            float useEffOY = target.EffOY;
                            if (!string.Equals(curSpr, scObj.Spr, StringComparison.OrdinalIgnoreCase) &&
                                swapPropAssets.TryGetValue(curSpr, out var curPi))
                            {
                                useAnimScale = curPi.AnimScale;
                                useDownscale = curPi.AtlasDownscale;
                                useEffOX = tr.Scale.X < 0 ? (curPi.OrigW - curPi.AnimOffX) : curPi.AnimOffX;
                                useEffOY = tr.Scale.Y < 0 ? (curPi.OrigH - curPi.AnimOffY) : curPi.AnimOffY;
                            }
                            float vsScaleX = Math.Abs(tr.Scale.X) * useAnimScale * worldToVSlice;
                            float vsScaleY = Math.Abs(tr.Scale.Y) * useAnimScale * worldToVSlice;
                            float outSx = vsScaleX / Math.Max(0.05f, useDownscale);
                            float outSy = vsScaleY / Math.Max(0.05f, useDownscale);
                            bool isNormFixed = scObj.Fixed && MathF.Abs(tr.Position.X) <= 20f && MathF.Abs(tr.Position.Y) <= 20f;
                            float baseX = isNormFixed ? tr.Position.X * 1280f : tr.Position.X * worldToVSlice;
                            float baseY = isNormFixed ? tr.Position.Y * 720f : tr.Position.Y * worldToVSlice;
                            float vsX = baseX - useEffOX * vsScaleX;
                            float vsY = baseY - useEffOY * vsScaleY;
                            chartEvents.Add(new
                            {
                                t = tMs,
                                e = "FmmEvent",
                                v = new
                                {
                                    kind = "move",
                                    tKind,
                                    tName,
                                    isChar = false,
                                    x = Math.Round(vsX, 1),
                                    y = Math.Round(vsY, 1),
                                    sx = Math.Round(outSx, 3),
                                    sy = Math.Round(outSy, 3),
                                    flipX = tr.Scale.X < 0,
                                    flipY = tr.Scale.Y < 0,
                                    dur = Math.Round(dur, 3),
                                    ease = MapVSliceEase(p.Interpolation ?? p.EasingType)
                                }
                            });
                        }
                    }
                }
                break;

            case "ScreenFlash":
            {
                int r = Math.Clamp((int)Math.Round(p.ColorR ?? 255f), 0, 255);
                int g = Math.Clamp((int)Math.Round(p.ColorG ?? 255f), 0, 255);
                int b = Math.Clamp((int)Math.Round(p.ColorB ?? 255f), 0, 255);
                int a = Math.Clamp((int)Math.Round((p.Alpha ?? 0.5f) * 255f), 1, 255);
                float dur = Math.Clamp(ResolveActionDuration(p, bpm, 0.25f), 0.05f, 4f);
                chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "flash", r, g, b, a, dur = Math.Round(dur, 3) } });
                break;
            }

            case "CameraShake":
            {
                float strength = Math.Clamp((p.Strength ?? 10f) / 1000f, 0.002f, 0.06f);
                float dur;
                if (p.Delay.HasValue || p.Shakes.HasValue)
                {
                    float delay = p.Delay ?? 0.05f;
                    if ((p.TimeUnit ?? "seconds") == "beats") delay *= 60f / Math.Max(1f, bpm);
                    dur = Math.Clamp(delay * Math.Max(1f, p.Shakes ?? 3f), 0.05f, 4f);
                }
                else
                {
                    dur = Math.Clamp(ResolveActionDuration(p, bpm, 0.25f), 0.05f, 4f);
                }
                chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "shake", intensity = Math.Round(strength, 4), dur = Math.Round(dur, 3) } });
                break;
            }

            case "PlayerHealth":
            {
                float delta = (p.ValueFloat ?? 0f) / 15f; // FMM 0..30 -> FNF 0..2
                float minH = p.MinHealth.HasValue ? Math.Clamp(p.MinHealth.Value / 15f, 0f, 2f) : 0f;
                string op = p.Operation ?? "remove";
                chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "health", op, val = Math.Round(delta, 3), minH = Math.Round(minH, 3) } });
                break;
            }

            case "GUI":
                chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "gui", val = p.Value ?? p.VisibleBool ?? true } });
                break;

            case "BarIconChange":
            {
                int slot = (int)Math.Round(p.Target ?? 0f);
                string sprKey = string.IsNullOrWhiteSpace(p.Sprite) ? "" : p.Sprite.ToLowerInvariant();
                if (!barIconIds.TryGetValue(sprKey, out var icId))
                    icId = string.IsNullOrEmpty(sprKey) ? $"{slug}-ic-empty" : $"{slug}-ic-{ToSlug(p.Sprite!)}";
                chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "icon", slot, id = icId } });
                break;
            }

            case "ObjectChartChange":
                if (!string.IsNullOrEmpty(tKind))
                {
                    int newSl = (int)Math.Round(p.StrumLine ?? -1f);
                    chartEvents.Add(new { t = tMs, e = "FmmEvent", v = new { kind = "chartChange", tKind, tName, sl = newSl } });
                }
                break;

            case "ObjectSpriteSet":
                if (!string.IsNullOrWhiteSpace(p.Sprite) && objIdx >= 0 && objIdx < level.Scene.Objects.Count)
                {
                    curObjSprite[objIdx] = p.Sprite;
                    var scObj = level.Scene.Objects[objIdx];
                    var (curPos, curScl) = curObjTransform.TryGetValue(objIdx, out var ct)
                        ? ct
                        : (scObj.GetPosition(), scObj.GetScale());

                    if (tKind == "bf" || tKind == "dad" || tKind == "gf" || tKind == "extraChar")
                    {
                        SwapCharInfo? swapInfo = null;
                        foreach (var kv in charSwaps)
                        {
                            if (kv.Key.ObjIdx == objIdx && string.Equals(kv.Key.SprName, p.Sprite, StringComparison.OrdinalIgnoreCase))
                            {
                                swapInfo = kv.Value;
                                break;
                            }
                        }
                        if (swapInfo == null)
                            sprToCharInfo.TryGetValue(p.Sprite, out swapInfo);

                        if (swapInfo != null)
                        {
                            // Exact FMM SpriteAnimator anchor -> V-Slice feet conversion so swapped sprite
                            // lands on the EXACT same FMM anchor position as the main sprite!
                            float baseX = scObj.Fixed ? curPos.X * 1280f : curPos.X * worldToVSlice;
                            float baseY = scObj.Fixed ? curPos.Y * 720f : curPos.Y * worldToVSlice;
                            float topX = baseX - swapInfo.EffOX * swapInfo.AvgScale;
                            float topY = baseY - swapInfo.EffOY * swapInfo.AvgScale;
                            double fx = Math.Round(topX + (swapInfo.OrigW * swapInfo.AvgScale) * 0.5f, 1);
                            double fy = Math.Round(topY + (swapInfo.OrigH * swapInfo.AvgScale), 1);

                            chartEvents.Add(new
                            {
                                t = tMs,
                                e = "FmmEvent",
                                v = new { kind = "swapChar", tKind, tName, charId = swapInfo.CharId, fx, fy }
                            });
                        }
                    }
                    else if ((tKind == "prop" || tKind == "hud") &&
                        swapPropAssets.TryGetValue(p.Sprite, out var propInfo))
                    {
                        float vsScaleX = Math.Abs(curScl.X) * propInfo.AnimScale * worldToVSlice;
                        float vsScaleY = Math.Abs(curScl.Y) * propInfo.AnimScale * worldToVSlice;
                        float effOX = curScl.X < 0 ? (propInfo.OrigW - propInfo.AnimOffX) : propInfo.AnimOffX;
                        float effOY = curScl.Y < 0 ? (propInfo.OrigH - propInfo.AnimOffY) : propInfo.AnimOffY;
                        bool isNormFixed = scObj.Fixed && MathF.Abs(curPos.X) <= 20f && MathF.Abs(curPos.Y) <= 20f;
                        float baseX = isNormFixed ? curPos.X * 1280f : curPos.X * worldToVSlice;
                        float baseY = isNormFixed ? curPos.Y * 720f : curPos.Y * worldToVSlice;
                        float vsX = baseX - effOX * vsScaleX;
                        float vsY = baseY - effOY * vsScaleY;
                        float outScaleX = vsScaleX / Math.Max(0.05f, propInfo.AtlasDownscale);
                        float outScaleY = vsScaleY / Math.Max(0.05f, propInfo.AtlasDownscale);
                        bool isPix = propInfo.IsPixel;

                        chartEvents.Add(new
                        {
                            t = tMs,
                            e = "FmmEvent",
                            v = new
                            {
                                kind = "swapProp",
                                tKind,
                                tName,
                                asset = propInfo.AssetPath,
                                extraAssets = propInfo.ExtraAssetPaths.Count > 0 ? propInfo.ExtraAssetPaths : null,
                                isAnim = propInfo.IsAnim,
                                x = Math.Round(vsX, 1),
                                y = Math.Round(vsY, 1),
                                sx = Math.Round(outScaleX, 3),
                                sy = Math.Round(outScaleY, 3),
                                flipX = curScl.X < 0,
                                flipY = curScl.Y < 0,
                                isPixel = isPix,
                                anims = propInfo.Anims.Select(a => new { name = a.Name, prefix = a.Prefix, fps = a.Fps, looped = a.Looped }).ToList()
                            }
                        });
                    }
                }
                break;
        }
    }

    private static IEnumerable<EventAction> EnumerateAllActions(FnmmLevel level)
    {
        foreach (var ev in level.Events.Events)
            foreach (var a in ev.Actions)
                yield return a;
        foreach (var pack in level.Events.ActionPacks)
            foreach (var a in pack.Actions)
                yield return a;
    }

    private static float ReadOpacityValue(EventActionProps p)
    {
        float? raw = p.ValueFloat;
        if (!raw.HasValue && p.ValueRaw.HasValue && p.ValueRaw.Value.ValueKind == JsonValueKind.String &&
            float.TryParse(p.ValueRaw.Value.GetString(), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float parsedVal))
        {
            raw = parsedVal;
        }
        raw ??= p.Alpha;
        if (!raw.HasValue && p.Extra != null)
        {
            foreach (var key in new[] { "opacity", "valueFloat", "alpha", "value" })
            {
                if (p.Extra.TryGetValue(key, out var el))
                {
                    if (el.ValueKind == JsonValueKind.Number) { raw = (float)el.GetDouble(); break; }
                    if (el.ValueKind == JsonValueKind.String &&
                        float.TryParse(el.GetString(), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out float pf))
                    { raw = pf; break; }
                }
            }
        }
        float val = raw ?? 1f;
        if (val > 1.001f) val /= 100f;
        return Math.Clamp(val, 0f, 1f);
    }

    private static float ResolveActionDuration(EventActionProps p, float bpm, float defSec)
    {
        float d = p.TransitionTime ?? p.Duration ?? defSec;
        if (d < 0f) d = defSec;
        if ((p.TransitionTimeUnit ?? p.TimeUnit ?? "seconds") == "beats")
            d *= 60f / Math.Max(1f, bpm);
        return Math.Max(0f, d);
    }

    private static string ToPascalId(string slug)
    {
        var sb = new StringBuilder();
        bool upperNext = true;
        foreach (char c in slug)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(upperNext ? char.ToUpperInvariant(c) : c);
                upperNext = false;
            }
            else upperNext = true;
        }
        if (sb.Length == 0) return "FmmSong";
        if (char.IsDigit(sb[0])) sb.Insert(0, "Stage");
        return sb.ToString();
    }

    private static string EscHx(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        return s.Replace("\\", "\\\\").Replace("'", "\\'").Replace("\r", "").Replace("\n", "\\n");
    }

    private static string SerializeToHaxe(object? val)
    {
        if (val == null) return "null";
        if (val is bool b) return b ? "true" : "false";
        if (val is string s) return $"'{EscHx(s)}'";
        if (val is int or long or short or byte) return Convert.ToString(val, System.Globalization.CultureInfo.InvariantCulture) ?? "0";
        if (val is float f) return f.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (val is double d) return d.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (val is decimal dec) return dec.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (val is System.Collections.IEnumerable seq and not System.Collections.IDictionary)
        {
            var items = new List<string>();
            foreach (var item in seq) items.Add(SerializeToHaxe(item));
            return "[" + string.Join(", ", items) + "]";
        }
        if (val is System.Collections.IDictionary dict)
        {
            var pairs = new List<string>();
            foreach (System.Collections.DictionaryEntry de in dict)
                pairs.Add($"{de.Key}: {SerializeToHaxe(de.Value)}");
            return "{ " + string.Join(", ", pairs) + " }";
        }
        var props = val.GetType().GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
        var fields = new List<string>();
        foreach (var pr in props)
        {
            var pv = pr.GetValue(val);
            if (pv == null) continue;
            fields.Add($"{pr.Name}: {SerializeToHaxe(pv)}");
        }
        return "{ " + string.Join(", ", fields) + " }";
    }

    private static float GetPackHealthEffect(FnmmEvents? events, int packIndex, HashSet<int> visited)
    {
        if (events == null || packIndex < 0 || packIndex >= events.ActionPacks.Count) return 0f;
        if (!visited.Add(packIndex)) return 0f;
        float net = 0f;
        foreach (var action in events.ActionPacks[packIndex].Actions)
        {
            if (action.Type == "PlayerHealth")
            {
                float val = (action.Props.ValueFloat ?? 0f) / 30f;
                net += (action.Props.Operation ?? "remove") switch
                {
                    "add" => val,
                    "set" => val - 0.5f,
                    _ => -val
                };
            }
            else if (action.Type == "RunActionPack")
            {
                net += GetPackHealthEffect(events, (int)(action.Props.ActionPack ?? -1f), visited);
            }
        }
        return net;
    }

    private static bool ShouldAvoidNote(FnmmEvents? events, NoteProps? props)
    {
        if (events == null || props == null) return false;
        float pressEff = GetPackHealthEffect(events, (int)Math.Round(props.OnPressEvent), new HashSet<int>());
        float missEff = GetPackHealthEffect(events, (int)Math.Round(props.OnMissEvent), new HashSet<int>());
        return missEff > pressEff;
    }

    private static float GetEffectiveCamScale(SceneCamera cam) =>
        cam.Scale > 0f ? Math.Min(cam.Scale, 1.0f) : 1.0f;

    private static string BuildFmmEventScript()
    {
        return """
import funkin.play.event.SongEvent;

class FmmEventSongEvent extends SongEvent {
  public function new() {
    super('FmmEvent', { processOldEvents: true });
  }

  public override function handleEvent(data):Void {
    // Dispatched and executed by the FunkyMaker Stage script via onSongEvent
  }

  public override function getTitle():String {
    return 'FunkyMaker Event';
  }
}
""";
    }

    private static string BuildFmmNoteKindScript(string slug, int index, string noteKindId, string? noteStyleId, bool isNeg, bool isPos, bool isAvoid)
    {
        string clsName = ToPascalId(slug) + $"NoteKind{index}";
        string desc = isNeg
            ? (isAvoid ? "FMM Hazard Note (Avoid)" : "FMM Negative Note")
            : (isPos ? "FMM Positive Note" : (isAvoid ? "FMM Avoid Note" : "FMM Event Note"));
        string styleLit = string.IsNullOrEmpty(noteStyleId) ? "null" : $"'{EscHx(noteStyleId)}'";
        string scoreableLit = isAvoid ? "false" : "true";
        return $$"""
import funkin.play.notes.notekind.NoteKind;

class {{clsName}} extends NoteKind {
  public function new() {
    super('{{EscHx(noteKindId)}}', '{{EscHx(desc)}}', {{styleLit}});
    this.scoreable = {{scoreableLit}};
  }
}
""";
    }

    private static void ExportFmmNoteStyle(ZipArchive zip, FnmmLevel level, string slug, bool isNegative)
    {
        string styleId = isNegative ? $"{slug}-neg" : $"{slug}-pos";
        string assetRel = $"notestyles/{styleId}";
        const int cell = 156;

        // If the level itself ships a custom loose badnote / goodnote image, prefer it; otherwise render crisp FMM-style arrow + X/O emblem.
        Image<Rgba32>? baseImg = null;
        string wantKey = isNegative ? "badnote" : "goodnote";
        foreach (var kv in level.LooseImages)
        {
            if (kv.Value is { Length: > 0 } &&
                Path.GetFileNameWithoutExtension(kv.Key).Equals(wantKey, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    baseImg = SixLabors.ImageSharp.Image.Load<Rgba32>(kv.Value);
                    baseImg.Mutate(ctx => ctx.Resize(cell, cell));
                    break;
                }
                catch { baseImg?.Dispose(); baseImg = null; }
            }
        }

        baseImg ??= RenderFmmSpecialNoteArrow(cell, isNegative);

        try
        {
            // Order: Left (270°), Down (180°), Up (0°), Right (90°)
            float[] angles = { 270f, 180f, 0f, 90f };
            string[] names = { "noteLeft0000", "noteDown0000", "noteUp0000", "noteRight0000" };
            using var sheet = new Image<Rgba32>(cell * 4, cell);
            var xml = new StringBuilder();
            xml.AppendLine("<?xml version=\"1.0\" encoding=\"utf-8\"?>");
            xml.AppendLine($"<TextureAtlas imagePath=\"{EscapeXml(styleId + ".png")}\">");

            for (int di = 0; di < 4; di++)
            {
                using var dirImg = baseImg.Clone(ctx =>
                {
                    if (angles[di] != 0f) ctx.Rotate(angles[di]);
                    if (ctx.GetCurrentSize().Width != cell || ctx.GetCurrentSize().Height != cell)
                        ctx.Resize(cell, cell);
                });
                int ox = di * cell;
                sheet.Mutate(ctx => ctx.DrawImage(dirImg, new Point(ox, 0), 1f));
                xml.AppendLine($"  <SubTexture name=\"{names[di]}\" x=\"{ox}\" y=\"0\" width=\"{cell}\" height=\"{cell}\"/>");
            }
            xml.AppendLine("</TextureAtlas>");

            using var pngMs = new MemoryStream();
            sheet.SaveAsPng(pngMs);
            WriteBytes(zip, $"images/{assetRel}.png", pngMs.ToArray());
            WriteText(zip, $"images/{assetRel}.xml", xml.ToString());

            WriteJson(zip, $"data/notestyles/{styleId}.json", new
            {
                version = "1.1.0",
                name = isNegative ? "FMM Negative Note" : "FMM Positive Note",
                author = "FunkyMakerPlayer",
                fallback = "funkin",
                assets = new
                {
                    note = new
                    {
                        assetPath = assetRel,
                        scale = 0.7,
                        isPixel = false,
                        data = new
                        {
                            left = new { prefix = "noteLeft" },
                            down = new { prefix = "noteDown" },
                            up = new { prefix = "noteUp" },
                            right = new { prefix = "noteRight" }
                        }
                    }
                }
            });
        }
        finally
        {
            baseImg.Dispose();
        }
    }

    private static Image<Rgba32> RenderFmmSpecialNoteArrow(int size, bool isNegative)
    {
        var img = new Image<Rgba32>(size, size);
        // Up-pointing chunky FNF arrow silhouette + thick outline + X (neg) or O (pos) emblem
        Rgba32 outline = new(20, 10, 16, 255);
        Rgba32 fillMain = isNegative ? new Rgba32(215, 28, 48, 255) : new Rgba32(28, 210, 108, 255);
        Rgba32 fillRim = isNegative ? new Rgba32(255, 95, 110, 255) : new Rgba32(130, 255, 175, 255);
        Rgba32 fillDark = isNegative ? new Rgba32(95, 10, 22, 255) : new Rgba32(12, 95, 48, 255);
        Rgba32 emblem = new(255, 255, 255, 255);
        Rgba32 emblemBorder = isNegative ? new Rgba32(55, 0, 8, 255) : new Rgba32(0, 60, 28, 255);

        float half = size * 0.5f;
        for (int y = 0; y < size; y++)
        {
            float ny = (y - half) / half; // -1..1 (top is -1, bottom is +1)
            for (int x = 0; x < size; x++)
            {
                float nx = (x - half) / half; // -1..1
                float ax = MathF.Abs(nx);

                // Arrow head: triangle from y=-0.86 (tip) to y=+0.12 (base half-width 0.84)
                bool inHeadOuter = ny >= -0.88f && ny <= 0.16f && ax <= ((ny + 0.88f) * 0.86f + 0.08f);
                // Arrow shaft: y from 0.04 to 0.84, half-width 0.34
                bool inShaftOuter = ny >= 0.04f && ny <= 0.86f && ax <= 0.36f;
                if (!inHeadOuter && !inShaftOuter) continue;

                bool inHeadInner = ny >= -0.76f && ny <= 0.08f && ax <= ((ny + 0.76f) * 0.84f);
                bool inShaftInner = ny >= 0.02f && ny <= 0.76f && ax <= 0.25f;
                bool inInner = inHeadInner || inShaftInner;

                if (!inInner)
                {
                    img[x, y] = outline;
                    continue;
                }

                // Subtle vertical shading + rim highlight near top/inner edges
                float shade = Math.Clamp((ny + 0.8f) / 1.6f, 0f, 1f);
                Rgba32 c = new(
                    (byte)(fillRim.R * (1f - shade) + fillDark.R * shade),
                    (byte)(fillRim.G * (1f - shade) + fillDark.G * shade),
                    (byte)(fillRim.B * (1f - shade) + fillDark.B * shade),
                    255);
                if (shade > 0.18f && shade < 0.75f) c = fillMain;

                // Emblem centered slightly above arrow center (0, -0.05)
                float ex = nx;
                float ey = ny + 0.05f;
                if (isNegative)
                {
                    // Bold X mark
                    float d1 = MathF.Abs(ex - ey) * 0.7071f;
                    float d2 = MathF.Abs(ex + ey) * 0.7071f;
                    float rad = MathF.Max(MathF.Abs(ex), MathF.Abs(ey));
                    if (rad <= 0.27f && (d1 <= 0.068f || d2 <= 0.068f)) c = emblem;
                    else if (rad <= 0.31f && (d1 <= 0.105f || d2 <= 0.105f)) c = emblemBorder;
                }
                else
                {
                    // Bold O ring mark
                    float r = MathF.Sqrt(ex * ex + ey * ey);
                    if (r >= 0.14f && r <= 0.25f) c = emblem;
                    else if (r >= 0.10f && r <= 0.29f) c = emblemBorder;
                }

                img[x, y] = c;
            }
        }
        return img;
    }

    private static string BuildFmmStageScript(
        string slug,
        float bpm,
        string initBfCharId,
        string initDadCharId,
        string initGfCharId,
        string initIconP1Id,
        string initIconP2Id,
        bool forceInitIconP1,
        bool forceInitIconP2,
        double[] initBfFeet,
        double[] initDadFeet,
        double[] initGfFeet,
        List<InitialTargetState> initialStates,
        List<string> singingProps,
        List<HudSpriteSpec> hudSprites,
        List<MultiPagePropSpec> multiPageProps,
        List<PropResetSpec> propResets,
        List<ExtraCharSpec> extraChars,
        List<(string Kind, string Name)> playerSingers,
        Dictionary<int, List<object>> notePackActions,
        Dictionary<string, (int IdleFps, int LoseFps)> iconFpsMap)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string clsName = ToPascalId(slug) + "Stage";
        string singingArr = singingProps.Count == 0
            ? "[]"
            : "[" + string.Join(", ", singingProps.Select(n => $"'{EscHx(n)}'")) + "]";
        string playerSingerKindArr = playerSingers.Count == 0
            ? "[]"
            : "[" + string.Join(", ", playerSingers.Select(s => $"'{EscHx(s.Kind)}'")) + "]";
        string playerSingerNameArr = playerSingers.Count == 0
            ? "[]"
            : "[" + string.Join(", ", playerSingers.Select(s => $"'{EscHx(s.Name)}'")) + "]";
        string playerSingerSlotArr = playerSingers.Count == 0
            ? "[]"
            : "[" + string.Join(", ", playerSingers.Select(_ => "0")) + "]";

        var initSb = new StringBuilder();
        foreach (var st in initialStates)
        {
            initSb.AppendLine($"    applyInit('{EscHx(st.Kind)}', '{EscHx(st.Name)}', {(st.Visible ? "true" : "false")}, {st.Alpha.ToString(inv)}, {st.R}, {st.G}, {st.B});");
        }

        var extraBuildSb = new StringBuilder();
        var extraResetSb = new StringBuilder();
        foreach (var ec in extraChars)
        {
            string varName = "ec_" + ToPascalId(ec.Name);
            string ecNameEsc = EscHx(ec.Name);
            string ecCharEsc = EscHx(ec.CharId);
            string fxStr = ec.FeetX.ToString(inv);
            string fyStr = ec.FeetY.ToString(inv);
            extraBuildSb.AppendLine($"    var {varName} = CharacterDataParser.fetchCharacter('{ecCharEsc}');");
            extraBuildSb.AppendLine($"    if ({varName} != null) {{");
            extraBuildSb.AppendLine($"      addCharacter({varName}, CharacterType.OTHER);");
            extraBuildSb.AppendLine($"      try {{ {varName}.playAnimation('idle', true, false); }} catch (e:Dynamic) {{}}");
            extraBuildSb.AppendLine($"      {varName}.zIndex = {ec.ZIndex};");
            extraBuildSb.AppendLine($"      {varName}.scrollFactor.set({ec.ScrollX.ToString(inv)}, {ec.ScrollY.ToString(inv)});");
            extraBuildSb.AppendLine($"      var ox_{varName}:Float = ({varName}.characterOrigin != null) ? {varName}.characterOrigin.x : 0.0;");
            extraBuildSb.AppendLine($"      var oy_{varName}:Float = ({varName}.characterOrigin != null) ? {varName}.characterOrigin.y : 0.0;");
            extraBuildSb.AppendLine($"      {varName}.setPosition({fxStr} - ox_{varName}, {fyStr} - oy_{varName});");
            extraBuildSb.AppendLine($"      if ({varName}.originalPosition != null) {varName}.originalPosition.set({fxStr} - ox_{varName}, {fyStr} - oy_{varName});");
            extraBuildSb.AppendLine($"      try {{ {varName}.resetCameraFocusPoint(); }} catch (e:Dynamic) {{}}");
            extraBuildSb.AppendLine($"      {varName}.visible = {(ec.Visible ? "true" : "false")};");
            extraBuildSb.AppendLine($"      {varName}.alpha = {ec.Alpha.ToString(inv)};");
            extraBuildSb.AppendLine($"      {varName}.color = FlxColor.fromRGB({ec.R}, {ec.G}, {ec.B}, 255);");
            extraBuildSb.AppendLine($"      extraCharNames.push('{ecNameEsc}');");
            extraBuildSb.AppendLine($"      extraCharInitIds.push('{ecCharEsc}');");
            extraBuildSb.AppendLine($"      extraChars.push({varName});");
            extraBuildSb.AppendLine($"    }}");

            extraResetSb.AppendLine($"    restoreExtraChar('{ecNameEsc}', '{ecCharEsc}', {fxStr}, {fyStr}, {(ec.Visible ? "true" : "false")}, {ec.Alpha.ToString(inv)}, {ec.R}, {ec.G}, {ec.B});");
        }

        var hudBuildSb = new StringBuilder();
        var hudResetSb = new StringBuilder();
        foreach (var hs in hudSprites)
        {
            string varName = "hud_" + ToPascalId(hs.Name);
            string hsNameEsc = EscHx(hs.Name);
            string hsAssetEsc = EscHx(hs.AssetPath);
            string hsExtraArr = "[" + string.Join(", ", hs.ExtraAssetPaths.Select(ep => $"'{EscHx(ep)}'")) + "]";
            string hsAnimsArr = "[" + string.Join(", ", hs.Anims.Select(an => $"{{ name: '{EscHx(an.Name)}', prefix: '{EscHx(an.Prefix)}', fps: {an.Fps}, looped: {(an.Looped ? "true" : "false")} }}")) + "]";
            string hxStr = hs.X.ToString(inv);
            string hyStr = hs.Y.ToString(inv);
            string hsxStr = hs.ScaleX.ToString(inv);
            string hsyStr = hs.ScaleY.ToString(inv);
            // Fixed (screen-locked) stage objects live on Stage (camGame) at their exact FMM scene.json zIndex,
            // with scrollFactor=(0,0), origin=(0,0), offset=(0,0), and per-frame zoom compensation in syncFixedSprites().
            // This preserves exact FMM draw order (e.g. rameater video BEHIND cosmoblack/boifrindblack, ALL behind HUD notes!).
            hudBuildSb.AppendLine($"    var {varName} = new FlxSprite(0, 0);");
            if (!hs.IsAnim)
            {
                hudBuildSb.AppendLine($"    {varName}.loadGraphic(Paths.image('{hsAssetEsc}'));");
            }
            else
            {
                hudBuildSb.AppendLine($"    {varName}.frames = loadMultiAtlas('{hsAssetEsc}', {hsExtraArr});");
                foreach (var an in hs.Anims)
                    hudBuildSb.AppendLine($"    {varName}.animation.addByPrefix('{EscHx(an.Name)}', '{EscHx(an.Prefix)}', {an.Fps}, {(an.Looped ? "true" : "false")});");
                hudBuildSb.AppendLine($"    {varName}.animation.play('{EscHx(hs.StartAnim)}');");
                hudBuildSb.AppendLine($"    {varName}.active = true;");
            }
            hudBuildSb.AppendLine($"    {varName}.origin.set(0, 0);");
            hudBuildSb.AppendLine($"    {varName}.offset.set(0, 0);");
            hudBuildSb.AppendLine($"    {varName}.scrollFactor.set(0, 0);");
            hudBuildSb.AppendLine($"    {varName}.zIndex = {hs.ZIndex};");
            hudBuildSb.AppendLine($"    {varName}.flipX = {(hs.FlipX ? "true" : "false")};");
            hudBuildSb.AppendLine($"    {varName}.flipY = {(hs.FlipY ? "true" : "false")};");
            hudBuildSb.AppendLine($"    {varName}.antialiasing = {(hs.IsPixel ? "false" : "true")};");
            hudBuildSb.AppendLine($"    {varName}.alpha = {hs.Alpha.ToString(inv)};");
            hudBuildSb.AppendLine($"    {varName}.visible = {(hs.Visible ? "true" : "false")};");
            hudBuildSb.AppendLine($"    {varName}.color = FlxColor.fromRGB({hs.R}, {hs.G}, {hs.B}, 255);");
            hudBuildSb.AppendLine($"    add({varName});");
            hudBuildSb.AppendLine($"    hudNames.push('{hsNameEsc}');");
            hudBuildSb.AppendLine($"    hudSprites.push({varName});");
            hudBuildSb.AppendLine($"    hudStates.push({{ x: {hxStr}, y: {hyStr}, sx: {hsxStr}, sy: {hsyStr} }});");

            hudResetSb.AppendLine($"    restoreSprite(getHudSprite('{hsNameEsc}'), 'hud:{hsNameEsc}', '{hsAssetEsc}', {hsExtraArr}, {(hs.IsAnim ? "true" : "false")}, '{EscHx(hs.StartAnim)}', {hsAnimsArr}, {hxStr}, {hyStr}, {hsxStr}, {hsyStr}, {(hs.FlipX ? "true" : "false")}, {(hs.FlipY ? "true" : "false")}, {(hs.IsPixel ? "true" : "false")}, {(hs.Visible ? "true" : "false")}, {hs.Alpha.ToString(inv)}, {hs.R}, {hs.G}, {hs.B});");
        }
        if (extraChars.Count > 0 || hudSprites.Count > 0)
            hudBuildSb.AppendLine("    refresh();");

        var mpPropSb = new StringBuilder();
        foreach (var mp in multiPageProps)
        {
            string varName = "mp_" + ToPascalId(mp.Name);
            string mpExtraArr = "[" + string.Join(", ", mp.ExtraAssetPaths.Select(ep => $"'{EscHx(ep)}'")) + "]";
            mpPropSb.AppendLine($"    var {varName}:Dynamic = getNamedProp('{EscHx(mp.Name)}');");
            mpPropSb.AppendLine($"    if ({varName} != null) {{");
            mpPropSb.AppendLine($"      {varName}.frames = loadMultiAtlas('{EscHx(mp.AssetPath)}', {mpExtraArr});");
            foreach (var an in mp.Anims)
                mpPropSb.AppendLine($"      {varName}.animation.addByPrefix('{EscHx(an.Name)}', '{EscHx(an.Prefix)}', {an.Fps}, {(an.Looped ? "true" : "false")});");
            mpPropSb.AppendLine($"      {varName}.animation.play('{EscHx(mp.StartAnim)}');");
            mpPropSb.AppendLine($"      {varName}.active = true;");
            mpPropSb.AppendLine($"      if ({varName}.scale != null) {{ {varName}.scale.set({mp.ScaleX.ToString(inv)}, {mp.ScaleY.ToString(inv)}); if ({varName}.updateHitbox != null) {varName}.updateHitbox(); }}");
            mpPropSb.AppendLine($"      {varName}.setPosition({mp.X.ToString(inv)}, {mp.Y.ToString(inv)});");
            mpPropSb.AppendLine($"    }}");
        }

        var propResetSb = new StringBuilder();
        foreach (var pr in propResets)
        {
            string prNameEsc = EscHx(pr.Name);
            string prAssetEsc = EscHx(pr.AssetPath);
            string prExtraArr = "[" + string.Join(", ", pr.ExtraAssetPaths.Select(ep => $"'{EscHx(ep)}'")) + "]";
            string prAnimsArr = "[" + string.Join(", ", pr.Anims.Select(an => $"{{ name: '{EscHx(an.Name)}', prefix: '{EscHx(an.Prefix)}', fps: {an.Fps}, looped: {(an.Looped ? "true" : "false")} }}")) + "]";
            propResetSb.AppendLine($"    restoreSprite(getNamedProp('{prNameEsc}'), 'prop:{prNameEsc}', '{prAssetEsc}', {prExtraArr}, {(pr.IsAnim ? "true" : "false")}, '{EscHx(pr.StartAnim)}', {prAnimsArr}, {pr.X.ToString(inv)}, {pr.Y.ToString(inv)}, {pr.ScaleX.ToString(inv)}, {pr.ScaleY.ToString(inv)}, {(pr.FlipX ? "true" : "false")}, {(pr.FlipY ? "true" : "false")}, {(pr.IsPixel ? "true" : "false")}, {(pr.Visible ? "true" : "false")}, {pr.Alpha.ToString(inv)}, {pr.R}, {pr.G}, {pr.B});");
        }

        var packSb = new StringBuilder();
        double stepSec = 15.0 / Math.Max(1.0, bpm);
        foreach (var kv in notePackActions.OrderBy(k => k.Key))
        {
            packSb.AppendLine($"      case {kv.Key}:");
            foreach (var evObj in kv.Value)
            {
                var eProp = evObj.GetType().GetProperty("e");
                var vProp = evObj.GetType().GetProperty("v");
                string? eKind = eProp?.GetValue(evObj)?.ToString();
                if (vProp == null || string.IsNullOrEmpty(eKind)) continue;
                var vObj = vProp.GetValue(evObj);
                if (vObj == null) continue;

                if (eKind == "FmmEvent")
                {
                    string vHaxe = SerializeToHaxe(vObj);
                    packSb.AppendLine($"        applyFmmValue({vHaxe});");
                }
                else if (eKind == "FocusCamera")
                {
                    var vt = vObj.GetType();
                    var chObj = vt.GetProperty("char")?.GetValue(vObj);
                    int ch = chObj != null ? Convert.ToInt32(chObj) : -1;
                    var xObj = vt.GetProperty("x")?.GetValue(vObj);
                    var yObj = vt.GetProperty("y")?.GetValue(vObj);
                    double durSteps = Convert.ToDouble(vt.GetProperty("duration")?.GetValue(vObj) ?? 4);
                    string easeStr = vt.GetProperty("ease")?.GetValue(vObj)?.ToString() ?? "CLASSIC";
                    string? easeDirStr = vt.GetProperty("easeDir")?.GetValue(vObj)?.ToString();
                    double durSec = easeStr == "INSTANT" ? 0.0 : (easeStr == "CLASSIC" ? 0.5 : Math.Round(durSteps * stepSec, 3));
                    string haxeEase = easeStr == "CLASSIC" ? "CLASSIC" : (easeStr == "INSTANT" ? "INSTANT" : (easeDirStr != null ? easeStr + easeDirStr : easeStr));
                    string xLit = xObj != null ? Convert.ToDouble(xObj).ToString(inv) : "null";
                    string yLit = yObj != null ? Convert.ToDouble(yObj).ToString(inv) : "null";
                    packSb.AppendLine($"        applyPackCam({xLit}, {yLit}, {ch}, {durSec.ToString(inv)}, '{EscHx(haxeEase)}');");
                }
                else if (eKind == "ZoomCamera")
                {
                    var vt = vObj.GetType();
                    double zoomVal = Convert.ToDouble(vt.GetProperty("zoom")?.GetValue(vObj) ?? 1.0);
                    double durSteps = Convert.ToDouble(vt.GetProperty("duration")?.GetValue(vObj) ?? 4);
                    string easeStr = vt.GetProperty("ease")?.GetValue(vObj)?.ToString() ?? "linear";
                    string? easeDirStr = vt.GetProperty("easeDir")?.GetValue(vObj)?.ToString();
                    double durSec = easeStr == "INSTANT" ? 0.0 : Math.Round(durSteps * stepSec, 3);
                    string haxeEase = easeStr == "INSTANT" ? "linear" : (easeDirStr != null ? easeStr + easeDirStr : easeStr);
                    packSb.AppendLine($"        applyPackZoom({zoomVal.ToString(inv)}, {durSec.ToString(inv)}, '{EscHx(haxeEase)}');");
                }
            }
        }

        var iconFpsSb = new StringBuilder();
        foreach (var kv in iconFpsMap.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            iconFpsSb.AppendLine($"      case '{EscHx(kv.Key)}':");
            iconFpsSb.AppendLine($"        var a0 = ic.animation.getByName('idle'); if (a0 != null) a0.frameRate = {kv.Value.IdleFps};");
            iconFpsSb.AppendLine($"        var a1 = ic.animation.getByName('losing'); if (a1 != null) a1.frameRate = {kv.Value.LoseFps};");
        }

        string slugEsc = EscHx(slug);
        string initBfIdEsc = EscHx(initBfCharId);
        string initDadIdEsc = EscHx(initDadCharId);
        string initGfIdEsc = EscHx(initGfCharId);
        string initIconP1Esc = EscHx(initIconP1Id);
        string initIconP2Esc = EscHx(initIconP2Id);
        string forceInitP1Lit = forceInitIconP1 ? "true" : "false";
        string forceInitP2Lit = forceInitIconP2 ? "true" : "false";
        string bfFxStr = (initBfFeet.Length >= 2 ? initBfFeet[0] : 0.0).ToString(inv);
        string bfFyStr = (initBfFeet.Length >= 2 ? initBfFeet[1] : 0.0).ToString(inv);
        string dadFxStr = (initDadFeet.Length >= 2 ? initDadFeet[0] : 0.0).ToString(inv);
        string dadFyStr = (initDadFeet.Length >= 2 ? initDadFeet[1] : 0.0).ToString(inv);
        string gfFxStr = (initGfFeet.Length >= 2 ? initGfFeet[0] : 0.0).ToString(inv);
        string gfFyStr = (initGfFeet.Length >= 2 ? initGfFeet[1] : 0.0).ToString(inv);

        return $$"""
import funkin.Paths;
import funkin.play.stage.Stage;
import funkin.play.PlayState;
import funkin.data.character.CharacterDataParser;
import funkin.play.character.CharacterType;
import flixel.FlxSprite;
import flixel.graphics.frames.FlxAtlasFrames;
import flixel.tweens.FlxTween;
import flixel.tweens.FlxEase;
import flixel.util.FlxColor;

class {{clsName}} extends Stage {
  var singingProps:Array<String> = {{singingArr}};
  var initPlayerSingerKinds:Array<String> = {{playerSingerKindArr}};
  var initPlayerSingerNames:Array<String> = {{playerSingerNameArr}};
  var initPlayerSingerSlots:Array<Int> = {{playerSingerSlotArr}};
  var dynSingerKinds:Array<String> = [];
  var dynSingerNames:Array<String> = [];
  var dynSingerSlots:Array<Int> = [];
  var hudNames:Array<String> = [];
  var hudSprites:Array<FlxSprite> = [];
  var hudStates:Array<Dynamic> = [];
  var extraCharNames:Array<String> = [];
  var extraCharInitIds:Array<String> = [];
  var extraChars:Array<Dynamic> = [];
  var activeBf:Dynamic = null;
  var activeDad:Dynamic = null;
  var activeGf:Dynamic = null;
  var initBfId:String = '{{initBfIdEsc}}';
  var initDadId:String = '{{initDadIdEsc}}';
  var initGfId:String = '{{initGfIdEsc}}';
  var initIconP1Id:String = '{{initIconP1Esc}}';
  var initIconP2Id:String = '{{initIconP2Esc}}';
  var forceInitIconP1:Bool = {{forceInitP1Lit}};
  var forceInitIconP2:Bool = {{forceInitP2Lit}};
  var curIconIdP1:String = '{{initIconP1Esc}}';
  var curIconIdP2:String = '{{initIconP2Esc}}';
  var initBfFx:Float = {{bfFxStr}};
  var initBfFy:Float = {{bfFyStr}};
  var initDadFx:Float = {{dadFxStr}};
  var initDadFy:Float = {{dadFyStr}};
  var initGfFx:Float = {{gfFxStr}};
  var initGfFy:Float = {{gfFyStr}};
  var bfSwapped:Bool = false;
  var dadSwapped:Bool = false;
  var gfSwapped:Bool = false;
  var swappedSprites:Array<String> = [];
  var iconDirty:Bool = false;
  var baseScaleKeys:Array<String> = [];
  var baseScaleX:Array<Float> = [];
  var baseScaleY:Array<Float> = [];
  var pausedDanceKeys:Array<String> = [];
  var pausedDanceVals:Array<Int> = [];
  var alphaKeys:Array<String> = [];
  var alphaTargets:Array<Float> = [];
  var alphaEndTimes:Array<Float> = [];
  var alphaEases:Array<String> = [];
  var alphaTweens:Array<Dynamic> = [];
  var moveKeys:Array<String> = [];
  var moveTweens:Array<Dynamic> = [];
  var moveScaleTweens:Array<Dynamic> = [];
  var autoIdleKeys:Array<String> = [];
  var autoIdleKinds:Array<String> = [];
  var autoIdleNames:Array<String> = [];
  var autoIdleAnims:Array<String> = [];
  var autoIdleEndTimes:Array<Float> = [];
  var autoIdleOrigDance:Array<Int> = [];
  var singHoldKeys:Array<String> = [];
  var singHoldKinds:Array<String> = [];
  var singHoldNames:Array<String> = [];
  var singHoldAnims:Array<String> = [];
  var singHoldStartTimes:Array<Float> = [];
  var singHoldEndTimes:Array<Float> = [];
  var singHoldSlots:Array<Int> = [];
  var stageElapsed:Float = 0.0;
  var lastElapsed:Float = 0.0;

  public function new() {
    super('{{slugEsc}}');
  }

  function syncFixedSprites():Void {
    if (hudSprites.length == 0) return;
    var ps = PlayState.instance;
    var cam:Dynamic = (ps != null && ps.camGame != null) ? ps.camGame : null;
    var z:Float = (cam != null && cam.zoom > 0.05) ? cam.zoom : 1.0;
    try {
      if (ps != null && ps.subState == null && ps.currentCameraZoom != null && ps.cameraBopMultiplier != null && ps.cameraZoomRate != null && ps.cameraZoomRate > 0.0) {
        var nextBop:Float = ps.cameraBopMultiplier;
        if (lastElapsed > 0.0) {
          nextBop = 1.0 + (nextBop - 1.0) * Math.pow(0.95, lastElapsed * 60.0);
        }
        var predZ:Float = ps.currentCameraZoom * nextBop;
        if (predZ > 0.05) z = predZ;
      }
    } catch (e:Dynamic) {}
    var invZ:Float = 1.0 / Math.max(0.05, z);
    var cx:Float = (cam != null && cam.width > 0) ? (cam.width * 0.5) : 640.0;
    var cy:Float = (cam != null && cam.height > 0) ? (cam.height * 0.5) : 360.0;
    for (i in 0...hudSprites.length) {
      var spr = hudSprites[i];
      var st = hudStates[i];
      if (spr == null || st == null) continue;
      spr.origin.set(0, 0);
      spr.offset.set(0, 0);
      var effSx:Float = st.sx * invZ;
      var effSy:Float = st.sy * invZ;
      spr.scale.set(effSx, effSy);
      spr.setPosition(cx + (st.x - cx) * invZ, cy + (st.y - cy) * invZ);
      var fw:Float = (spr.frameWidth > 0) ? spr.frameWidth : 1.0;
      var fh:Float = (spr.frameHeight > 0) ? spr.frameHeight : 1.0;
      spr.width = Math.max(1.0, fw * Math.abs(effSx));
      spr.height = Math.max(1.0, fh * Math.abs(effSy));
    }
  }

  function isStrumHolding(strum:Dynamic):Bool {
    if (strum == null || strum.holdNotes == null || strum.holdNotes.members == null) return false;
    var members:Array<Dynamic> = strum.holdNotes.members;
    for (hn in members) {
      if (hn != null && hn.alive && hn.hitNote && !hn.missedNote && hn.sustainLength > 10.0) {
        return true;
      }
    }
    return false;
  }

  function applyHoldLoop(obj:Dynamic, isChar:Bool, expectedAnim:String):Void {
    if (obj == null) return;
    if (isChar) {
      var singing:Bool = true;
      try { singing = obj.isSinging(); } catch (e:Dynamic) {}
      if (!singing) return;
      try { obj.holdTimer = 0.0; } catch (e:Dynamic) {}
    }
    if (obj.animation != null && obj.animation.curAnim != null) {
      var ca:Dynamic = obj.animation.curAnim;
      if (expectedAnim != null && expectedAnim != '' && ca.name != expectedAnim) return;
      if (ca.numFrames >= 2) {
        if (ca.finished || ca.curFrame >= 2) {
          ca.curFrame = 0;
          try { ca.finished = false; } catch (e:Dynamic) {}
          try { ca.paused = false; } catch (e:Dynamic) {}
        }
      }
    }
  }

  function removeSingHoldAt(idx:Int):Void {
    singHoldKeys.splice(idx, 1);
    singHoldKinds.splice(idx, 1);
    singHoldNames.splice(idx, 1);
    singHoldAnims.splice(idx, 1);
    singHoldStartTimes.splice(idx, 1);
    singHoldEndTimes.splice(idx, 1);
    singHoldSlots.splice(idx, 1);
  }

  function clearSingHold(key:String):Void {
    var idx = singHoldKeys.indexOf(key);
    if (idx >= 0) removeSingHoldAt(idx);
  }

  function setSingHold(key:String, tKind:String, tName:String, animName:String, holdDur:Float, slot:Int):Void {
    var endT:Float = stageElapsed + holdDur;
    var idx = singHoldKeys.indexOf(key);
    if (idx >= 0) {
      singHoldKinds[idx] = tKind;
      singHoldNames[idx] = tName;
      singHoldAnims[idx] = animName;
      singHoldStartTimes[idx] = stageElapsed;
      singHoldEndTimes[idx] = endT;
      singHoldSlots[idx] = slot;
      return;
    }
    singHoldKeys.push(key);
    singHoldKinds.push(tKind);
    singHoldNames.push(tName);
    singHoldAnims.push(animName);
    singHoldStartTimes.push(stageElapsed);
    singHoldEndTimes.push(endT);
    singHoldSlots.push(slot);
  }

  public override function onUpdate(event):Void {
    super.onUpdate(event);
    if (event != null && event.elapsed != null) {
      lastElapsed = event.elapsed;
      stageElapsed += event.elapsed;
    }
    syncFixedSprites();
    var ps = PlayState.instance;
    var playerHolding:Bool = (ps != null) ? isStrumHolding(ps.playerStrumline) : false;
    var oppHolding:Bool = (ps != null) ? isStrumHolding(ps.opponentStrumline) : false;
    if (playerHolding) applyHoldLoop(resolveTarget('bf', ''), true, null);
    if (oppHolding) applyHoldLoop(resolveTarget('dad', ''), true, null);
    if (singHoldKeys.length > 0) {
      var hi:Int = singHoldKeys.length - 1;
      while (hi >= 0) {
        var droppedPlayer:Bool = (singHoldSlots[hi] == 0 && !playerHolding && stageElapsed > singHoldStartTimes[hi] + 0.08);
        if (stageElapsed >= singHoldEndTimes[hi] || droppedPlayer) {
          removeSingHoldAt(hi);
        } else {
          var sKind:String = singHoldKinds[hi];
          var sObj:Dynamic = resolveTarget(sKind, singHoldNames[hi]);
          if (sObj == null) {
            removeSingHoldAt(hi);
          } else {
            var isCharS:Bool = (sKind == 'bf' || sKind == 'dad' || sKind == 'gf' || sKind == 'extraChar');
            applyHoldLoop(sObj, isCharS, singHoldAnims[hi]);
          }
        }
        hi--;
      }
    }
    if (autoIdleKeys.length > 0) {
      var i:Int = autoIdleKeys.length - 1;
      while (i >= 0) {
        if (stageElapsed >= autoIdleEndTimes[i]) {
          var key:String = autoIdleKeys[i];
          var obj:Dynamic = resolveTarget(autoIdleKinds[i], autoIdleNames[i]);
          if (obj == null) {
            removeAutoIdleAt(i);
          } else {
            var curName:String = '';
            var isFin:Bool = true;
            try { curName = obj.getCurrentAnimation(); } catch (e:Dynamic) {
              if (obj.animation != null && obj.animation.curAnim != null) curName = obj.animation.curAnim.name;
            }
            if (curName != autoIdleAnims[i]) {
              removeAutoIdleAt(i);
            } else {
              try { isFin = obj.isAnimationFinished(); } catch (e:Dynamic) {
                isFin = (obj.animation == null || obj.animation.curAnim == null || obj.animation.curAnim.finished || obj.animation.curAnim.numFrames <= 1);
              }
              if (isFin || stageElapsed >= autoIdleEndTimes[i] + 0.15) {
                var origD:Int = autoIdleOrigDance[i];
                removeAutoIdleAt(i);
                obj.danceEvery = origD;
                restorePausedDance(key, obj);
                try { obj.canPlayOtherAnims = true; } catch (e:Dynamic) {}
                try { obj.dance(true); } catch (e:Dynamic) {
                  try { obj.playAnimation('idle', true, false); } catch (e2:Dynamic) {}
                }
              }
            }
          }
        }
        i--;
      }
    }
  }

  function removeAutoIdleAt(idx:Int):Void {
    autoIdleKeys.splice(idx, 1);
    autoIdleKinds.splice(idx, 1);
    autoIdleNames.splice(idx, 1);
    autoIdleAnims.splice(idx, 1);
    autoIdleEndTimes.splice(idx, 1);
    autoIdleOrigDance.splice(idx, 1);
  }

  function clearAutoIdle(key:String):Void {
    var idx = autoIdleKeys.indexOf(key);
    if (idx >= 0) removeAutoIdleAt(idx);
  }

  function setAutoIdle(key:String, tKind:String, tName:String, animName:String, minHold:Float, origD:Int):Void {
    var endT:Float = stageElapsed + minHold;
    var idx = autoIdleKeys.indexOf(key);
    if (idx >= 0) {
      autoIdleKinds[idx] = tKind;
      autoIdleNames[idx] = tName;
      autoIdleAnims[idx] = animName;
      autoIdleEndTimes[idx] = endT;
      autoIdleOrigDance[idx] = origD;
      return;
    }
    autoIdleKeys.push(key);
    autoIdleKinds.push(tKind);
    autoIdleNames.push(tName);
    autoIdleAnims.push(animName);
    autoIdleEndTimes.push(endT);
    autoIdleOrigDance.push(origD);
  }

  function applyIconFps(ic:Dynamic, id:String):Void {
    if (ic == null || ic.animation == null || id == null) return;
    switch (id) {
{{iconFpsSb}}      default:
    }
  }

  function applyIconToSlot(slot:Int, id:String):Void {
    var ps = PlayState.instance;
    if (ps == null || id == null || id == '') return;
    if (slot == 1) curIconIdP1 = id;
    else curIconIdP2 = id;
    var ic:Dynamic = (slot == 1) ? ps.iconP1 : ps.iconP2;
    if (ic != null) {
      try {
        ic.configure({ id: id, scale: 1.0, flipX: false, isPixel: false, offsets: [0, 0] });
      } catch (e:Dynamic) {
        try { ic.loadCharacter(id); } catch (e2:Dynamic) {}
      }
      applyIconFps(ic, id);
    }
  }

  function loadMultiAtlas(basePath:String, extraPaths:Array<String>):Dynamic {
    var baseFr = Paths.getSparrowAtlas(basePath);
    if (baseFr == null) return null;
    if (baseFr.parent != null) { try { baseFr.parent.destroyOnNoUse = false; } catch (e:Dynamic) {} }
    if (extraPaths == null || extraPaths.length == 0) return baseFr;
    try {
      var combined = new FlxAtlasFrames(baseFr.parent);
      combined.addAtlas(baseFr);
      for (ep in extraPaths) {
        if (ep == null || ep == '') continue;
        var eFr = Paths.getSparrowAtlas(ep);
        if (eFr != null) {
          if (eFr.parent != null) { try { eFr.parent.destroyOnNoUse = false; } catch (e:Dynamic) {} }
          combined.addAtlas(eFr);
        }
      }
      return combined;
    } catch (e:Dynamic) {
      return baseFr;
    }
  }

  function targetKey(tKind:String, tName:String):String {
    return (tKind != null ? tKind : '') + ':' + (tName != null ? tName : '');
  }

  function markSwappedSprite(key:String):Void {
    if (swappedSprites.indexOf(key) < 0) swappedSprites.push(key);
  }

  function rememberBaseScale(key:String, obj:Dynamic):Void {
    if (obj == null || obj.scale == null) return;
    if (baseScaleKeys.indexOf(key) >= 0) return;
    baseScaleKeys.push(key);
    baseScaleX.push(obj.scale.x);
    baseScaleY.push(obj.scale.y);
  }

  function getBaseScaleX(key:String, fallback:Float):Float {
    var idx = baseScaleKeys.indexOf(key);
    return idx >= 0 ? baseScaleX[idx] : fallback;
  }

  function getBaseScaleY(key:String, fallback:Float):Float {
    var idx = baseScaleKeys.indexOf(key);
    return idx >= 0 ? baseScaleY[idx] : fallback;
  }

  function setPausedDance(key:String, origDance:Int):Void {
    var idx = pausedDanceKeys.indexOf(key);
    if (idx < 0) {
      pausedDanceKeys.push(key);
      pausedDanceVals.push(origDance);
    }
  }

  function restorePausedDance(key:String, obj:Dynamic):Void {
    var idx = pausedDanceKeys.indexOf(key);
    if (idx >= 0) {
      if (obj != null) obj.danceEvery = pausedDanceVals[idx];
      pausedDanceKeys.splice(idx, 1);
      pausedDanceVals.splice(idx, 1);
    }
  }

  function setDynamicSinger(tKind:String, tName:String, sl:Int):Void {
    for (i in 0...dynSingerNames.length) {
      if (dynSingerKinds[i] == tKind && dynSingerNames[i] == tName) {
        if (sl < 0) {
          dynSingerKinds.splice(i, 1);
          dynSingerNames.splice(i, 1);
          dynSingerSlots.splice(i, 1);
        } else {
          dynSingerSlots[i] = sl;
        }
        return;
      }
    }
    if (sl >= 0) {
      dynSingerKinds.push(tKind);
      dynSingerNames.push(tName);
      dynSingerSlots.push(sl);
    }
  }

  function cancelAlphaTween(key:String):Void {
    for (i in 0...alphaKeys.length) {
      if (alphaKeys[i] == key) {
        if (alphaTweens[i] != null) {
          try { alphaTweens[i].cancel(); } catch (e:Dynamic) {}
        }
        alphaKeys.splice(i, 1);
        alphaTargets.splice(i, 1);
        alphaEndTimes.splice(i, 1);
        alphaEases.splice(i, 1);
        alphaTweens.splice(i, 1);
        return;
      }
    }
  }

  function setActiveAlphaFade(key:String, targetVal:Float, dur:Float, easeName:String, tw:Dynamic):Void {
    var endT:Float = stageElapsed + dur;
    for (i in 0...alphaKeys.length) {
      if (alphaKeys[i] == key) {
        alphaTargets[i] = targetVal;
        alphaEndTimes[i] = endT;
        alphaEases[i] = easeName;
        alphaTweens[i] = tw;
        return;
      }
    }
    alphaKeys.push(key);
    alphaTargets.push(targetVal);
    alphaEndTimes.push(endT);
    alphaEases.push(easeName);
    alphaTweens.push(tw);
  }

  function clearActiveAlphaFade(key:String):Void {
    for (i in 0...alphaKeys.length) {
      if (alphaKeys[i] == key) {
        alphaKeys.splice(i, 1);
        alphaTargets.splice(i, 1);
        alphaEndTimes.splice(i, 1);
        alphaEases.splice(i, 1);
        alphaTweens.splice(i, 1);
        return;
      }
    }
  }

  function findActiveAlphaFade(key:String):Int {
    for (i in 0...alphaKeys.length) {
      if (alphaKeys[i] == key) return i;
    }
    return -1;
  }

  function cancelMoveTween(key:String):Void {
    for (i in 0...moveKeys.length) {
      if (moveKeys[i] == key) {
        if (moveTweens[i] != null) { try { moveTweens[i].cancel(); } catch (e:Dynamic) {} }
        if (moveScaleTweens[i] != null) { try { moveScaleTweens[i].cancel(); } catch (e:Dynamic) {} }
        moveKeys.splice(i, 1);
        moveTweens.splice(i, 1);
        moveScaleTweens.splice(i, 1);
        return;
      }
    }
  }

  function setMoveTween(key:String, twPos:Dynamic, twScl:Dynamic):Void {
    cancelMoveTween(key);
    moveKeys.push(key);
    moveTweens.push(twPos);
    moveScaleTweens.push(twScl);
  }

  function cancelAllTrackedTweens():Void {
    for (tw in alphaTweens) { if (tw != null) { try { tw.cancel(); } catch (e:Dynamic) {} } }
    for (tw in moveTweens) { if (tw != null) { try { tw.cancel(); } catch (e:Dynamic) {} } }
    for (tw in moveScaleTweens) { if (tw != null) { try { tw.cancel(); } catch (e:Dynamic) {} } }
    alphaKeys = [];
    alphaTargets = [];
    alphaEndTimes = [];
    alphaEases = [];
    alphaTweens = [];
    moveKeys = [];
    moveTweens = [];
    moveScaleTweens = [];
    autoIdleKeys = [];
    autoIdleKinds = [];
    autoIdleNames = [];
    autoIdleAnims = [];
    autoIdleEndTimes = [];
    autoIdleOrigDance = [];
    singHoldKeys = [];
    singHoldKinds = [];
    singHoldNames = [];
    singHoldAnims = [];
    singHoldStartTimes = [];
    singHoldEndTimes = [];
    singHoldSlots = [];
  }

  function getHudIndex(name:String):Int {
    for (i in 0...hudNames.length) {
      if (hudNames[i] == name) return i;
    }
    return -1;
  }

  function getHudSprite(name:String):FlxSprite {
    var idx = getHudIndex(name);
    return idx >= 0 ? hudSprites[idx] : null;
  }

  function getExtraChar(name:String):Dynamic {
    for (i in 0...extraCharNames.length) {
      if (extraCharNames[i] == name) return extraChars[i];
    }
    return null;
  }

  function setExtraChar(name:String, ch:Dynamic):Void {
    for (i in 0...extraCharNames.length) {
      if (extraCharNames[i] == name) {
        extraChars[i] = ch;
        return;
      }
    }
  }

  function restorePrimaryChar(tKind:String, origId:String, fx:Float, fy:Float):Void {
    if (origId == null || origId == '') return;
    applyFmmValue({ kind: 'swapChar', tKind: tKind, tName: tKind, charId: origId, fx: fx, fy: fy });
  }

  function restoreExtraChar(ecName:String, origId:String, fx:Float, fy:Float, vis:Bool, alpha:Float, r:Int, g:Int, b:Int):Void {
    var cur = getExtraChar(ecName);
    if (cur != null && cur.characterId != null && cur.characterId != origId) {
      applyFmmValue({ kind: 'swapChar', tKind: 'extraChar', tName: ecName, charId: origId, fx: fx, fy: fy });
      cur = getExtraChar(ecName);
    }
    if (cur != null) {
      FlxTween.cancelTweensOf(cur);
      var ox:Float = (cur.characterOrigin != null) ? cur.characterOrigin.x : 0.0;
      var oy:Float = (cur.characterOrigin != null) ? cur.characterOrigin.y : 0.0;
      cur.setPosition(fx - ox, fy - oy);
      if (cur.originalPosition != null) cur.originalPosition.set(fx - ox, fy - oy);
      try { cur.resetCameraFocusPoint(); } catch (e:Dynamic) {}
      var bKey:String = targetKey('extraChar', ecName);
      if (baseScaleKeys.indexOf(bKey) >= 0 && cur.scale != null) {
        cur.scale.set(getBaseScaleX(bKey, cur.scale.x), getBaseScaleY(bKey, cur.scale.y));
      }
      cur.flipY = false;
      cur.visible = vis;
      cur.alpha = alpha;
      cur.color = FlxColor.fromRGB(r, g, b, 255);
      restorePausedDance(bKey, cur);
    }
  }

  function restoreSprite(obj:Dynamic, key:String, asset:String, extraAssets:Array<String>, isAnim:Bool, startAnim:String, anims:Array<Dynamic>, x:Float, y:Float, sx:Float, sy:Float, flipX:Bool, flipY:Bool, isPixel:Bool, vis:Bool, alpha:Float, r:Int, g:Int, b:Int):Void {
    if (obj == null) return;
    FlxTween.cancelTweensOf(obj);
    var isHudKey:Bool = (key != null && key.length >= 4 && key.substr(0, 4) == 'hud:');
    if (swappedSprites.indexOf(key) >= 0) {
      if (isAnim) {
        obj.frames = loadMultiAtlas(asset, extraAssets);
        if (anims != null) {
          for (an in anims) obj.animation.addByPrefix(an.name, an.prefix, an.fps, an.looped);
        }
        if (obj.animation != null && obj.animation.exists(startAnim)) obj.animation.play(startAnim, true);
        obj.active = true;
      } else {
        obj.loadGraphic(Paths.image(asset));
      }
    } else if (isAnim) {
      obj.active = true;
      if (obj.animation != null && obj.animation.exists(startAnim)) obj.animation.play(startAnim, true);
    }
    if (isHudKey) {
      var hIdx = getHudIndex(key.substr(4));
      if (hIdx >= 0 && hudStates[hIdx] != null) {
        hudStates[hIdx].x = x;
        hudStates[hIdx].y = y;
        hudStates[hIdx].sx = sx;
        hudStates[hIdx].sy = sy;
      }
      obj.origin.set(0, 0);
      obj.offset.set(0, 0);
    } else {
      if (obj.scale != null) {
        obj.scale.set(sx, sy);
        if (obj.updateHitbox != null) obj.updateHitbox();
      }
      obj.setPosition(x, y);
    }
    obj.flipX = flipX;
    obj.flipY = flipY;
    obj.antialiasing = !isPixel;
    obj.visible = vis;
    obj.alpha = alpha;
    obj.color = FlxColor.fromRGB(r, g, b, 255);
  }

  function applyInit(tKind:String, tName:String, vis:Bool, alpha:Float, r:Int, g:Int, b:Int):Void {
    var obj:Dynamic = resolveTarget(tKind, tName);
    if (obj == null) return;
    FlxTween.cancelTweensOf(obj);
    var bKey:String = targetKey(tKind, tName);
    if (baseScaleKeys.indexOf(bKey) >= 0 && obj.scale != null) {
      obj.scale.set(getBaseScaleX(bKey, obj.scale.x), getBaseScaleY(bKey, obj.scale.y));
    }
    if (tKind == 'bf' && initBfId != '') {
      var ox:Float = (obj.characterOrigin != null) ? obj.characterOrigin.x : 0.0;
      var oy:Float = (obj.characterOrigin != null) ? obj.characterOrigin.y : 0.0;
      obj.setPosition(initBfFx - ox, initBfFy - oy);
      if (obj.originalPosition != null) obj.originalPosition.set(initBfFx - ox, initBfFy - oy);
      obj.flipY = false;
    } else if (tKind == 'dad' && initDadId != '') {
      var ox:Float = (obj.characterOrigin != null) ? obj.characterOrigin.x : 0.0;
      var oy:Float = (obj.characterOrigin != null) ? obj.characterOrigin.y : 0.0;
      obj.setPosition(initDadFx - ox, initDadFy - oy);
      if (obj.originalPosition != null) obj.originalPosition.set(initDadFx - ox, initDadFy - oy);
      obj.flipY = false;
    } else if (tKind == 'gf' && initGfId != '') {
      var ox:Float = (obj.characterOrigin != null) ? obj.characterOrigin.x : 0.0;
      var oy:Float = (obj.characterOrigin != null) ? obj.characterOrigin.y : 0.0;
      obj.setPosition(initGfFx - ox, initGfFy - oy);
      if (obj.originalPosition != null) obj.originalPosition.set(initGfFx - ox, initGfFy - oy);
      obj.flipY = false;
    }
    restorePausedDance(bKey, obj);
    obj.visible = vis;
    obj.alpha = alpha;
    obj.color = FlxColor.fromRGB(r, g, b, 255);
  }

  function setGuiVisible(vis:Bool):Void {
    var ps = PlayState.instance;
    if (ps == null) return;
    try { if (ps.playerStrumline != null) ps.playerStrumline.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.opponentStrumline != null) ps.opponentStrumline.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.healthBar != null) ps.healthBar.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.healthBarBG != null) ps.healthBarBG.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.iconP1 != null) ps.iconP1.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.iconP2 != null) ps.iconP2.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.scoreText != null) ps.scoreText.visible = vis; } catch (e:Dynamic) {}
    try { if (ps.comboPopUps != null) ps.comboPopUps.visible = vis; } catch (e:Dynamic) {}
  }

  function applyInitialState():Void {
    stageElapsed = 0.0;
    lastElapsed = 0.0;
    cancelAllTrackedTweens();
    curIconIdP1 = initIconP1Id;
    curIconIdP2 = initIconP2Id;
    if (bfSwapped) { restorePrimaryChar('bf', initBfId, initBfFx, initBfFy); bfSwapped = false; }
    if (dadSwapped) { restorePrimaryChar('dad', initDadId, initDadFx, initDadFy); dadSwapped = false; }
    if (gfSwapped) { restorePrimaryChar('gf', initGfId, initGfFx, initGfFy); gfSwapped = false; }
    if (PlayState.instance != null) {
      if (iconDirty || forceInitIconP1) {
        if (initIconP1Id != '') applyIconToSlot(1, initIconP1Id);
      } else if (initIconP1Id != '') {
        applyIconFps(PlayState.instance.iconP1, initIconP1Id);
      }
      if (iconDirty || forceInitIconP2) {
        if (initIconP2Id != '') applyIconToSlot(0, initIconP2Id);
      } else if (initIconP2Id != '') {
        applyIconFps(PlayState.instance.iconP2, initIconP2Id);
      }
      iconDirty = false;
    }
    dynSingerKinds = initPlayerSingerKinds.copy();
    dynSingerNames = initPlayerSingerNames.copy();
    dynSingerSlots = initPlayerSingerSlots.copy();
    setGuiVisible(true);
{{initSb}}{{extraResetSb}}{{propResetSb}}{{hudResetSb}}    swappedSprites = [];
    syncFixedSprites();
  }

  public override function buildStage():Void {
    super.buildStage();
    activeBf = null;
    activeDad = null;
    activeGf = null;
    bfSwapped = false;
    dadSwapped = false;
    gfSwapped = false;
    swappedSprites = [];
    iconDirty = false;
    curIconIdP1 = initIconP1Id;
    curIconIdP2 = initIconP2Id;
    baseScaleKeys = [];
    baseScaleX = [];
    baseScaleY = [];
    pausedDanceKeys = [];
    pausedDanceVals = [];
    hudNames = [];
    hudSprites = [];
    hudStates = [];
    extraCharNames = [];
    extraCharInitIds = [];
    extraChars = [];
{{mpPropSb}}{{extraBuildSb}}{{hudBuildSb}}    applyInitialState();
  }

  public override function onDestroy(event):Void {
    super.onDestroy(event);
    cancelAllTrackedTweens();
    for (spr in hudSprites) {
      if (spr != null) {
        FlxTween.cancelTweensOf(spr);
        remove(spr);
      }
    }
    hudNames = [];
    hudSprites = [];
    hudStates = [];
  }

  public override function onCountdownStart(event):Void {
    super.onCountdownStart(event);
    applyInitialState();
  }

  public override function onSongRetry(event):Void {
    super.onSongRetry(event);
    applyInitialState();
  }

  public override function onBeatHit(event):Void {
    super.onBeatHit(event);
    for (pName in singingProps) {
      if (singHoldKeys.indexOf(targetKey('prop', pName)) >= 0 || singHoldKeys.indexOf(targetKey('hud', pName)) >= 0) continue;
      var p:Dynamic = getNamedProp(pName);
      if (p == null) p = getHudSprite(pName);
      if (p != null && p.visible) {
        var cur = (p.animation != null) ? p.animation.curAnim : null;
        if (cur == null || cur.name == 'idle' || cur.finished) {
          try { p.playAnimation('idle', true, false); } catch (e:Dynamic) {
            if (p.animation != null) p.animation.play('idle', true);
          }
        }
      }
    }
  }

  function resolveTarget(tKind:String, tName:String):Dynamic {
    if (tKind == 'bf') return (activeBf != null) ? activeBf : getBoyfriend();
    if (tKind == 'dad') return (activeDad != null) ? activeDad : getDad();
    if (tKind == 'gf') return (activeGf != null) ? activeGf : getGirlfriend();
    if (tKind == 'extraChar') return getExtraChar(tName);
    if (tKind == 'prop') return getNamedProp(tName);
    if (tKind == 'hud') return getHudSprite(tName);
    return null;
  }

  function applyPackCam(x:Dynamic, y:Dynamic, ch:Int, durSec:Float, easeName:String):Void {
    var ps = PlayState.instance;
    if (ps == null) return;
    var tx:Dynamic = x;
    var ty:Dynamic = y;
    if (tx == null || ty == null) {
      var cObj:Dynamic = (ch == 0) ? resolveTarget('bf', '') : ((ch == 2) ? resolveTarget('gf', '') : resolveTarget('dad', ''));
      if (cObj != null && cObj.cameraFocusPoint != null) {
        tx = cObj.cameraFocusPoint.x;
        ty = cObj.cameraFocusPoint.y;
      }
    }
    if (tx != null && ty != null) {
      try {
        if (easeName == 'CLASSIC') {
          ps.resetCamera(false, false, false);
          ps.cancelCameraFollowTween();
          if (ps.cameraFollowPoint != null) ps.cameraFollowPoint.setPosition(tx, ty);
        } else if (easeName == 'INSTANT' || durSec <= 0.01) {
          ps.tweenCameraToPosition(tx, ty, 0);
        } else {
          ps.tweenCameraToPosition(tx, ty, durSec, resolveEase(easeName));
        }
      } catch (e:Dynamic) {
        if (ps.cameraFollowPoint != null) ps.cameraFollowPoint.setPosition(tx, ty);
      }
    }
  }

  function applyPackZoom(zoom:Float, durSec:Float, easeName:String):Void {
    var ps = PlayState.instance;
    if (ps == null) return;
    try {
      if (durSec <= 0.01 || easeName == 'INSTANT') {
        ps.tweenCameraZoom(zoom, 0, true);
      } else {
        ps.tweenCameraZoom(zoom, durSec, true, resolveEase(easeName));
      }
    } catch (e:Dynamic) {
      if (ps.camGame != null) ps.camGame.zoom = zoom;
    }
  }

  function resolveEase(name:String):Dynamic {
    switch (name) {
      case 'circIn': return FlxEase.circIn;
      case 'circOut': return FlxEase.circOut;
      case 'circInOut': return FlxEase.circInOut;
      case 'quadIn': return FlxEase.quadIn;
      case 'quadOut': return FlxEase.quadOut;
      case 'quadInOut': return FlxEase.quadInOut;
      case 'cubeIn': return FlxEase.cubeIn;
      case 'cubeOut': return FlxEase.cubeOut;
      case 'cubeInOut': return FlxEase.cubeInOut;
      case 'quartIn': return FlxEase.quartIn;
      case 'quartOut': return FlxEase.quartOut;
      case 'quartInOut': return FlxEase.quartInOut;
      case 'quintIn': return FlxEase.quintIn;
      case 'quintOut': return FlxEase.quintOut;
      case 'quintInOut': return FlxEase.quintInOut;
      case 'sineIn': return FlxEase.sineIn;
      case 'sineOut': return FlxEase.sineOut;
      case 'sineInOut': return FlxEase.sineInOut;
      case 'expoIn': return FlxEase.expoIn;
      case 'expoOut': return FlxEase.expoOut;
      case 'expoInOut': return FlxEase.expoInOut;
      case 'bounceIn': return FlxEase.bounceIn;
      case 'bounceOut': return FlxEase.bounceOut;
      case 'bounceInOut': return FlxEase.bounceInOut;
      case 'elasticIn': return FlxEase.elasticIn;
      case 'elasticOut': return FlxEase.elasticOut;
      case 'elasticInOut': return FlxEase.elasticInOut;
      case 'backIn': return FlxEase.backIn;
      case 'backOut': return FlxEase.backOut;
      case 'backInOut': return FlxEase.backInOut;
      case 'smoothStepIn': return FlxEase.smoothStepIn;
      case 'smoothStepOut': return FlxEase.smoothStepOut;
      case 'smoothStepInOut': return FlxEase.smoothStepInOut;
      case 'smootherStepIn': return FlxEase.smootherStepIn;
      case 'smootherStepOut': return FlxEase.smootherStepOut;
      case 'smootherStepInOut': return FlxEase.smootherStepInOut;
      default: return FlxEase.linear;
    }
  }

  function runPack(packIdx:Int):Void {
    switch (packIdx) {
{{packSb}}      default:
    }
  }

  public override function onNoteIncoming(event):Void {
    super.onNoteIncoming(event);
    if (event == null || event.note == null) return;
    // Always reset pooled NoteSprite state (V-Slice revive() does not reset color or scoreable)
    event.note.color = 0xFFFFFF;
    var k:String = (event.note.noteData != null && event.note.noteData.kind != null) ? event.note.noteData.kind : event.note.kind;
    if (k == null || k == '') {
      event.note.scoreable = true;
      if (event.note.holdNoteSprite != null) event.note.holdNoteSprite.scoreable = true;
      return;
    }
    var parts = k.split('_');
    if (parts.length < 2 || parts[0] != 'fmm' || parts[1] != '{{slugEsc}}') {
      event.note.scoreable = true;
      if (event.note.holdNoteSprite != null) event.note.holdNoteSprite.scoreable = true;
      return;
    }
    var isAvoid:Bool = false;
    for (pi in 2...parts.length) {
      if (parts[pi] == 'avoid') isAvoid = true;
    }
    event.note.scoreable = !isAvoid;
    if (event.note.holdNoteSprite != null) event.note.holdNoteSprite.scoreable = !isAvoid;
  }

  public override function onNoteHit(event):Void {
    super.onNoteHit(event);
    if (event == null || event.note == null) return;
    if (event.note.noteData != null) {
      var isPlayerNote:Bool = event.note.noteData.getMustHitNote();
      if (isPlayerNote) {
        var bfObj:Dynamic = resolveTarget('bf', '');
        clearAutoIdle(targetKey('bf', 'bf'));
        clearAutoIdle(targetKey('bf', 'boyfriend'));
        restorePausedDance(targetKey('bf', 'bf'), bfObj);
        restorePausedDance(targetKey('bf', 'boyfriend'), bfObj);
        if (bfObj != null) { try { bfObj.canPlayOtherAnims = true; } catch (e:Dynamic) {} }
      } else {
        var dadObj:Dynamic = resolveTarget('dad', '');
        clearAutoIdle(targetKey('dad', 'dad'));
        restorePausedDance(targetKey('dad', 'dad'), dadObj);
        if (dadObj != null) { try { dadObj.canPlayOtherAnims = true; } catch (e:Dynamic) {} }
      }
      var targetSlot:Int = isPlayerNote ? 0 : 1;
      var holdLenMs:Float = (event.note.noteData.length != null) ? event.note.noteData.length : 0.0;
      var holdDurSec:Float = (holdLenMs > 35.0) ? (holdLenMs / 1000.0) : 0.0;
      if (dynSingerNames.length > 0) {
        var dir:Int = event.note.noteData.getDirection();
        if (dir >= 0 && dir <= 3) {
          var charDirs:Array<String> = ['singLEFT', 'singDOWN', 'singUP', 'singRIGHT'];
          var propAnim:String = 'anim_' + (dir + 1);
          for (si in 0...dynSingerNames.length) {
            if (dynSingerSlots[si] != targetSlot) continue;
            var sKind:String = dynSingerKinds[si];
            var sName:String = dynSingerNames[si];
            var sObj:Dynamic = resolveTarget(sKind, sName);
            if (sObj != null && sObj.visible) {
              var sKey:String = targetKey(sKind, sName);
              clearAutoIdle(sKey);
              restorePausedDance(sKey, sObj);
              try { sObj.canPlayOtherAnims = true; } catch (e:Dynamic) {}
              var animToPlay:String = (sKind == 'hud' || sKind == 'prop') ? propAnim : charDirs[dir];
              if (sKind == 'hud' || sKind == 'prop') {
                if (sObj.animation != null) sObj.animation.play(animToPlay, true);
              } else {
                try { sObj.playAnimation(animToPlay, true, false); } catch (e:Dynamic) {}
              }
              if (holdDurSec > 0.035) setSingHold(sKey, sKind, sName, animToPlay, holdDurSec, targetSlot);
              else clearSingHold(sKey);
            }
          }
        }
      }
    }
    var k:String = (event.note.noteData != null && event.note.noteData.kind != null) ? event.note.noteData.kind : event.note.kind;
    if (k == null || k == '') return;
    var parts = k.split('_');
    if (parts.length < 2 || parts[0] != 'fmm' || parts[1] != '{{slugEsc}}') return;
    var firedPress:Bool = false;
    var isNeg:Bool = false;
    var isAvoid:Bool = false;
    for (pi in 2...parts.length) {
      var pt = parts[pi];
      if (pt == 'neg') isNeg = true;
      else if (pt == 'avoid') isAvoid = true;
      else if (pt.length > 1 && pt.charAt(0) == 'p') {
        var idx = Std.parseInt(pt.substr(1));
        if (idx != null) { runPack(idx); firedPress = true; }
      }
    }
    if (isAvoid) {
      try { event.doesNotesplash = false; } catch (e:Dynamic) {}
    }
    if (isNeg && !firedPress && PlayState.instance != null && event.note.noteData != null && event.note.noteData.getMustHitNote()) {
      PlayState.instance.health = Math.max(0.0, PlayState.instance.health - 0.35);
    }
  }

  public override function onNoteMiss(event):Void {
    super.onNoteMiss(event);
    if (event == null || event.note == null) return;
    if (event.note.noteData != null && event.note.noteData.getMustHitNote()) {
      var bfObj:Dynamic = resolveTarget('bf', '');
      clearAutoIdle(targetKey('bf', 'bf'));
      clearAutoIdle(targetKey('bf', 'boyfriend'));
      restorePausedDance(targetKey('bf', 'bf'), bfObj);
      restorePausedDance(targetKey('bf', 'boyfriend'), bfObj);
      if (bfObj != null) { try { bfObj.canPlayOtherAnims = true; } catch (e:Dynamic) {} }
    }
    var k:String = (event.note.noteData != null && event.note.noteData.kind != null) ? event.note.noteData.kind : event.note.kind;
    if (k == null || k == '') return;
    var parts = k.split('_');
    if (parts.length < 2 || parts[0] != 'fmm' || parts[1] != '{{slugEsc}}') return;
    var isAvoid:Bool = false;
    for (pi in 2...parts.length) {
      var pt = parts[pi];
      if (pt == 'avoid') isAvoid = true;
      else if (pt.length > 1 && pt.charAt(0) == 'm') {
        var idx = Std.parseInt(pt.substr(1));
        if (idx != null) runPack(idx);
      }
    }
    if (isAvoid) {
      // CRITICAL: PlayState skips `note.handledMiss = true` when event.cancelEvent() is called,
      // so we MUST mark handledMiss = true before canceling to prevent firing every frame!
      try { event.note.handledMiss = true; } catch (e:Dynamic) {}
      try { event.healthChange = 0; } catch (e:Dynamic) {}
      try { event.playSound = false; } catch (e:Dynamic) {}
      try { event.cancelEvent(); } catch (e:Dynamic) { try { event.cancel(); } catch (e2:Dynamic) {} }
    }
  }

  function applyFmmValue(v:Dynamic):Void {
    var ps = PlayState.instance;
    if (ps == null || v == null) return;

    var kind:String = v.kind;

    if (kind == 'flash') {
      var fa:Int = (v.a != null) ? Std.int(v.a) : 255;
      var flashCam:Dynamic = (ps.camHUD != null) ? ps.camHUD : ps.camGame;
      if (flashCam != null) flashCam.flash(FlxColor.fromRGB(Std.int(v.r), Std.int(v.g), Std.int(v.b), fa), v.dur, null, true);
      return;
    }
    if (kind == 'shake') {
      if (ps.camGame != null) ps.camGame.shake(v.intensity, v.dur);
      return;
    }
    if (kind == 'gui') {
      setGuiVisible(v.val == true);
      return;
    }
    if (kind == 'health') {
      var h:Float = ps.health;
      var minH:Float = (v.minH != null) ? v.minH : 0.0;
      if (minH < 0.0) minH = 0.0;
      if (v.op == 'set') h = v.val;
      else if (v.op == 'add') h += v.val;
      else h = Math.max(minH, h - v.val);
      ps.health = Math.max(minH, Math.min(2.0, h));
      return;
    }
    if (kind == 'icon') {
      iconDirty = true;
      applyIconToSlot(Std.int(v.slot), v.id);
      return;
    }
    if (kind == 'swapChar') {
      var newChar = CharacterDataParser.fetchCharacter(v.charId);
      if (newChar == null) return;
      var tNameStr:String = (v.tName != null) ? v.tName : '';
      var oldChar:Dynamic = resolveTarget(v.tKind, tNameStr);
      var prevColor:Int = (oldChar != null) ? oldChar.color : 0xFFFFFF;
      var prevVis:Bool = (oldChar != null) ? oldChar.visible : true;
      var prevAlpha:Float = (oldChar != null) ? oldChar.alpha : 1.0;
      var prevZ:Int = (oldChar != null) ? oldChar.zIndex : 100;
      var prevSX:Float = (oldChar != null && oldChar.scrollFactor != null) ? oldChar.scrollFactor.x : 1.0;
      var prevSY:Float = (oldChar != null && oldChar.scrollFactor != null) ? oldChar.scrollFactor.y : 1.0;
      var prevCams:Dynamic = (oldChar != null && oldChar.cameras != null) ? oldChar.cameras : [ps.camGame];
      var aKey:String = targetKey(v.tKind, tNameStr);
      var fIdx:Int = findActiveAlphaFade(aKey);
      var hasFade:Bool = fIdx >= 0;
      var fTarget:Float = hasFade ? alphaTargets[fIdx] : prevAlpha;
      var fRem:Float = hasFade ? (alphaEndTimes[fIdx] - stageElapsed) : 0.0;
      var fEase:String = hasFade ? alphaEases[fIdx] : 'linear';
      cancelAlphaTween(aKey);
      cancelMoveTween(aKey);
      clearAutoIdle(aKey);
      clearSingHold(aKey);
      if (oldChar != null) {
        try { FlxTween.cancelTweensOf(oldChar); } catch (e:Dynamic) {}
        oldChar.visible = false;
        try { oldChar.characterType = CharacterType.OTHER; } catch (e:Dynamic) {}
        try { characters.remove(oldChar.characterId); } catch (e:Dynamic) {}
        remove(oldChar);
      }
      var cType = (v.tKind == 'bf') ? CharacterType.BF : ((v.tKind == 'gf') ? CharacterType.GF : ((v.tKind == 'dad') ? CharacterType.DAD : CharacterType.OTHER));
      newChar.characterType = cType;
      addCharacter(newChar, cType);
      // Restore active icon immediately so Stage.addCharacter() -> initHealthIcon() NEVER replaces
      // an invisible or BarIconChange icon with a default placeholder icon!
      if (v.tKind == 'bf' && curIconIdP1 != '') applyIconToSlot(1, curIconIdP1);
      else if (v.tKind == 'dad' && curIconIdP2 != '') applyIconToSlot(0, curIconIdP2);
      try { newChar.playAnimation('idle', true, false); } catch (e:Dynamic) {}
      newChar.cameras = prevCams;
      newChar.zIndex = prevZ;
      newChar.scrollFactor.set(prevSX, prevSY);
      if (v.fx != null && v.fy != null) {
        var ox:Float = (newChar.characterOrigin != null) ? newChar.characterOrigin.x : 0.0;
        var oy:Float = (newChar.characterOrigin != null) ? newChar.characterOrigin.y : 0.0;
        newChar.setPosition(v.fx - ox, v.fy - oy);
        if (newChar.originalPosition != null) newChar.originalPosition.set(v.fx - ox, v.fy - oy);
        try { newChar.resetCameraFocusPoint(); } catch (e:Dynamic) {}
      }
      newChar.visible = prevVis;
      newChar.alpha = prevAlpha;
      newChar.color = prevColor;
      if (v.tKind == 'bf') { activeBf = newChar; bfSwapped = (v.charId != initBfId); }
      else if (v.tKind == 'dad') { activeDad = newChar; dadSwapped = (v.charId != initDadId); }
      else if (v.tKind == 'gf') { activeGf = newChar; gfSwapped = (v.charId != initGfId); }
      else if (v.tKind == 'extraChar') setExtraChar(tNameStr, newChar);
      if (hasFade) {
        if (fRem > 0.01) {
          var tw = FlxTween.tween(newChar, { alpha: fTarget }, fRem, { ease: resolveEase(fEase), onComplete: function(t) { clearActiveAlphaFade(aKey); } });
          setActiveAlphaFade(aKey, fTarget, fRem, fEase, tw);
        } else {
          newChar.alpha = fTarget;
        }
      }
      refresh();
      return;
    }

    var obj:Dynamic = resolveTarget(v.tKind, v.tName);
    if (obj == null) return;

    if (kind == 'chartChange') {
      var isCharKind:Bool = (v.tKind == 'bf' || v.tKind == 'dad' || v.tKind == 'gf' || v.tKind == 'extraChar');
      if (isCharKind) {
        if (v.sl == 0) obj.characterType = CharacterType.BF;
        else if (v.sl == 1) obj.characterType = CharacterType.DAD;
        else obj.characterType = CharacterType.OTHER;
      }
      if (v.tKind != 'bf' && v.tKind != 'dad') {
        setDynamicSinger(v.tKind, v.tName, Std.int(v.sl));
      }
      try { obj.playAnimation('idle', true, false); } catch (e:Dynamic) {
        if (obj.animation != null) obj.animation.play('idle', true);
      }
    } else if (kind == 'swapProp') {
      markSwappedSprite(targetKey(v.tKind, v.tName));
      if (v.isAnim == true) {
        var prevAnim:String = (obj.animation != null && obj.animation.curAnim != null) ? obj.animation.curAnim.name : 'idle';
        obj.frames = loadMultiAtlas(v.asset, v.extraAssets);
        if (v.anims != null) {
          var animArr:Array<Dynamic> = v.anims;
          for (an in animArr) {
            obj.animation.addByPrefix(an.name, an.prefix, an.fps, an.looped);
          }
        } else {
          obj.animation.addByPrefix('idle', 'idle_', 24, true);
        }
        if (obj.animation != null && obj.animation.exists(prevAnim)) obj.animation.play(prevAnim, true);
        else if (obj.animation != null) obj.animation.play('idle', true);
        obj.active = true;
      } else {
        obj.loadGraphic(Paths.image(v.asset));
      }
      if (v.tKind == 'hud') {
        var hIdx = getHudIndex(v.tName);
        if (hIdx >= 0 && hudStates[hIdx] != null) {
          if (v.x != null) hudStates[hIdx].x = v.x;
          if (v.y != null) hudStates[hIdx].y = v.y;
          if (v.sx != null) hudStates[hIdx].sx = v.sx;
          if (v.sy != null) hudStates[hIdx].sy = v.sy;
        }
        obj.origin.set(0, 0);
        obj.offset.set(0, 0);
        syncFixedSprites();
      } else {
        if (v.sx != null && v.sy != null) {
          obj.scale.set(v.sx, v.sy);
          if (obj.updateHitbox != null) obj.updateHitbox();
        }
        if (v.x != null && v.y != null) {
          obj.setPosition(v.x, v.y);
        }
      }
      if (v.flipX != null) obj.flipX = (v.flipX == true);
      if (v.flipY != null) obj.flipY = (v.flipY == true);
      if (v.isPixel != null) obj.antialiasing = (v.isPixel != true);
    } else if (kind == 'vis') {
      obj.visible = (v.val == true);
    } else if (kind == 'alpha') {
      var aKey:String = targetKey(v.tKind, v.tName);
      cancelAlphaTween(aKey);
      if (v.dur > 0.01) {
        var tw = FlxTween.tween(obj, { alpha: v.val }, v.dur, { ease: resolveEase(v.ease), onComplete: function(t) { clearActiveAlphaFade(aKey); } });
        setActiveAlphaFade(aKey, v.val, v.dur, v.ease, tw);
      } else {
        obj.alpha = v.val;
      }
    } else if (kind == 'sing') {
      var sKey:String = targetKey(v.tKind, v.tName);
      clearAutoIdle(sKey);
      restorePausedDance(sKey, obj);
      try { obj.canPlayOtherAnims = true; } catch (e:Dynamic) {}
      try {
        obj.playAnimation(v.anim, true, false);
      } catch (e:Dynamic) {
        if (obj.animation != null) obj.animation.play(v.anim, true);
      }
      if (v.holdDur != null && v.holdDur > 0.035) setSingHold(sKey, v.tKind, v.tName, v.anim, v.holdDur, 1);
      else clearSingHold(sKey);
    } else if (kind == 'anim') {
      var isCharKind:Bool = (v.tKind == 'bf' || v.tKind == 'dad' || v.tKind == 'gf' || v.tKind == 'extraChar');
      var dKey:String = targetKey(v.tKind, v.tName);
      clearSingHold(dKey);
      if (isCharKind) {
        var origD:Int = (v.origDance != null) ? Std.int(v.origDance) : 1;
        if (v.anim == 'idle') {
          clearAutoIdle(dKey);
          obj.danceEvery = origD;
          restorePausedDance(dKey, obj);
        } else if (v.holdLast == true) {
          clearAutoIdle(dKey);
          setPausedDance(dKey, origD);
          obj.danceEvery = 0;
        } else {
          // FMM Loop=true on character: play once / for minHold, then automatically return to idle!
          var mh:Float = (v.minHold != null && v.minHold > 0.0) ? v.minHold : 0.5;
          setPausedDance(dKey, origD);
          obj.danceEvery = 0;
          setAutoIdle(dKey, v.tKind, v.tName, v.anim, mh, origD);
        }
      }
      // Always unlock canPlayOtherAnims so explicit ObjectAnimationSet events are never dropped by Bopper.hx!
      try { obj.canPlayOtherAnims = true; } catch (e:Dynamic) {}
      try {
        obj.playAnimation(v.anim, true, false);
      } catch (e:Dynamic) {
        if (obj.animation != null) obj.animation.play(v.anim, true);
      }
    } else if (kind == 'tint') {
      obj.color = FlxColor.fromRGB(Std.int(v.r), Std.int(v.g), Std.int(v.b), 255);
    } else if (kind == 'move') {
      var mKey:String = targetKey(v.tKind, v.tName);
      cancelMoveTween(mKey);
      if (v.isChar == true && v.fx != null && v.fy != null) {
        rememberBaseScale(mKey, obj);
        var ox:Float = (obj.characterOrigin != null) ? obj.characterOrigin.x : 0.0;
        var oy:Float = (obj.characterOrigin != null) ? obj.characterOrigin.y : 0.0;
        var tx:Float = v.fx - ox;
        var ty:Float = v.fy - oy;
        var targetSx:Float = (v.sMulX != null) ? (getBaseScaleX(mKey, 1.0) * v.sMulX) : ((obj.scale != null) ? obj.scale.x : 1.0);
        var targetSy:Float = (v.sMulY != null) ? (getBaseScaleY(mKey, 1.0) * v.sMulY) : ((obj.scale != null) ? obj.scale.y : 1.0);
        var cScaleChanged:Bool = obj.scale != null && (Math.abs(obj.scale.x - targetSx) > 0.005 || Math.abs(obj.scale.y - targetSy) > 0.005);
        if (v.flipY != null) obj.flipY = (v.flipY == true);
        if (v.dur > 0.01) {
          var twP = FlxTween.tween(obj, { x: tx, y: ty }, v.dur, { ease: resolveEase(v.ease) });
          var twS:Dynamic = cScaleChanged ? FlxTween.tween(obj.scale, { x: targetSx, y: targetSy }, v.dur, { ease: resolveEase(v.ease) }) : null;
          setMoveTween(mKey, twP, twS);
        } else {
          obj.setPosition(tx, ty);
          if (cScaleChanged) obj.scale.set(targetSx, targetSy);
        }
      } else if (v.tKind == 'hud') {
        if (v.flipX != null) obj.flipX = (v.flipX == true);
        if (v.flipY != null) obj.flipY = (v.flipY == true);
        var hIdx = getHudIndex(v.tName);
        if (hIdx >= 0 && hudStates[hIdx] != null) {
          var st = hudStates[hIdx];
          var x0:Float = st.x;
          var y0:Float = st.y;
          var sx0:Float = st.sx;
          var sy0:Float = st.sy;
          var tx:Float = (v.x != null) ? v.x : x0;
          var ty:Float = (v.y != null) ? v.y : y0;
          var tsx:Float = (v.sx != null) ? v.sx : sx0;
          var tsy:Float = (v.sy != null) ? v.sy : sy0;
          if (v.dur > 0.01) {
            var twH = FlxTween.num(0.0, 1.0, v.dur, { ease: resolveEase(v.ease) }, function(t:Float) {
              st.x = x0 + (tx - x0) * t;
              st.y = y0 + (ty - y0) * t;
              st.sx = sx0 + (tsx - sx0) * t;
              st.sy = sy0 + (tsy - sy0) * t;
            });
            setMoveTween(mKey, twH, null);
          } else {
            st.x = tx;
            st.y = ty;
            st.sx = tsx;
            st.sy = tsy;
            syncFixedSprites();
          }
        }
      } else {
        if (v.flipX != null) obj.flipX = (v.flipX == true);
        if (v.flipY != null) obj.flipY = (v.flipY == true);
        var scaleChanged:Bool = obj.scale != null && v.sx != null && v.sy != null && (Math.abs(obj.scale.x - v.sx) > 0.005 || Math.abs(obj.scale.y - v.sy) > 0.005);
        if (v.dur > 0.01) {
          var twP = FlxTween.tween(obj, { x: v.x, y: v.y }, v.dur, { ease: resolveEase(v.ease) });
          var twS:Dynamic = scaleChanged ? FlxTween.tween(obj.scale, { x: v.sx, y: v.sy }, v.dur, { ease: resolveEase(v.ease), onComplete: function(t) { if (obj.updateHitbox != null) obj.updateHitbox(); obj.setPosition(v.x, v.y); } }) : null;
          setMoveTween(mKey, twP, twS);
        } else {
          if (scaleChanged) {
            obj.scale.set(v.sx, v.sy);
            if (obj.updateHitbox != null) obj.updateHitbox();
          }
          obj.setPosition(v.x, v.y);
        }
      }
    }
  }

  public override function onSongEvent(scriptEvent):Void {
    super.onSongEvent(scriptEvent);
    if (scriptEvent == null || scriptEvent.eventData == null) return;
    if (scriptEvent.eventData.eventKind != 'FmmEvent') return;
    applyFmmValue(scriptEvent.eventData.value);
  }
}
""";
    }

    private static (string Ease, string? EaseDir) SplitVSliceEase(string? fmmEase)
    {
        string raw = (fmmEase ?? "linear").Trim().ToLowerInvariant();
        if (raw == "default") return ("expo", "Out");
        if (raw == "slow") return ("sine", "Out");
        if (raw == "linear" || raw == "") return ("linear", null);
        string dir = "Out";
        if (raw.EndsWith("inout")) { dir = "InOut"; raw = raw[..^5]; }
        else if (raw.EndsWith("in")) { dir = "In"; raw = raw[..^2]; }
        else if (raw.EndsWith("out")) { dir = "Out"; raw = raw[..^3]; }
        return raw switch
        {
            "circ" => ("circ", dir),
            "quad" => ("quad", dir),
            "cubic" or "cube" => ("cube", dir),
            "quart" => ("quart", dir),
            "quint" => ("quint", dir),
            "sine" => ("sine", dir),
            "expo" => ("expo", dir),
            "bounce" => ("bounce", dir),
            "elastic" => ("elastic", dir),
            "back" => ("back", dir),
            "smoothstep" => ("smoothStep", dir),
            "smootherstep" => ("smootherStep", dir),
            _ => ("linear", null)
        };
    }

    private static string MapVSliceEase(string? fmmEase)
    {
        var (e, d) = SplitVSliceEase(fmmEase);
        return d != null ? e + d : e;
    }

    private static string ToSlug(string text)
    {
        var sb = new StringBuilder();
        bool lastDash = false;
        foreach (char ch in text.ToLowerInvariant())
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= '0' && ch <= '9'))
            {
                sb.Append(ch);
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        string s = sb.ToString().Trim('-');
        return string.IsNullOrEmpty(s) ? "fmm-song" : s;
    }

    private static string EscapeXml(string s) =>
        s.Replace("&", "&amp;").Replace("\"", "&quot;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static void WriteJson(ZipArchive zip, string entryPath, object obj)
    {
        string json = JsonSerializer.Serialize(obj, JsonOpts);
        WriteText(zip, entryPath, json);
    }

    private static void WriteText(ZipArchive zip, string entryPath, string text) =>
        WriteBytes(zip, entryPath, Encoding.UTF8.GetBytes(text));

    private static readonly ConditionalWeakTable<ZipArchive, HashSet<string>> ZipWrittenPaths = new();
    private static readonly ConditionalWeakTable<ZipArchive, string> ZipRootPrefix = new();

    private static void WriteBytes(ZipArchive zip, string entryPath, byte[] bytes)
    {
        string normPath = entryPath.Replace('\\', '/').TrimStart('/');
        if (ZipRootPrefix.TryGetValue(zip, out var rootPrefix) && !string.IsNullOrEmpty(rootPrefix))
            normPath = $"{rootPrefix}/{normPath}";
        var seen = ZipWrittenPaths.GetValue(zip, static _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        if (!seen.Add(normPath)) return;
        bool isPrecompressed = normPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || normPath.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)
            || normPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase)
            || normPath.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase);
        var entry = zip.CreateEntry(normPath, isPrecompressed ? CompressionLevel.NoCompression : CompressionLevel.Optimal);
        using var s = entry.Open();
        s.Write(bytes, 0, bytes.Length);
    }
}
