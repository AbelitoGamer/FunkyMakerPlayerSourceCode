#nullable enable
using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace FunkyMakerPlayer;

/// <summary>
/// Official Friday Night Funkin' (V-Slice) note style renderer (FunkinCrew/Funkin, branch main, read 2026-12-21:
/// play/notes/SustainTrail.hx, play/notes/NoteHoldCover.hx, play/notes/Strumline.hx).
///
/// Faithfully implements V-Slice's sustain &amp; hold cover rules:
/// - SustainTrail.hx: 8-column hold sheet (<c>[L_body, L_cap, D_body, D_cap, U_body, U_cap, R_body, R_cap]</c>),
///   default <c>alpha = 1.0</c>, separate <c>holdNote.scale</c> &amp; <c>holdNote.offsets</c>,
///   non-pixel <c>endOffset = 0.5</c> / <c>bottomClip = 0.9</c> (end cap sticks out by <c>0.4 * texH * scale</c>),
///   pixel <c>endOffset = 1.0</c> / <c>bottomClip = 1.0</c> (no bottom clip, no 1 px edge trim),
///   and a vertically TILED body (matching <c>drawTriangles(..., repeat=true)</c> so patterned holds never stretch).
/// - NoteHoldCover.hx + Strumline.hx: per-lane <c>start</c> → looping <c>hold</c> → <c>end</c> (player completion
///   spark burst; opponent / early drop cancels immediately), drawn above receptors, holds, and notes (z=40).
/// </summary>
public class VSliceNoteStyleRenderer : INoteStyleRenderer
{
    private enum CoverPhase { None, Start, Loop, End }

    private readonly NoteStyle _style;
    private readonly CoverPhase[] _coverPhase = new CoverPhase[4];
    private readonly float[] _coverTime = new float[4];

    public VSliceNoteStyleRenderer(NoteStyle style, bool downscroll)
    {
        _style = style;
        _ = downscroll;
    }

    public string GetEngineName() => _style.IsPixel ? "V-Slice (Pixel)" : "V-Slice";

    public void DrawArrow(SpriteBatch sb, int lane, float x, float y, float scale, float alpha, Color tint)
    {
        var frame = _style.GetNoteFrame(lane, 0);
        if (frame == null) return;
        var dst = new Rectangle((int)x, (int)y,
            (int)(frame.Source.Width * scale), (int)(frame.Source.Height * scale));
        sb.Draw(frame.Texture, dst, frame.Source, tint * alpha);
    }

    public void DrawReceptor(SpriteBatch sb, int lane, float x, float y, int state, float scale, float alpha)
    {
        var frames = _style.ReceptorFrames[lane, state];
        if (frames == null || frames.Count == 0) return;
        var frame = frames[0];
        var dst = new Rectangle((int)x, (int)y,
            (int)(frame.Source.Width * scale), (int)(frame.Source.Height * scale));
        sb.Draw(frame.Texture, dst, frame.Source, Color.White * alpha);
    }

    public void DrawUpcomingHold(SpriteBatch sb, int lane, float centerX, float arrowY,
                                 float holdLengthPx, float strumY, float laneWidth,
                                 float alpha, float scrollSpeed, float bpm)
    {
        // SustainTrail.hx L221: alpha = 1.0 (overridable via skin.json holdAlpha)
        DrawSustainTrail(sb, lane, centerX, arrowY, holdLengthPx, laneWidth, alpha * (_style.HoldAlpha ?? 1.0f));
    }

    public void DrawActiveHold(SpriteBatch sb, int lane, float centerX, float strumY,
                               float holdLengthPx, float laneWidth, float alpha)
    {
        DrawSustainTrail(sb, lane, centerX, strumY, holdLengthPx, laneWidth, alpha * (_style.HoldAlpha ?? 1.0f));
    }

