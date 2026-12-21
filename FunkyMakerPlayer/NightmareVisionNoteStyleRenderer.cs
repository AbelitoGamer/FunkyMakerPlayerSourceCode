using System;

namespace FunkyMakerPlayer
{
    /// <summary>
    /// Nightmare Vision note skin renderer (NMVTeam/NightmareVision, branch dev, read 2026-12-21).
    /// Shares the drawing code with <see cref="CodenameNoteStyleRenderer"/>; only the hold layout differs:
    /// - PlayState.generateSong: holdCrotchet = max(stepCrotchet / holdSubdivisions, 10) (subdivisions 1);
    ///   n = Math.round(sLen / holdCrotchet) and pieces k = 0..n start at strumTime + k * holdCrotchet.
    ///   n = 0 makes no sustain. Piece n is the 'holdend' (isSustainEnd), so the end cap starts at the
    ///   (rounded) end of the hold and hangs past it; pieces 0..n-1 are 'hold' stretched to one step.
    /// - ModManager.updateObject: a sustain's y is its time position with origin.y = 0, so it hangs down
    ///   from there; the body starts at the note centre. Note.clip cuts hit pieces at the strum centre.
    /// - Downscroll: the piece is turned to its direction (angle = -180), i.e. flipped both ways.
    /// - NoteSkin.sustainAlpha is "not functional yet" upstream, so holds are fully opaque.
    /// The atlas, colours and scales come from the skin JSON (<see cref="NightmareVisionNoteSkin"/>).
    /// </summary>
    public class NightmareVisionNoteStyleRenderer : CodenameNoteStyleRenderer
    {
        public NightmareVisionNoteStyleRenderer(NoteStyle style, bool downscroll) : base(style, downscroll) { }

        public override string GetEngineName() => "Nightmare Vision";

        protected override float DefaultAlpha => 1f;

        protected override bool RotateOnDownscroll => true;

        protected override bool LayoutPieces(HoldTiming t)
        {
            _pieceTops.Clear();
            if (t.Duration <= 0f || t.PxPerSec <= 0f || t.NoteStart < 0f) return false;

            double holdMs = Math.Max(15000.0 / Math.Max(1f, t.Bpm), 10.0);
            // Haxe Math.round rounds halves up: floor(x + 0.5)
            int n = (int)Math.Floor(t.Duration * 1000.0 / holdMs + 0.5);
            if (n <= 0) return false;

            for (int k = 0; k <= n; k++)
            {
                double start = t.NoteStart + k * holdMs / 1000.0;
                _pieceTops.Add((float)((start - t.AnchorTime) * t.PxPerSec));
            }
            return true;
        }
    }
}
