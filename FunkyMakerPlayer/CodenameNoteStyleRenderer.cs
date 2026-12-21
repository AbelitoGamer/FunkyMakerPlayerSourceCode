using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace FunkyMakerPlayer
{
    /// <summary>
    /// Codename Engine note style renderer. Holds follow CodenameCrew/CodenameEngine `main`
    /// (read 2026-12-21; Note.hx at a841c8c3), not the older local copies:
    /// - StrumLine.generate cuts a sustain into one piece per step (see <see cref="LayoutPieces"/>).
    /// - Note.hx: every piece but the last plays 'hold' ('purple hold piece'...) stretched to its
    ///   step; the last plays 'holdend' at its natural size, so the end cap starts at the last step.
    /// - Hit sustains are clipped at the strum centre (Note.updateSustainClip); alpha 0.6.
    /// NoteRenderer passes the timing with <see cref="SetHoldTiming"/>. Without it, or for sustains
    /// of 0.75 step or less (Codename draws none, but here the player still has to hold them),
    /// the old layout is used: one stretched body and the cap ending at the hold's exact end.
    /// </summary>
    public class CodenameNoteStyleRenderer : INoteStyleRenderer
    {
        /// <summary>Note.hx sets alpha = 0.6 on sustain pieces.</summary>
        public const float DefaultHoldAlpha = 0.6f;

        protected readonly NoteStyle _style;
        private readonly bool _downscroll;
        
        // Cache hold piece and end frames from atlas
        private readonly AtlasFrame?[] _holdPieceFrames = new AtlasFrame?[4];  // body sprites
        private readonly AtlasFrame?[] _holdEndFrames = new AtlasFrame?[4];    // end cap sprites
        
        public CodenameNoteStyleRenderer(NoteStyle style, bool downscroll)
        {
            _style = style;
            _downscroll = downscroll;
            
            // Load hold frames from atlas like Codename Engine does
            // Note.hx lines 172-190: animation.addByPrefix('hold', 'purple hold piece')
            LoadHoldFramesFromAtlas();
        }
        
        private void LoadHoldFramesFromAtlas()
        {
            Console.WriteLine($"[CodenameRenderer] ═══ LoadHoldFramesFromAtlas ═══");
            Console.WriteLine($"  HoldPieceFrames null? {_style.HoldPieceFrames == null}");
            Console.WriteLine($"  HoldEndFrames null? {_style.HoldEndFrames == null}");
            
            if (_style.HoldPieceFrames != null && _style.HoldEndFrames != null)
            {
                // Frames already loaded by NoteStyle
                for (int i = 0; i < 4; i++)
                {
                    _holdPieceFrames[i] = _style.HoldPieceFrames[i];
                    _holdEndFrames[i] = _style.HoldEndFrames[i];
                }
                
                Console.WriteLine($"[CodenameRenderer] ✓ Copied frames from NoteStyle");
                for (int i = 0; i < 4; i++)
                {
                    Console.WriteLine($"  Lane {i}: piece={_holdPieceFrames[i]?.Name ?? "NULL"}, end={_holdEndFrames[i]?.Name ?? "NULL"}");
                }
            }
            else
            {
                Console.WriteLine($"[CodenameRenderer] ✗ Arrays are NULL!");
            }
            Console.WriteLine($"[CodenameRenderer] ═══════════════════════════");
        }
        
        public virtual string GetEngineName() => "Codename Engine";

        /// <summary>Hold alpha when skin.json has no "holdAlpha".</summary>
        protected virtual float DefaultAlpha => DefaultHoldAlpha;

        /// <summary>
        /// Downscroll look: Codename mirrors positions and sets flipY (false); engines that turn the
        /// sustain by its angle (Nightmare Vision: angle = -180) also mirror it horizontally (true).
        /// </summary>
        protected virtual bool RotateOnDownscroll => false;

        /// <summary>Trim 1 px edge rows off hold sprites to hide anti-aliased seams (off for pixel skins).</summary>
        protected virtual bool TrimHoldEdges => true;

        /// <summary>
        /// Extra Y scale factor applied to the hold end cap relative to noteScale.
        /// Psych Engine non-pixel sustains keep scale.x = 0.7 and scale.y = 1.0 on 'holdend' (1 / 0.7).
        /// </summary>
        protected virtual float EndCapScaleYRatio => 1f;
        
        public void DrawArrow(SpriteBatch sb, int lane, float x, float y, float scale, float alpha, Color tint)
        {
            // Codename uses same arrow system as FMM (atlas frames)
            var frame = _style.GetNoteFrame(lane, 0);
            if (frame == null) return;
            
            var src = frame.Source;
            var dst = new Rectangle((int)x, (int)y, 
                                   (int)(frame.Source.Width * scale), 
                                   (int)(frame.Source.Height * scale));
            
            sb.Draw(frame.Texture, dst, src, tint * alpha);
        }
        
        public void DrawReceptor(SpriteBatch sb, int lane, float x, float y, int state, float scale, float alpha)
        {
            // Codename receptors same as FMM
            var frames = _style.ReceptorFrames[lane, state];
            if (frames == null || frames.Count == 0) return;
            
            var frame = frames[0];
            var src = frame.Source;
            var dst = new Rectangle((int)x, (int)y,
                                   (int)(frame.Source.Width * scale),
                                   (int)(frame.Source.Height * scale));
            
            sb.Draw(frame.Texture, dst, src, Color.White * alpha);
        }
        
        public void DrawUpcomingHold(SpriteBatch sb, int lane, float centerX, float arrowY, 
                                    float holdLengthPx, float strumY, float laneWidth, 
                                    float alpha, float scrollSpeed, float bpm)
        {
            var pieceFrame = _holdPieceFrames[lane];
            var endFrame = _holdEndFrames[lane];
            
            if (pieceFrame == null || endFrame == null) return;
            
            float sx = laneWidth > 0f ? laneWidth / NoteRenderer.LANE_WIDTH : 1f;
            float noteScale = _style.NoteScale * sx;
            
            float holdAlpha = alpha * (_style.HoldAlpha ?? DefaultAlpha);

            var timing = _timing;
            _timing = null;
            if (timing is { } t && LayoutPieces(t))
            {
                DrawSustain(sb, pieceFrame, endFrame, centerX, arrowY, noteScale, holdAlpha, t.MaxPx);
                return;
            }

            DrawCodenameHold(sb, pieceFrame, endFrame, lane, centerX, arrowY,
                           holdLengthPx, noteScale, holdAlpha, scrollSpeed);
        }
        
        private void DrawCodenameHold(SpriteBatch sb, AtlasFrame pieceFrame, AtlasFrame endFrame,
                                     int lane, float centerX, float holdStartY, float holdLengthPx,
                                     float noteScale, float alphaTint, float scrollSpeed)
        {
            if (holdLengthPx <= 0.5f) return;

            var pieceSrc = pieceFrame.Source;
            var endSrc = endFrame.Source;
            
            // Trim 1px top/bottom of pieceSrc so anti-aliased edge rows (e.g. row 43 with Alpha=127
            // in some Codename skins) are never stretched into a dark horizontal seam above the endcap.
            var cleanPieceSrc = TrimHoldEdges && pieceSrc.Height > 4
                ? new Rectangle(pieceSrc.X, pieceSrc.Y + 1, pieceSrc.Width, pieceSrc.Height - 2)
                : pieceSrc;
            var cleanEndSrc = TrimHoldEdges && endSrc.Height > 4
                ? new Rectangle(endSrc.X, endSrc.Y + 1, endSrc.Width, endSrc.Height - 1)
                : endSrc;
            
            // Width for piece (body)
            float scaledWidth = cleanPieceSrc.Width * noteScale;
            
            // End cap has its own natural dimensions (preserve scaled aspect ratio, never squish)
            float capScaleY = noteScale * EndCapScaleYRatio;
            float scaledEndWidth = cleanEndSrc.Width * noteScale;
            float fullCapHeight = cleanEndSrc.Height * capScaleY;
            
            // Reserve full endcap height so the endcap stays 100% intact while body > 0,
            // and smoothly clips from the top as the final pixels enter the receptor.
            float partHeight = holdLengthPx - fullCapHeight;
            
            float consumedRatio = partHeight >= 0f
                ? 0f
                : 1f - (holdLengthPx / Math.Max(1f, fullCapHeight));
            consumedRatio = Math.Clamp(consumedRatio, 0f, 1f);
            
            int capClipY = (int)Math.Round(consumedRatio * cleanEndSrc.Height);
            int capClipH = cleanEndSrc.Height - capClipY;
            if (capClipH <= 0) return;
            
            var clippedEndSrc = new Rectangle(cleanEndSrc.X, cleanEndSrc.Y + capClipY, cleanEndSrc.Width, capClipH);
            int capHeight = (int)Math.Round(capClipH * capScaleY);
            if (capHeight <= 0) return;
            
            Color tint = Color.White * alphaTint;
            
            int intX = (int)Math.Round(centerX - scaledWidth / 2f);
            int intWidth = (int)Math.Round(scaledWidth);
            
            int endX = (int)Math.Round(centerX - scaledEndWidth / 2f);
            int endWidth = (int)Math.Round(scaledEndWidth);
            
            bool downscroll = NoteRenderer.Downscroll;
            
            if (!downscroll)
            {
                // UPSCROLL: body from startIntY to joinY, end cap from joinY to joinY + capHeight (0 gap, 0 overlap)
                int startIntY = (int)Math.Round(holdStartY);
                int joinY = partHeight > 0f ? (int)Math.Round(holdStartY + partHeight) : startIntY;
                int bodyH = joinY - startIntY;
                
                if (bodyH > 0)
                {
                    sb.Draw(pieceFrame.Texture,
                        new Rectangle(intX, startIntY, intWidth, bodyH),
                        cleanPieceSrc, tint);
                }
                
                sb.Draw(endFrame.Texture,
                    new Rectangle(endX, joinY, endWidth, capHeight),
                    clippedEndSrc, tint);
            }
            else
            {
                // DOWNSCROLL: body from joinY to startIntY, end cap from joinY - capHeight to joinY (0 gap, 0 overlap)
                int startIntY = (int)Math.Round(holdStartY);
                int joinY = partHeight > 0f ? (int)Math.Round(holdStartY - partHeight) : startIntY;
                int bodyH = startIntY - joinY;
                
                if (bodyH > 0)
                {
                    sb.Draw(pieceFrame.Texture,
                        new Rectangle(intX, joinY, intWidth, bodyH),
                        cleanPieceSrc, tint, 0f, Vector2.Zero, SpriteEffects.FlipVertically, 0f);
                }
                
                sb.Draw(endFrame.Texture,
                    new Rectangle(endX, joinY - capHeight, endWidth, capHeight),
                    clippedEndSrc, tint, 0f, Vector2.Zero, SpriteEffects.FlipVertically, 0f);
            }
        }
        
        public void DrawActiveHold(SpriteBatch sb, int lane, float centerX, float strumY, 
                                  float holdLengthPx, float laneWidth, float alpha)
        {
            var pieceFrame = _holdPieceFrames[lane];
            var endFrame = _holdEndFrames[lane];
            
            if (pieceFrame == null || endFrame == null) return;
            
            float sx = laneWidth > 0f ? laneWidth / NoteRenderer.LANE_WIDTH : 1f;
            float noteScale = _style.NoteScale * sx;
            
            float holdAlpha = alpha * (_style.HoldAlpha ?? DefaultAlpha);

            var timing = _timing;
            _timing = null;
            if (timing is { } t && LayoutPieces(t))
            {
                DrawSustain(sb, pieceFrame, endFrame, centerX, strumY, noteScale, holdAlpha, t.MaxPx);
                return;
            }

            DrawCodenameHold(sb, pieceFrame, endFrame, lane, centerX, strumY,
                           holdLengthPx, noteScale, holdAlpha, 1.0f);
        }

        // ── Codename sustain layout (StrumLine.generate / Note.hx / Strum.hx) ──────────

        /// <summary>Hold timing NoteRenderer gives before each hold draw (used once).</summary>
        protected readonly struct HoldTiming
        {
            public readonly float NoteStart, Duration, AnchorTime, PxPerSec, Bpm, MaxPx;
            public HoldTiming(float noteStart, float duration, float anchorTime, float pxPerSec, float bpm, float maxPx)
            {
                NoteStart = noteStart; Duration = duration; AnchorTime = anchorTime;
                PxPerSec = pxPerSec; Bpm = bpm; MaxPx = maxPx;
            }
        }

        private HoldTiming? _timing;

        /// <summary>Start offsets (px along the scroll, from the anchor) of each sustain piece; the last is the hold end.</summary>
        protected readonly List<float> _pieceTops = new();

        /// <summary>
        /// Gives the next <see cref="DrawUpcomingHold"/> / <see cref="DrawActiveHold"/> call the timing it
        /// needs to lay the hold out like Codename. <paramref name="anchorTime"/> is the song time at the
        /// anchor Y (the note's start for an upcoming hold, the current song time for a held one);
        /// <paramref name="pxPerSec"/> converts seconds to pixels; nothing is drawn past
        /// <paramref name="maxPx"/> from the anchor (stage strumline fade).
        /// Without it the renderer keeps the old layout (end cap ending exactly at the hold's end).
        /// </summary>
        public void SetHoldTiming(float noteStart, float duration, float anchorTime, float pxPerSec, float bpm, float maxPx)
            => _timing = new HoldTiming(noteStart, duration, anchorTime, pxPerSec, bpm, maxPx);

        /// <summary>
        /// StrumLine.generate: a sustain longer than 0.75 step is cut into pieces of one step
        /// (15000 / BPM ms) while more than 10 ms is left, each starting at noteTime + (sLen - len).
        /// False when Codename creates no pieces (0.75 step or shorter).
        /// </summary>
        protected virtual bool LayoutPieces(HoldTiming t)
        {
            _pieceTops.Clear();
            if (t.Duration <= 0f || t.PxPerSec <= 0f || t.NoteStart < 0f) return false;

            double stepMs = Math.Max(1.0, 15000.0 / Math.Max(1f, t.Bpm));
            double sLen = t.Duration * 1000.0;
            if (sLen <= stepMs * 0.75) return false;

            double len = sLen;
            while (len > 10.0)
            {
                double start = t.NoteStart + (sLen - len) / 1000.0;
                _pieceTops.Add((float)((start - t.AnchorTime) * t.PxPerSec));
                len -= Math.Min(len, stepMs);
            }
            return _pieceTops.Count > 0;
        }

        /// <summary>
        /// Draws the pieces from <see cref="_pieceTops"/>. Every piece but the last is the
        /// 'hold piece' stretched to its step (Note.updateSustain: scale.y = sustainLength * 0.45 *
        /// |speed| / frameHeight); the last is the 'hold end' at its natural size, starting at the
        /// last step, so it can end before or after the hold's real end, as in Codename.
        /// A piece's top sits at the anchor + its distance (Strum.updateNotePos adds height * 0.5,
        /// Note.draw subtracts origin), so the body starts at the note centre. Only [0, maxPx] is
        /// drawn: for a held note the anchor is the strum, which is Note.updateSustainClip's clip line.
        /// </summary>
        private void DrawSustain(SpriteBatch sb, AtlasFrame piece, AtlasFrame end, float centerX,
                                 float anchorY, float scale, float alpha, float maxPx)
        {
            Color tint = Color.White * alpha;
            bool down = NoteRenderer.Downscroll;
            bool flipX = down && RotateOnDownscroll;
            // Anything this far from the anchor is off screen in both scroll directions.
            float far = sb.GraphicsDevice.Viewport.Height + Math.Abs(anchorY) + 64f;
            float limit = Math.Min(maxPx, far);
            int last = _pieceTops.Count - 1;

            // 1 px edge rows trimmed, as before: some skins have half-transparent edge rows that
            // would show as seams between pieces (disabled for pixel skins whose tiles are ~6 px tall).
            var pieceSrc = TrimHoldEdges ? TrimRows(piece.Source, 1, 1) : piece.Source;
            for (int k = 0; k < last; k++)
            {
                float top = _pieceTops[k], bottom = _pieceTops[k + 1];
                if (bottom <= 0f) continue;
                if (top >= limit) break;
                DrawSpan(sb, piece, pieceSrc, centerX, anchorY, top, bottom, scale, limit, tint, down, flipX);
            }

            // Hold end: frame top at the last piece's start; the visible pixels start -frameY below it.
            var endSrc = TrimHoldEdges ? TrimRows(end.Source, 1, 0) : end.Source;
            float capScaleY = scale * EndCapScaleYRatio;
            float capTop = _pieceTops[last] - end.OffsetY * capScaleY;
            if (capTop < limit)
                DrawSpan(sb, end, endSrc, centerX, anchorY, capTop, capTop + endSrc.Height * capScaleY,
                         scale, limit, tint, down, flipX);
        }

        private static Rectangle TrimRows(Rectangle r, int top, int bottom)
            => r.Height > 4 ? new Rectangle(r.X, r.Y + top, r.Width, r.Height - top - bottom) : r;

        /// <summary>
        /// Draws <paramref name="src"/> stretched over [uTop, uBottom] (offsets along the scroll from
        /// <paramref name="anchorY"/>), clipped to [0, limit]. Centred on the lane with the XML frame
        /// size and frameX offset (Flixel centres the frame, not the trimmed pixels). Downscroll mirrors
        /// the position and flips the sprite (HudCamera.downscroll + Note.flipY).
        /// </summary>
        private static void DrawSpan(SpriteBatch sb, AtlasFrame frame, Rectangle src, float centerX,
                                     float anchorY, float uTop, float uBottom, float scaleX, float limit,
                                     Color tint, bool down, bool flipX)
        {
            float scaleY = (uBottom - uTop) / src.Height;
            if (scaleY <= 0f) return;
            float u0 = Math.Max(uTop, 0f), u1 = Math.Min(uBottom, limit);
            if (u1 <= u0) return;

            int r0 = Math.Clamp((int)Math.Round((u0 - uTop) / scaleY), 0, src.Height);
            int r1 = Math.Clamp((int)Math.Round((u1 - uTop) / scaleY), 0, src.Height);
            if (r1 <= r0) return;
            // A clipped edge sits exactly on the clip line (the strum), so nothing pokes past it.
            float uA = r0 == 0 ? uTop : u0;
            float uB = r1 == src.Height ? uBottom : u1;

            int yA, yB;
            if (!down) { yA = (int)Math.Round(anchorY + uA); yB = (int)Math.Round(anchorY + uB); }
            else       { yA = (int)Math.Round(anchorY - uB); yB = (int)Math.Round(anchorY - uA); }
            if (yB <= yA) return;

            int frameW = frame.FrameW > 0 ? frame.FrameW : frame.Source.Width;
            // Visible pixels start -frameX into the frame; turned 180° they mirror inside it
            float contentX = flipX ? frameW + frame.OffsetX - src.Width : -frame.OffsetX;
            float left = centerX - frameW * scaleX / 2f + contentX * scaleX;
            int xA = (int)Math.Round(left);
            int xB = (int)Math.Round(left + src.Width * scaleX);
            if (xB <= xA) return;

            sb.Draw(frame.Texture, new Rectangle(xA, yA, xB - xA, yB - yA),
                new Rectangle(src.X, src.Y + r0, src.Width, r1 - r0), tint, 0f, Vector2.Zero,
                !down ? SpriteEffects.None
                      : flipX ? SpriteEffects.FlipVertically | SpriteEffects.FlipHorizontally
                              : SpriteEffects.FlipVertically, 0f);
        }
    }
}
