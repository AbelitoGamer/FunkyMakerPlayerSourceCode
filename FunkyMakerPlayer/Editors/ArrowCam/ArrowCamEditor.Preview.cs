using FunkyMakerPlayer.Managers;
using FunkyMakerPlayer.UI;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;

namespace FunkyMakerPlayer.Editors.ArrowCam
{
    /// <summary>
    /// Stage preview: the real scene through <see cref="FnmmSceneRenderer"/> and a real
    /// <see cref="EventProcessor"/> on the generated level. Unlike the Chart Editor preview, notes also
    /// fire their onPress action packs (every strumline, as if all were hit), and a seek replays the last
    /// seconds frame by frame, so the camera shown is the one the game would have at that moment.
    /// </summary>
    public sealed partial class ArrowCamEditor
    {
        /// <summary>Seconds replayed before the target time on a seek (camera transitions are rarely longer).</summary>
        private const float PREROLL = 3f;
        /// <summary>Longest step of the replay (camera lerps are frame-rate independent, so steps only need to stop at notes and events).</summary>
        private const float PREROLL_MAX_STEP = 0.25f;

        private FnmmLevel? _previewLevel;
        private readonly Dictionary<string, Dictionary<int, SpriteTextureCacheEntry>> _spriteCache = new(StringComparer.OrdinalIgnoreCase);
        private Dictionary<string, List<Texture2D>> _texCache = new(StringComparer.OrdinalIgnoreCase);
        private SpriteAnimator?[] _animators = Array.Empty<SpriteAnimator?>();
        private EventProcessor? _previewEvents;
        private CameraManager? _previewCam;
        private RenderTarget2D? _previewTarget;
        private int _previewW = 1280, _previewH = 720;
        private bool _previewInitialized;
        private bool _previewNeedsRebuild = true;
        private bool _previewNeedsSeek = true;
        private float _previewTime = -1f;

        private bool PreviewReady => _previewInitialized && _previewLevel != null && _previewEvents != null && _previewCam != null;

        private void EnsurePreviewLoaded(GraphicsDevice gd)
        {
            if (_previewInitialized || _level == null) return;
            _previewInitialized = true;
            try
            {
                _previewLevel = FnmmSceneRenderer.CloneForStagePreview(_level);
                _previewW = _previewLevel.Scene.Landscape ? 1280 : 720;
                _previewH = _previewLevel.Scene.Landscape ? 720 : 1280;
                _texCache = FnmmSceneRenderer.LoadLevelTextures(gd, _previewLevel, FnmmSceneRenderer.GetGpuMaxTextureSize(), _spriteCache);
                _animators = FnmmSceneRenderer.CreateAnimators(_previewLevel, _texCache, _previewW, _previewH);
                _previewCam = new CameraManager();
                if (_previewLevel.Scene.Objects.Count > 0)
                    _previewTarget = new RenderTarget2D(gd, _previewW, _previewH);
                _previewNeedsRebuild = true;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ArrowCam] Preview load warning: {ex.Message}");
            }
        }

        /// <summary>Puts the last generated data/events/cameras into the preview level.</summary>
        private void RebuildPreviewEvents()
        {
            if (_previewLevel == null || _derivedData == null || _derivedEvents == null) return;
            _previewLevel.Data.Strumlines = _derivedData.Strumlines;
            _previewLevel.Events = _derivedEvents;
            _previewLevel.Scene.Cameras = _derivedCameras;
            // EventProcessor converts event times to seconds in place: give it its own copy each time.
            _derivedEvents = FnmmLoader.TryParseJson<FnmmEvents>(Utf8(_derived!.Events)) ?? new FnmmEvents();
            _previewEvents = new EventProcessor(_previewLevel, _animators, _texCache) { Quiet = true };
            _previewNeedsRebuild = false;
            _previewNeedsSeek = true;
        }