    /// <summary>
    /// Port of <c>SustainTrail.updateClipping</c> (SustainTrail.hx L284-392):
    /// tiles the body column from the end-cap join back toward the note/strum at 1:1 scale,
    /// then draws the end-cap column with <c>endOffset</c> / <c>bottomClip</c>.
    /// </summary>
    private void DrawSustainTrail(SpriteBatch sb, int lane, float centerX, float startY,
                                  float holdLengthPx, float laneWidth, float alphaTint)
    {
        var holdTex = _style.HoldTexture;
        if (holdTex == null || holdLengthPx <= 0.1f) return;

        int colWidth = holdTex.Width / 8;
        int texHeight = holdTex.Height;
        if (colWidth <= 0 || texHeight <= 0) return;

        float sx = laneWidth > 0f ? laneWidth / NoteRenderer.LANE_WIDTH : 1f;
        float holdScale = (_style.HoldScale ?? _style.NoteScale) * sx;
        if (holdScale <= 0f) return;

        bool isPixel = _style.IsHoldPixel ?? _style.IsPixel;
        float endOffset = isPixel ? 1.0f : 0.5f;
        float bottomClip = isPixel ? 1.0f : 0.9f;

        // SustainTrail.updateHitbox: subtracts noteStyleOffsets
        centerX -= _style.HoldOffset.X * sx;
        startY -= _style.HoldOffset.Y * sx;

        float scaledWidth = colWidth * holdScale;
        int intX = (int)Math.Round(centerX - scaledWidth * 0.5f);
        int intWidth = Math.Max(1, (int)Math.Round(scaledWidth));

        float bottomHeight = texHeight * holdScale * endOffset;
        float partHeight = holdLengthPx - bottomHeight;

        int bodyCol = (lane & 3) * 2;
        int capCol = bodyCol + 1;

        // End-cap source rectangle (SustainTrail.hx L366-389)
        int capSrcBottom = Math.Clamp((int)Math.Round(bottomClip * texHeight), 1, texHeight);
        int capSrcY = partHeight > 0f
            ? 0
            : Math.Clamp((int)Math.Round(((bottomHeight - holdLengthPx) / (holdScale * texHeight)) * texHeight), 0, capSrcBottom);
        int capSrcH = capSrcBottom - capSrcY;
        int capHeight = capSrcH > 0 ? (int)Math.Round(capSrcH * holdScale) : 0;

        // Body source rectangle: trim 1 px top/bottom for smooth linear skins to prevent seam bleed;
        // keep full height for pixel skins (isPixel == true).
        var bodySrc = !isPixel && texHeight > 4
            ? new Rectangle(bodyCol * colWidth, 1, colWidth, texHeight - 2)
            : new Rectangle(bodyCol * colWidth, 0, colWidth, texHeight);

        Color tint = Color.White * alphaTint;
        bool downscroll = NoteRenderer.Downscroll;
        int startIntY = (int)Math.Round(startY);

        if (!downscroll)
        {
            int joinY = partHeight > 0f ? (int)Math.Round(startY + partHeight) : startIntY;

            // Tile body upward from joinY -> startIntY (matches SustainTrail UV v=0 at bottom, wrapping up)
            if (joinY > startIntY)
                DrawTiledBodyUpscroll(sb, holdTex, bodySrc, intX, intWidth, startIntY, joinY, holdScale, tint);

            if (capHeight > 0)
            {
                var capSrc = new Rectangle(capCol * colWidth, capSrcY, colWidth, capSrcH);
                sb.Draw(holdTex, new Rectangle(intX, joinY, intWidth, capHeight), capSrc, tint);
            }
        }
        else
        {
            int joinY = partHeight > 0f ? (int)Math.Round(startY - partHeight) : startIntY;

            // Tile body downward from joinY -> startIntY (flipped vertically)
            if (startIntY > joinY)
                DrawTiledBodyDownscroll(sb, holdTex, bodySrc, intX, intWidth, joinY, startIntY, holdScale, tint);

            if (capHeight > 0)
            {
                var capSrc = new Rectangle(capCol * colWidth, capSrcY, colWidth, capSrcH);
                sb.Draw(holdTex, new Rectangle(intX, joinY - capHeight, intWidth, capHeight),
                    capSrc, tint, 0f, Vector2.Zero, SpriteEffects.FlipVertically, 0f);
            }
        }
    }

