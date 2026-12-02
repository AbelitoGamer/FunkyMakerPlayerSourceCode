using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Fork: the level format tag of the Freeplay rows (FNMM / FMP / FML / ZIP / RAR / FOLDER) and the
/// "..." option that converts a level to the new .FML format (<see cref="FmlConverter"/>). The
/// conversion asks first (reusing the import modal), runs in the background behind a progress box,
/// then replaces the original (Recycle Bin on Windows) and moves its Freeplay record to the new file.
/// </summary>
public partial class FreeplayMenu
{
    private static readonly ConcurrentDictionary<string, string> _formatCache = new(StringComparer.OrdinalIgnoreCase);

    private bool   _modalIsConvert;
    private string _convertModalPath = "";
    private Task<string>? _convertTask;
    private string _convertSource = "";
    private string _convertName = "";
    private volatile float _convertProgress;
    private volatile string _convertStep = "";

    /// <summary>A level is being converted: Freeplay waits behind the progress box.</summary>
    private bool Converting => _convertTask != null;

    /// <summary>Short tag of a level's format for its row; null for osu! songs and online-only songs.</summary>
    private string? LevelFormatTag(string path)
    {
        if (OsuTab || !OnDevice(path)) return null;
        return _formatCache.GetOrAdd(path, p =>
        {
            if (Directory.Exists(p)) return FmlConverter.IsFmlFolder(p) ? "FML" : "FOLDER";
            string ext = Path.GetExtension(p).TrimStart('.').ToUpperInvariant();
            return ext.Length > 0 ? ext : "?";
        });
    }

    /// <summary>Draws the format tag right-aligned at <paramref name="right"/>; returns the new right edge.</summary>
    private int DrawFormatTag(SpriteBatch sb, string path, int right, int pillY, int pillH, int pillFont, float s, float alpha, bool sel)
    {
        string? tag = LevelFormatTag(path);
        if (tag == null) return right;
        bool fml = tag == "FML";
        var sz = MeasureText(tag, pillFont);
        int w = (int)sz.X + UiScale.Px(10, s);
        var r = new Rectangle(right - w, pillY, w, pillH);
        Color accent = fml ? new Color(80, 240, 160) : new Color(150, 150, 180);
        DrawRect(sb, r.X, r.Y, r.Width, r.Height, new Color(16, 16, 28) * ((sel ? 0.9f : 0.7f) * alpha));
        DrawRect(sb, r.X, r.Y, r.Width, 1, accent * (0.6f * alpha));
        DrawText(sb, tag, new Vector2(r.X + (w - sz.X) / 2f, r.Y + (pillH - sz.Y) / 2f), accent * ((sel ? 1f : 0.8f) * alpha), pillFont);
        return r.X - UiScale.Px(6, s);
    }

    /// <summary>Asks before converting the level at <paramref name="index"/> to .FML.</summary>
    private void OpenConvertModal(int index)
    {
        if (index < 0 || index >= _paths.Count || Converting) return;
        _convertModalPath     = _paths[index];
        _importModalLevelName = _names[index];
        _importModalCount     = 1;
        _modalIsDelete        = false;
        _modalIsConvert       = true;
        _importModalSelection = 1; // default to "NO"
        _importModalAnim      = 0f;
        _importModalOpen      = true;
        ResetInputCooldown();
    }

    /// <summary>The convert modal's lines under the level name.</summary>
    private static string[] ConvertModalLines() => new[]
    {
        "El nivel se convertira al formato nuevo de niveles para Funky Maker: Mobile! (.FML).",
        "Dejara de ser editable, pero a cambio consumira menos memoria.",
        OperatingSystem.IsWindows() ? "El archivo original ira a la Papelera de reciclaje." : "El archivo original se borrara.",
    };

    private void StartConvert()
    {
        string path = _convertModalPath;
        _modalIsConvert = false;
        _convertModalPath = "";
        if (string.IsNullOrEmpty(path) || Converting) return;
        _convertSource = path;
        _convertName = _importModalLevelName;
        _convertProgress = 0f;
        _convertStep = "Preparando...";
        StopPreview(); // it may be reading the level that is about to be replaced
        _convertTask = Task.Run(() => FmlConverter.Convert(path, (p, step) => { _convertProgress = p; _convertStep = step; }));
    }

