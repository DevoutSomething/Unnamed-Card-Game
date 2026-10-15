using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// Ripping a pack open, 2K MyTeam style. The pack lands big in the middle
    /// with a seam across the top; swiping across it peels the top strip up
    /// (it follows your swipe, light leaking out of the tear as it goes) and
    /// past the threshold it tears clean off and spins away, light bursts out
    /// of the opening, the pack drops away and the cards fly out of it.
    /// Let go too early and the strip settles back down.
    ///
    /// RipNow() is the instant fallback (the Rip button, Space / R). The pack
    /// art is pre-split along a jagged tear by tools/gen_placeholder_art.py into
    /// pack_{id}_top.png / _body.png, which line up exactly when overlaid.
    /// Purely presentational: the cards were rolled when the pack was bought.
    /// </summary>
    public class PackRipFx : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler
    {
        /// <summary>The tear line, as a fraction of the pack's height from the
        /// top. Keep in step with PACK_TEAR_Y / 440 in gen_placeholder_art.py.</summary>
        public const float TearFromTop = 60f / 440f;

        public RectTransform Pack;      // the whole pack; both halves live inside it
        public RectTransform Top;       // the strip that tears off; pivot at the tear's right end
        public RectTransform Body;
        public CanvasGroup TopGroup;
        public CanvasGroup BodyGroup;
        public Image LightLeak;         // light escaping along the tear as it opens
        public Image Burst;             // the flash of light out of the opening
        public Image Hint;              // a glint running along the seam: "rip here"

        /// <summary>Raised once, as the strip clears the pack — time to deal the cards.</summary>
        public Action Ripped;

        /// <summary>Sealed and waiting to be ripped (so Space / R should rip it).</summary>
        public bool Waiting => isActiveAndEnabled && _ripStart < 0f;

        const float IntroSeconds = 0.4f;
        const float FlySeconds = 0.55f;     // the strip spinning away
        const float DealAt = 0.3f;          // seconds into the rip the cards start flying out
        const float SinkStart = 0.35f;
        const float SinkSeconds = 0.5f;     // the empty pack dropping away
        const float SwipeFraction = 0.7f;   // swipe this much of the pack's width to rip it

        float _progress;          // how far the swipe has got, 0..1
        float _shown;             // the peel actually drawn (eases toward _progress)
        float _ripStart = -1f;
        float _introStart;
        bool _dragging;
        float _dragStartX;
        bool _dealt;
        bool _basesCaptured;
        Vector2 _packBase, _topBase, _bodyBase;

        public void Begin()
        {
            // Resting positions, captured once, before any rip has moved anything.
            if (!_basesCaptured)
            {
                _packBase = Pack.anchoredPosition;
                _topBase = Top.anchoredPosition;
                _bodyBase = Body.anchoredPosition;
                _basesCaptured = true;
            }

            _progress = _shown = 0f;
            _ripStart = -1f;
            _dealt = false;
            _dragging = false;
            _introStart = Time.unscaledTime;

            Top.localRotation = Quaternion.identity;
            Top.anchoredPosition = _topBase;
            Body.anchoredPosition = _bodyBase;
            Body.localScale = Vector3.one;
            TopGroup.alpha = 1f;
            BodyGroup.alpha = 1f;
            gameObject.SetActive(true);
        }

        /// <summary>Rip it now — the button / keybind fallback, and where a
        /// finished swipe ends up.</summary>
        public void RipNow()
        {
            if (_ripStart < 0f) _ripStart = Time.unscaledTime;
        }

        float LocalX(PointerEventData e)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle(Pack, e.position, e.pressEventCamera, out var p);
            return p.x;
        }

        public void OnBeginDrag(PointerEventData e)
        {
            if (_ripStart >= 0f) return;
            _dragging = true;
            _dragStartX = LocalX(e);
        }

        public void OnDrag(PointerEventData e)
        {
            if (!_dragging) return;
            // Either direction counts; the peel only ever advances while you hold on.
            float moved = Mathf.Abs(LocalX(e) - _dragStartX);
            _progress = Mathf.Max(_progress, Mathf.Clamp01(moved / (Pack.rect.width * SwipeFraction)));
            if (_progress >= 1f) RipNow();
        }

        public void OnEndDrag(PointerEventData e) => _dragging = false;

        void Update()
        {
            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;
            bool ripping = _ripStart >= 0f;
            float rt = ripping ? now - _ripStart : 0f;
            float w = Pack.rect.width, h = Pack.rect.height;
            float tearY = (0.5f - TearFromTop) * h;

            // ---- the pack lands, then bobs gently while it waits
            float ip = Mathf.Clamp01((now - _introStart) / IntroSeconds);
            float intro = EaseOutBack(ip);
            float bob = ripping ? 0f : Mathf.Sin(now * 2.2f) * 5f;

            // ---- the peel: follows the swipe, settles back if you let go early
            if (!_dragging && !ripping) _progress = Mathf.MoveTowards(_progress, 0f, dt * 1.8f);
            _shown = Mathf.Lerp(_shown, ripping ? 1f : _progress, 1f - Mathf.Exp(-dt * 20f));
            float shake = ripping ? 0f : _shown * 3.5f;
            float sx = (Mathf.PerlinNoise(now * 30f, 1.3f) - 0.5f) * 2f * shake;
            float sy = (Mathf.PerlinNoise(2.7f, now * 30f) - 0.5f) * 2f * shake;
            Pack.anchoredPosition = _packBase + new Vector2(sx, bob + sy);
            Pack.localScale = Vector3.one * (0.6f + 0.4f * intro);

            // ---- the top strip: lifts from the left as you swipe, then tears off and spins away
            float peel = -24f * Mathf.Pow(_shown, 1.3f);
            if (!ripping)
            {
                Top.localRotation = Quaternion.Euler(0f, 0f, peel);
                Top.anchoredPosition = _topBase + new Vector2(0f, 6f * _shown);
                TopGroup.alpha = 1f;
            }
            else
            {
                float fp = Mathf.Clamp01(rt / FlySeconds);
                float e = EaseOutCubic(fp);
                Top.localRotation = Quaternion.Euler(0f, 0f, Mathf.Lerp(-24f, -110f, e));
                Top.anchoredPosition = _topBase + new Vector2(260f, 330f) * e;
                TopGroup.alpha = 1f - Mathf.Clamp01((fp - 0.35f) / 0.65f);
            }

            // ---- light leaking out of the tear, the full width once it's open
            if (LightLeak != null)
            {
                float open = ripping ? 1f : _shown;
                float a = ripping ? 1f - Mathf.Clamp01(rt / 0.5f) : _shown * 0.9f;
                LightLeak.rectTransform.anchoredPosition = new Vector2(-w * 0.5f, tearY);
                LightLeak.rectTransform.sizeDelta = new Vector2(w * open, 30f + 20f * open);
                LightLeak.color = new Color(1f, 0.85f, 0.45f, a);
                LightLeak.enabled = a > 0.01f && open > 0.01f;
            }

            // ---- the burst of light out of the opening
            if (Burst != null)
            {
                float bp = ripping ? rt / 0.6f : 1f;
                bool on = bp < 1f;
                Burst.enabled = on;
                if (on)
                {
                    Burst.rectTransform.anchoredPosition = new Vector2(0f, tearY);
                    Burst.rectTransform.localScale = Vector3.one * (0.4f + 2.6f * EaseOutCubic(bp));
                    Burst.color = new Color(1f, 0.92f, 0.65f, Mathf.Pow(1f - bp, 1.5f));
                }
            }

            // ---- "rip here": a glint running along the seam until you start
            if (Hint != null)
            {
                bool on = !ripping && _shown < 0.05f && ip >= 1f;
                Hint.enabled = on;
                if (on)
                {
                    float phase = Mathf.Repeat(now * 0.8f, 1f);
                    Hint.rectTransform.anchoredPosition = new Vector2(Mathf.Lerp(-w * 0.45f, w * 0.45f, phase), tearY);
                    Hint.color = new Color(1f, 0.95f, 0.75f, Mathf.Sin(phase * Mathf.PI) * 0.9f);
                }
            }

            if (!ripping) return;

            // ---- the cards fly out as the strip clears...
            if (!_dealt && rt >= DealAt)
            {
                _dealt = true;
                Ripped?.Invoke();
            }

            // ---- ...and the empty pack drops away
            float sp = Mathf.Clamp01((rt - SinkStart) / SinkSeconds);
            Body.anchoredPosition = _bodyBase + new Vector2(0f, -170f * sp * sp);
            Body.localScale = Vector3.one * (1f - 0.12f * sp);
            BodyGroup.alpha = 1f - sp;

            if (rt > SinkStart + SinkSeconds + 0.05f) gameObject.SetActive(false);
        }

        static float EaseOutCubic(float t) => 1f - Mathf.Pow(1f - t, 3f);

        static float EaseOutBack(float t)
        {
            const float c1 = 1.70158f, c3 = c1 + 1f;
            return 1f + c3 * Mathf.Pow(t - 1f, 3f) + c1 * Mathf.Pow(t - 1f, 2f);
        }
    }
}