    private static void DrawTiledBodyUpscroll(
        SpriteBatch sb, Texture2D tex, Rectangle bodySrc,
        int x, int w, int topY, int bottomY, float scale, Color tint)
    {
        float tileH = Math.Max(1f, bodySrc.Height * scale);
        float curBottom = bottomY;
        while (curBottom > topY + 0.25f)
        {
            float nextTop = curBottom - tileH;
            int dstB = (int)Math.Round(curBottom);
            if (nextTop >= topY)
            {
                int dstT = (int)Math.Round(nextTop);
                int h = dstB - dstT;
                if (h > 0)
                    sb.Draw(tex, new Rectangle(x, dstT, w, h), bodySrc, tint);
                curBottom = nextTop;
            }
            else
            {
                // Top partial tile: clip the upper part so the bottom edge joins seamlessly
                float frac = Math.Clamp((curBottom - topY) / tileH, 0f, 1f);
                int srcH = Math.Clamp((int)Math.Round(bodySrc.Height * frac), 1, bodySrc.Height);
                var partialSrc = new Rectangle(bodySrc.X, bodySrc.Bottom - srcH, bodySrc.Width, srcH);
                int h = dstB - topY;
                if (h > 0)
                    sb.Draw(tex, new Rectangle(x, topY, w, h), partialSrc, tint);
                break;
            }
        }
    }

    private static void DrawTiledBodyDownscroll(
        SpriteBatch sb, Texture2D tex, Rectangle bodySrc,
        int x, int w, int topY, int bottomY, float scale, Color tint)
    {
        float tileH = Math.Max(1f, bodySrc.Height * scale);
        float curTop = topY;
        while (curTop < bottomY - 0.25f)
        {
            float nextBottom = curTop + tileH;
            int dstT = (int)Math.Round(curTop);
            if (nextBottom <= bottomY)
            {
                int dstB = (int)Math.Round(nextBottom);
                int h = dstB - dstT;
                if (h > 0)
                    sb.Draw(tex, new Rectangle(x, dstT, w, h), bodySrc, tint,
                        0f, Vector2.Zero, SpriteEffects.FlipVertically, 0f);
                curTop = nextBottom;
            }
            else
            {
                // Bottom partial tile (closest to receptor on downscroll); because sprite is flipped
                // vertically, the receptor-side edge is the bottom of the unflipped source rectangle.
                float frac = Math.Clamp((bottomY - curTop) / tileH, 0f, 1f);
                int srcH = Math.Clamp((int)Math.Round(bodySrc.Height * frac), 1, bodySrc.Height);
                var partialSrc = new Rectangle(bodySrc.X, bodySrc.Bottom - srcH, bodySrc.Width, srcH);
                int h = bottomY - dstT;
                if (h > 0)
                    sb.Draw(tex, new Rectangle(x, dstT, w, h), partialSrc, tint,
                        0f, Vector2.Zero, SpriteEffects.FlipVertically, 0f);
                break;
            }
        }
    }

    // ── Hold Note Covers (NoteHoldCover.hx + Strumline.hx) ───────────────────

    public void ResetHoldCovers()
    {
        for (int i = 0; i < 4; i++)
        {
            _coverPhase[i] = CoverPhase.None;
            _coverTime[i] = 0f;
        }
    }

    public void OnHoldStart(int lane)
    {
        if (lane < 0 || lane >= 4) return;
        if (_style.HoldCoverStartFrames[lane] is { Count: > 0 })
        {
            _coverPhase[lane] = CoverPhase.Start;
            _coverTime[lane] = 0f;
        }
        else if (_style.HoldCoverLoopFrames[lane] is { Count: > 0 })
        {
            _coverPhase[lane] = CoverPhase.Loop;
            _coverTime[lane] = 0f;
        }
    }

