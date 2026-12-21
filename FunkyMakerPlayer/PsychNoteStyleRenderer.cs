using System;

namespace FunkyMakerPlayer
{
    /// <summary>
    /// Psych Engine (0.7 / 1.0) note style renderer (ShadowMario/FNF-PsychEngine, branch main, read 2026-12-21:
    /// states/PlayState.hx L1387-1422, objects/Note.hx L253-335 + L461-521).
    /// Shares the drawing pipeline with <see cref="CodenameNoteStyleRenderer"/> with Psych's exact sustain rules:
    /// - PlayState.generateSong: curStepCrochet = 15000 / BPM; roundSus = Math.round(sustainLength / curStepCrochet).
    ///   Creates exactly roundSus pieces k = 0..roundSus-1 at strumTime + k * curStepCrochet:
    ///   pieces 0..roundSus-2 are stretched 'hold' body segments (1 step each); piece roundSus-1 is 'holdend'.
    ///   When roundSus == 0 (&lt; 0.5 step), falls back to the single-span layout so short holds stay visible.
    /// - Note.hx L255: alpha = 0.6; L257: downscroll sets flipY = true (no horizontal flip).
    /// - Note.hx L290/L328/L286: non-pixel 'holdend' keeps scale.x = 0.7 and scale.y = 1.0 (end cap ratio 1/0.7),
    ///   while pixel 'holdend' keeps 1:1 daPixelZoom (6x) with no edge-row trimming on its 7x6 pixel tiles.
    /// </summary>
    public class PsychNoteStyleRenderer : CodenameNoteStyleRenderer
    {
        public PsychNoteStyleRenderer(NoteStyle style, bool downscroll) : base(style, downscroll) { }

        public override string GetEngineName() => _style.IsPixel ? "Psych Engine (Pixel)" : "Psych Engine";

        protected override float DefaultAlpha => 0.6f;

        protected override bool RotateOnDownscroll => false;

        protected override bool TrimHoldEdges => !_style.IsPixel;

        protected override float EndCapScaleYRatio => _style.IsPixel ? 1f : (1f / 0.7f);

        protected override bool LayoutPieces(HoldTiming t)
        {
            _pieceTops.Clear();
            if (t.Duration <= 0f || t.PxPerSec <= 0f || t.NoteStart < 0f) return false;

            double stepMs = Math.Max(1.0, 15000.0 / Math.Max(1f, t.Bpm));
            // Haxe Math.round rounds halves up: floor(x + 0.5)
            int roundSus = (int)Math.Floor(t.Duration * 1000.0 / stepMs + 0.5);
            if (roundSus <= 0) return false;

            for (int k = 0; k < roundSus; k++)
            {
                double start = t.NoteStart + k * stepMs / 1000.0;
                _pieceTops.Add((float)((start - t.AnchorTime) * t.PxPerSec));
            }
            return true;
        }
    }
}