        private static int FirstAfter(List<float> sorted, float t)
        {
            int lo = 0, hi = sorted.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (sorted[mid] <= t) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        private int FirstNoteAfter(float t)
        {
            int lo = 0, hi = _allNotes.Count;
            while (lo < hi)
            {
                int mid = (lo + hi) / 2;
                if (_allNotes[mid].Sec <= t) lo = mid + 1; else hi = mid;
            }
            return lo;
        }

        /// <summary>Notes in (prev, cur]: the characters sing and the onPress pack fires.</summary>
        private int FireNotes(int idx, float prev, float cur)
        {
            if (_previewLevel == null || _previewEvents == null) return idx;
            int lastSl = -1;
            while (idx < _allNotes.Count && _allNotes[idx].Sec <= cur)
            {
                var n = _allNotes[idx++];
                if (n.Sec <= prev) continue;
                FnmmSceneRenderer.TriggerCharacterSing(_previewLevel, _animators, n.Sl, n.Lane, cur, n.End > n.Sec ? n.End : -1f);
                if (n.Press >= 0) _previewEvents.FireActionPack(n.Press, n.Sec);
                if (n.Sl != lastSl) { _previewEvents.NotifyNoteHit(n.Sl); lastSl = n.Sl; }
            }
            return idx;
        }

        private void SyncPreviewToTime(float t)
        {
            if (_previewNeedsRebuild) RebuildPreviewEvents();
            if (!PreviewReady || _previewLevel == null || _derivedData == null) return;

            float bpm = _derivedData.EffectiveBpm;
            _previewLevel.Data.Bpm = _derivedData.Bpm;

            // Moving forward a little (smooth scroll, small drags): carry on from the current state,
            // exactly like playing, instead of replaying the whole pre-roll.
            bool forward = !_previewNeedsSeek && _previewTime >= 0f && t >= _previewTime && t - _previewTime <= PREROLL;
            if (forward)
            {
                StepPreview(_previewTime, t);
            }
            else
            {
                foreach (var anim in _animators)
                {
                    if (anim == null) continue;
                    anim.HoldUntil = -1f;
                    anim.SetAnimation(SpriteAnimator.IdleAnim, setByEvent: false);
                }
                _previewCam!.Reset(quiet: true);

                float t0 = Math.Max(0f, t - PREROLL);
                _previewEvents!.SeekTo(t0);
                _previewEvents.Update(t0, 5f);
                StepPreview(t0, t);
            }
            foreach (var anim in _animators)
            {
                if (anim == null) continue;
                anim.Bpm = bpm;
                anim.Update(0.016f, t);
            }
            _previewTime = t;
            _previewNeedsSeek = false;
        }

        /// <summary>Advances the preview from <paramref name="from"/> to <paramref name="to"/>, stopping just before and on every note and event.</summary>
        private void StepPreview(float from, float to)
        {
            float prev = from;
            int ni = FirstNoteAfter(from);
            int ei = FirstAfter(_eventTimes, from);
            while (prev < to - 1e-5f)
            {
                // Stop just before the next note / event, then on it, so the camera moves exactly as in game.
                while (ei < _eventTimes.Count && _eventTimes[ei] <= prev) ei++;
                float next = Math.Min(ni < _allNotes.Count ? _allNotes[ni].Sec : float.MaxValue,
                                      ei < _eventTimes.Count ? _eventTimes[ei] : float.MaxValue);
                float cur = next - prev > 2e-4f ? next - 1e-4f : next;
                cur = Math.Min(to, Math.Min(cur, prev + PREROLL_MAX_STEP));
                if (cur <= prev) cur = Math.Min(to, prev + 1e-4f);
                ni = FireNotes(ni, prev, cur);
                _previewEvents!.Update(cur, cur - prev);
                prev = cur;
            }
        }

        private void UpdatePreviewPlaying(float prevSec, float curSec, float dt)
        {
            if (_previewNeedsRebuild) { SyncPreviewToTime(curSec); _playNoteIdx = FirstNoteAfter(curSec); return; }
            if (!PreviewReady || _derivedData == null) return;
            _playNoteIdx = FireNotes(_playNoteIdx, prevSec, curSec);
            _previewEvents!.Update(curSec, dt);
            float bpm = _derivedData.EffectiveBpm;
            _previewCam!.UpdateBeatZoom((int)MathF.Floor(curSec * bpm / 60f), dt);
            foreach (var anim in _animators)
            {
                if (anim == null) continue;
                anim.Bpm = bpm;
                anim.Update(dt, curSec);
            }
            _previewTime = curSec;
        }

        private void UpdatePreviewPaused(float dt)
        {
            if (!PreviewReady && !_previewNeedsRebuild) return;
            if (_previewNeedsRebuild || _previewNeedsSeek || MathF.Abs(_time - _previewTime) > 0.004f)
            {
                SyncPreviewToTime(_time);
                return;
            }
            float bpm = _derivedData?.EffectiveBpm ?? 120f;
            foreach (var anim in _animators)
            {
                if (anim == null) continue;
                anim.Bpm = bpm;
                anim.Update(dt, _previewTime);
            }
        }

        private void RenderPreviewToTarget(SpriteBatch sb)
        {
            if (!PreviewReady || _previewTarget == null || _previewLevel == null) return;
            var gd = sb.GraphicsDevice;
            var prevTargets = gd.GetRenderTargets();
            sb.End();
            try
            {
                gd.SetRenderTarget(_previewTarget);
                gd.Clear(new Color(12, 12, 18));
                var matrix = _previewCam!.BuildCameraMatrix(_previewW, _previewH, _previewEvents!.Camera, _previewEvents.HasCameraEvents);
                FnmmSceneRenderer.DrawSceneOrdered(sb, _previewLevel, _animators, _previewEvents, _previewCam,
                    _previewW, _previewH, matrix, activeEffect: null, includeFixedOverlays: true);
                if (_previewEvents.ActiveFlashes.Count > 0)
                {
                    sb.Begin(SpriteSortMode.Deferred, BlendState.AlphaBlend, SamplerState.LinearClamp);
                    GameplayHudOverlay.DrawScreenFlashes(sb, _pixel, _previewEvents, _previewW, _previewH);
                    sb.End();
                }
            }
            finally
            {
                gd.SetRenderTargets(prevTargets);
                gd.Clear(Color.Black); // drawn before the UI (Draw), like the Chart Editor
                sb.Begin(samplerState: SamplerState.LinearClamp);
            }
        }

        private void DisposePreview()
        {
            var toDispose = new HashSet<Texture2D>();
            foreach (var list in _texCache.Values)
                foreach (var t in list)
                    if (t != null && !t.IsDisposed) toDispose.Add(t);
            foreach (var entry in _spriteCache.Values)
                foreach (var ce in entry.Values)
                    foreach (var t in ce.Textures)
                        if (t != null && !t.IsDisposed) toDispose.Add(t);
            foreach (var t in toDispose) t.Dispose();
            _spriteCache.Clear();
            _texCache.Clear();
            try { _previewTarget?.Dispose(); } catch { }
            _previewTarget = null;
            _animators = Array.Empty<SpriteAnimator?>();
            _previewEvents = null;
            _previewCam = null;
            _previewLevel = null;
            _previewInitialized = false;
        }
    }
}