    public void OnHoldComplete(int lane, bool isPlayer)
    {
        if (lane < 0 || lane >= 4) return;
        // Strumline.hx L638-648: player plays holdCoverEnd sparks; opponent kills cover immediately
        if (isPlayer && _style.HoldCoverEndFrames[lane] is { Count: > 0 })
        {
            _coverPhase[lane] = CoverPhase.End;
            _coverTime[lane] = 0f;
        }
        else
        {
            _coverPhase[lane] = CoverPhase.None;
            _coverTime[lane] = 0f;
        }
    }

    public void OnHoldDrop(int lane)
    {
        if (lane < 0 || lane >= 4) return;
        _coverPhase[lane] = CoverPhase.None;
        _coverTime[lane] = 0f;
    }

    public void UpdateHoldCovers(float dt)
    {
        float fps = Math.Max(1f, _style.HoldCoverFps);
        for (int lane = 0; lane < 4; lane++)
        {
            var phase = _coverPhase[lane];
            if (phase == CoverPhase.None) continue;

            _coverTime[lane] += dt;
            if (phase == CoverPhase.Start)
            {
                var startFrames = _style.HoldCoverStartFrames[lane];
                float dur = startFrames != null && startFrames.Count > 0 ? startFrames.Count / fps : 0f;
                if (_coverTime[lane] >= dur)
                {
                    if (_style.HoldCoverLoopFrames[lane] is { Count: > 0 })
                    {
                        _coverPhase[lane] = CoverPhase.Loop;
                        _coverTime[lane] = 0f;
                    }
                    else
                    {
                        _coverPhase[lane] = CoverPhase.None;
                        _coverTime[lane] = 0f;
                    }
                }
            }
            else if (phase == CoverPhase.End)
            {
                var endFrames = _style.HoldCoverEndFrames[lane];
                float dur = endFrames != null && endFrames.Count > 0 ? endFrames.Count / fps : 0f;
                if (_coverTime[lane] >= dur)
                {
                    _coverPhase[lane] = CoverPhase.None;
                    _coverTime[lane] = 0f;
                }
            }
        }
    }

    /// <summary>Draws the active V-Slice Hold Note Cover centered on the receptor (Strumline z=40).</summary>
    public void DrawHoldCover(SpriteBatch sb, int lane, float cx, float cy, float sx, float alpha)
    {
        if (lane < 0 || lane >= 4 || alpha <= 0.01f) return;
        var phase = _coverPhase[lane];
        if (phase == CoverPhase.None) return;

        List<AtlasFrame>? frames = phase switch
        {
            CoverPhase.Start => _style.HoldCoverStartFrames[lane],
            CoverPhase.Loop => _style.HoldCoverLoopFrames[lane],
            CoverPhase.End => _style.HoldCoverEndFrames[lane],
            _ => null,
        };
        if (frames == null || frames.Count == 0) return;

        float fps = Math.Max(1f, _style.HoldCoverFps);
        int rawIdx = (int)(_coverTime[lane] * fps);
        int idx = phase == CoverPhase.Loop
            ? rawIdx % frames.Count
            : Math.Clamp(rawIdx, 0, frames.Count - 1);

        var f = frames[idx];
        float scale = _style.HoldCoverScale * sx;
        var pivot = _style.HoldCoverPivot[lane];
        float drawX = cx + (-f.OffsetX - pivot.X) * scale;
        float drawY = cy + (-f.OffsetY - pivot.Y) * scale;

        sb.Draw(f.Texture, new Vector2(drawX, drawY), f.Source, Color.White * alpha,
            0f, Vector2.Zero, scale, SpriteEffects.None, 0f);
    }
}