    /// <summary>Called every frame while converting; finishes up once the task is done.</summary>
    private void PollConvert()
    {
        var task = _convertTask;
        if (task == null || !task.IsCompleted) return;
        _convertTask = null;
        string source = _convertSource, name = _convertName;
        if (task.IsFaulted || task.IsCanceled)
        {
            var ex = task.Exception?.GetBaseException();
            Console.WriteLine($"[FmlConverter] {name} failed: {ex}");
            ShowToast($"No se pudo convertir {name}: {ex?.Message ?? "cancelado"}");
            return;
        }

        string dest = task.Result;
        FreeplayData.Instance.MoveLevel(source, dest);
        _formatCache.TryRemove(source, out _);
        string note = "";
        bool samePath = string.Equals(Path.GetFullPath(source).TrimEnd('/', '\\'), Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase);
        if (!samePath)
        {
            var outcome = LevelFiles.Delete(source, out string error);
            if (outcome == LevelFiles.DeleteOutcome.Failed)
                note = $" (el original sigue ahi: {error})";
        }
        Refresh();
        string full = Path.GetFullPath(dest);
        int idx = _paths.FindIndex(p => string.Equals(Path.GetFullPath(p), full, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) { _selected = idx; _manualScroll = false; }
        LevelsDeleted = true; // other level lists refresh too
        ShowToast($"{name} convertido a .FML{note}");
    }

    /// <summary>Word-wraps <paramref name="text"/> to <paramref name="maxW"/> pixels.</summary>
    private List<string> WrapText(string text, int fontSize, float maxW)
    {
        var lines = new List<string>();
        string line = "";
        foreach (var word in text.Split(' '))
        {
            string tryLine = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && MeasureText(tryLine, fontSize).X > maxW)
            {
                lines.Add(line);
                line = word;
            }
            else line = tryLine;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
    }

    /// <summary>The box shown while a level converts (nothing else can be used meanwhile).</summary>
    private void DrawConvertProgress(SpriteBatch sb, int sw, int sh, float s)
    {
        if (!Converting || (_font == null && _fontRenderer == null)) return;
        DrawRect(sb, 0, 0, sw, sh, new Color(8, 8, 16) * 0.8f);
        int w = Math.Clamp((int)(sw * 0.44f), UiScale.Px(420, s), UiScale.Px(680, s));
        int h = UiScale.Px(170, s);
        int x = (sw - w) / 2, y = (sh - h) / 2;
        DrawRect(sb, x - 3, y - 3, w + 6, h + 6, new Color(80, 240, 160) * 0.35f);
        DrawRect(sb, x, y, w, h, new Color(24, 22, 38) * 0.98f);
        DrawRect(sb, x, y, w, UiScale.Px(4, s, 2), new Color(80, 240, 160));

        int headerSize = UiScale.FontPx(18, s);
        string header = "CONVIRTIENDO A .FML";
        var hs = MeasureText(header, headerSize);
        DrawText(sb, header, new Vector2(x + (w - hs.X) / 2f, y + UiScale.Px(18, s)), new Color(255, 215, 0), headerSize);

        int nameSize = UiScale.FontPx(22, s);
        string name = TruncateText(Safe(_convertName), nameSize, w - UiScale.Px(48, s));
        var ns = MeasureText(name, nameSize);
        float ny = y + UiScale.Px(18, s) + hs.Y + UiScale.Px(8, s);
        DrawText(sb, name, new Vector2(x + (w - ns.X) / 2f, ny), new Color(80, 240, 160), nameSize);

        int barH = UiScale.Px(10, s, 6);
        int barX = x + UiScale.Px(32, s), barW = w - UiScale.Px(64, s);
        int barY = (int)(ny + ns.Y + UiScale.Px(14, s));
        float p = Math.Clamp(_convertProgress, 0f, 1f);
        DrawRect(sb, barX, barY, barW, barH, new Color(40, 40, 60));
        DrawRect(sb, barX, barY, (int)(barW * p), barH, new Color(80, 240, 160));

        int stepSize = UiScale.FontPx(15, s);
        string step = TruncateText(Safe($"{_convertStep}  {p * 100f:0}%"), stepSize, barW);
        var ss = MeasureText(step, stepSize);
        DrawText(sb, step, new Vector2(x + (w - ss.X) / 2f, barY + barH + UiScale.Px(10, s)), Color.White * 0.75f, stepSize);
    }
}
