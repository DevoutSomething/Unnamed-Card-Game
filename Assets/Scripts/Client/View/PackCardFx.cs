using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// One card in an opened pack: starts face down, flips on demand, and —
    /// FIFA-pack style — gives away a big pull before you flip it. Hovering a
    /// face-down Epic or Legendary makes it shake while a rarity-coloured glow
    /// pulses and light rays spin behind it (Legendary: gold, bigger, faster).
    /// Commons and Rares only lift a little, so the difference is the tell.
    /// Flipping an Epic/Legendary ends in a burst of light and a pop.
    ///
    /// Purely presentational: ShopView owns which cards are flipped/selected.
    /// </summary>
    public class PackCardFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public RectTransform Card;   // holds both faces; shaken, scaled and flipped
        public GameObject Front;
        public GameObject Back;
        public Image Glow;
        public Image Rays;

        /// <summary>0 = Common/Rare (no tell), 1 = Epic, 2 = Legendary.</summary>
        public int Tier;
        public Color TierColor = Color.white;

        /// <summary>The card's resting scale/position; the effects are applied on top.</summary>
        public float BaseScale = 1f;
        public Vector2 BasePosition;

        public bool FaceUp { get; private set; }
        public bool Flipping => _flipStart >= 0f && !FaceUp;

        /// <summary>Raised once the card has turned face up.</summary>
        public Action Flipped;

        const float FlipSeconds = 0.4f;
        const float BurstSeconds = 0.7f;

        bool _hover;
        float _intensity;          // 0..1, eased toward the hover tell's target
        float _flipStart = -1f;    // unscaled time the flip starts (may be in the future: staggered Flip All)
        float _burstStart = -1f;
        float _seed;

        void Awake() => _seed = UnityEngine.Random.value * 100f;

        /// <summary>Shows the card already face up, with no animation (a redraw
        /// of a card that was flipped earlier).</summary>
        public void SetFaceUp()
        {
            FaceUp = true;
            Front.SetActive(true);
            Back.SetActive(false);
        }

        public void Flip(float delay = 0f)
        {
            if (FaceUp || _flipStart >= 0f) return;
            _flipStart = Time.unscaledTime + delay;
        }

        public void OnPointerEnter(PointerEventData eventData) => _hover = true;
        public void OnPointerExit(PointerEventData eventData) => _hover = false;

        void Update()
        {
            float now = Time.unscaledTime;
            float dt = Time.unscaledDeltaTime;
            float scale = 1f;
            float flipX = 1f;

            // ---- the tell: build up while hovered (and through the flip itself)
            bool waitingToFlip = _flipStart >= 0f && !FaceUp;
            bool tell = Tier > 0 && !FaceUp && (_hover || waitingToFlip);
            float target = tell ? (Tier >= 2 ? 1f : 0.65f) : 0f;
            _intensity = Mathf.MoveTowards(_intensity, target, dt * (tell ? 1.6f : 3f));

            // ---- flip: squash to nothing, swap faces at the midpoint, open back up
            if (waitingToFlip && now >= _flipStart)
            {
                float p = Mathf.Clamp01((now - _flipStart) / FlipSeconds);
                flipX = Mathf.Abs(1f - 2f * p);
                if (p >= 0.5f && Back.activeSelf)
                {
                    Back.SetActive(false);
                    Front.SetActive(true);
                }
                if (p >= 1f)
                {
                    FaceUp = true;
                    flipX = 1f;
                    _intensity = 0f;
                    if (Tier > 0) _burstStart = now;
                    Flipped?.Invoke();
                }
            }

            // ---- shake: Perlin wobble, harder for a Legendary
            float amp = _intensity * (Tier >= 2 ? 7f : 4f);
            float sx = (Mathf.PerlinNoise(_seed, now * 28f) - 0.5f) * 2f * amp;
            float sy = (Mathf.PerlinNoise(now * 28f, _seed) - 0.5f) * 2f * amp;
            Card.anchoredPosition = BasePosition + new Vector2(sx, sy);
            Card.localRotation = Quaternion.Euler(0f, 0f, sx * 0.4f);

            if (!FaceUp && _hover && Tier == 0) scale = 1.04f;   // plain lift: nothing special inside
            if (tell) scale = 1f + 0.05f * _intensity;

            // ---- glow + rays: pulse and spin with the tell
            float pulse = 0.5f + 0.5f * Mathf.Sin(now * (Tier >= 2 ? 9f : 6f));
            float glowAlpha = _intensity * (0.55f + 0.35f * pulse);
            float glowScale = 1f + 0.15f * _intensity + 0.08f * pulse * _intensity;
            float raysAlpha = _intensity * 0.75f;

            // ---- reveal burst after flipping an Epic/Legendary
            if (_burstStart >= 0f)
            {
                float p = (now - _burstStart) / BurstSeconds;
                if (p >= 1f) _burstStart = -1f;
                else
                {
                    float fade = 1f - p;
                    glowAlpha = Mathf.Max(glowAlpha, fade);
                    glowScale = 1f + 1.2f * p;
                    raysAlpha = Mathf.Max(raysAlpha, fade * 0.9f);
                    scale = 1f + 0.15f * fade * fade;
                }
            }

            // A revealed big pull keeps a faint halo so it stands out in the row.
            if (FaceUp && Tier > 0 && _burstStart < 0f)
            {
                glowAlpha = 0.28f + 0.1f * pulse;
                glowScale = 1f;
            }

            SetAlpha(Glow, glowAlpha);
            Glow.rectTransform.localScale = Vector3.one * glowScale;
            SetAlpha(Rays, raysAlpha);
            Rays.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -now * (Tier >= 2 ? 70f : 40f));

            Card.localScale = new Vector3(flipX * scale * BaseScale, scale * BaseScale, 1f);
        }

        void SetAlpha(Image image, float alpha)
        {
            if (image == null) return;
            var c = TierColor;
            c.a = Mathf.Clamp01(alpha);
            image.color = c;
            image.enabled = c.a > 0.01f;
        }
    }
}
