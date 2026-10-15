using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// One card in an opened pack: starts face down, flips on demand, and —
    /// NBA Mobile / 2K MyTeam style — gives away a big pull before you flip it.
    /// Hovering a face-down card shows its tier's "tell":
    ///
    ///   Common / Rare : a slight lift, nothing else (no tell IS the tell)
    ///   Epic          : a small shake
    ///   Mythic        : red — shake, pulsing red glow, spinning light rays
    ///   Legendary     : the card catches fire, and it escalates — a shake that
    ///                   builds the longer you hover, a heartbeat thump, a ring
    ///                   of procedural fire (CardFire shader) that flares out and
    ///                   pulls back in, embers drifting off it, a gold glow and a
    ///                   light sweep across the back
    ///
    /// Flipping a Mythic bursts red; a Legendary flashes white, flares its fire
    /// out huge, fires a shockwave ring and a shower of sparks, then keeps
    /// burning low. Glows, flashes, rays and sparks are additive (they add light).
    /// Purely presentational: ShopView owns which cards are flipped/selected.
    /// </summary>
    public class PackCardFx : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public const int TierNone = 0, TierEpic = 1, TierMythic = 2, TierLegendary = 3;

        public RectTransform Card;   // holds both faces; shaken, scaled and flipped
        public GameObject Front;
        public GameObject Back;
        public Image Glow;
        public Image Rays;
        public Image Rays2;          // Legendary only: the counter-spinning second layer
        public RectTransform Shine;  // Legendary only: the light sweep, inside the (masked) back
        public Image Flash;          // Legendary only: the white flash on reveal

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
        const float FlashSeconds = 0.35f;

        bool _hover;
        float _intensity;          // 0..1, eased toward the tell's target
        float _flipStart = -1f;    // unscaled time the flip starts (may be in the future: staggered Flip All)
        float _burstStart = -1f;
        float _seed;

        bool Legendary => Tier == TierLegendary;
        bool HasLights => Tier >= TierMythic;   // glow + rays + burst

        // ---- Legendary fire --------------------------------------------------
        // The card burns: a ring of procedural fire (Resources/Shaders/CardFire —
        // tongues streaming off every edge, rising, side flames curling upward,
        // gold cores and red tips) that breathes — flares out, pulls back in —
        // with embers drifting off it and a shockwave on the reveal. All children
        // of Card, behind both faces, so it shakes, pops and flips with the card.
        // If the shader is unavailable it falls back to the old sprite tongues.
        const float FlareSeconds = 1.4f;    // one flare-out-and-back cycle
        const float FireMargin = 80f;       // flame reach (px) at full flare; keep = tools/fire_preview.py
        const float FireQuadMargin = 1.45f; // the fire quad extends this x FireMargin past each edge

        static readonly int FireTimeId = Shader.PropertyToID("_FireTime");
        static readonly int FireReachId = Shader.PropertyToID("_Reach");
        static readonly int FireIntensityId = Shader.PropertyToID("_Intensity");

        RectTransform _flameRoot;
        Image _fire;
        Material _fireMat;

        const int EmberCount = 40;
        RectTransform[] _embers;
        Image[] _emberImages;
        Vector2[] _emberPos, _emberVel;
        float[] _emberAge, _emberLife, _emberSize;
        float _emberDebt;

        Image _shockwave;
        const float ShockwaveSeconds = 0.6f;

        // Fallback only (no shader): separate sprite tongues around a glowing rim.
        const int FlameCount = 26;
        RectTransform _fallbackRoot;
        Image _fireRim;
        RectTransform[] _flames;
        Image[] _flameImages;
        float[] _flameAngles;

        void Awake() => _seed = UnityEngine.Random.value * 100f;

        void Start()
        {
            // Mythic and Legendary light effects ADD light rather than paint over the table.
            if (HasLights)
            {
                UiSprites.MakeAdditive(Glow);
                UiSprites.MakeAdditive(Rays);
                UiSprites.MakeAdditive(Rays2);
                UiSprites.MakeAdditive(Flash);
            }

            if (Legendary && Card != null)
            {
                EnsureFlameRoot();
                if (!BuildFire()) BuildFlames();
                BuildEmbers();
                BuildShockwave();
            }
        }

        void OnDestroy()
        {
            if (_fireMat != null) Destroy(_fireMat);
        }

        void EnsureFlameRoot()
        {
            if (_flameRoot != null) return;
            var go = new GameObject("Fire", typeof(RectTransform));
            _flameRoot = (RectTransform)go.transform;
            _flameRoot.SetParent(Card, false);
            _flameRoot.SetAsFirstSibling();   // behind the card's faces
            _flameRoot.anchorMin = _flameRoot.anchorMax = new Vector2(0.5f, 0.5f);
            _flameRoot.sizeDelta = Vector2.zero;
        }

        /// <summary>The shader fire: one Image, a quad bigger than the card,
        /// with its own material instance. False if the shader isn't available.</summary>
        bool BuildFire()
        {
            var shader = Resources.Load<Shader>("Shaders/CardFire");
            if (shader == null || !shader.isSupported) return false;

            Vector2 size = Card.rect.size;
            Vector2 quad = size + Vector2.one * (2f * FireQuadMargin * FireMargin);

            _fireMat = new Material(shader) { name = "CardFire (runtime)" };
            _fireMat.SetVector("_QuadSize", new Vector4(quad.x, quad.y, 0f, 0f));
            _fireMat.SetVector("_CardSize", new Vector4(size.x, size.y, 0f, 0f));
            _fireMat.SetFloat("_Radius", 8f);
            _fireMat.SetFloat("_Margin", FireMargin);
            _fireMat.SetFloat("_Seed", _seed);

            var go = new GameObject("Flames", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(_flameRoot, false);
            rect.sizeDelta = quad;
            _fire = go.GetComponent<Image>();
            _fire.material = _fireMat;
            _fire.raycastTarget = false;
            go.SetActive(false);
            return true;
        }

        /// <summary>0 -> 1 -> 0 every FlareSeconds, eased so the flare-out is a
        /// surge and the pull-back quick: flare out, come back in, flare out...</summary>
        float Flare(float now)
        {
            float phase = Mathf.Repeat((now + _seed) / FlareSeconds, 1f);
            return Mathf.Pow(0.5f - 0.5f * Mathf.Cos(phase * Mathf.PI * 2f), 1.5f);
        }

        /// <summary>How big the fire is right now: 0 = out, 1 = full hover
        /// build-up, up to ~2 during the reveal burst.</summary>
        void UpdateFire(float amount, float now)
        {
            if (_fireMat == null)
            {
                UpdateFlames(amount, now);
                return;
            }

            bool on = amount > 0.01f;
            _fire.gameObject.SetActive(on);
            if (!on) return;

            // Reach breathes with the flare; a small fire stays low, the reveal reaches furthest.
            float flare = Flare(now);
            float reach = Mathf.Lerp(0.15f, 0.35f + 0.95f * flare, Mathf.Clamp01(amount))
                        + Mathf.Max(0f, amount - 1f) * 0.25f;
            _fireMat.SetFloat(FireReachId, Mathf.Min(reach, 1.35f));
            _fireMat.SetFloat(FireIntensityId, Mathf.Clamp(amount * 1.15f, 0f, 2f));
            _fireMat.SetFloat(FireTimeId, Mathf.Repeat(now, 600f));
        }

        // ---- embers: sparks drifting off the fire ---------------------------

        void BuildEmbers()
        {
            var sprite = UiSprites.Glow;
            if (sprite == null) return;

            _embers = new RectTransform[EmberCount];
            _emberImages = new Image[EmberCount];
            _emberPos = new Vector2[EmberCount];
            _emberVel = new Vector2[EmberCount];
            _emberAge = new float[EmberCount];
            _emberLife = new float[EmberCount];
            _emberSize = new float[EmberCount];
            for (int i = 0; i < EmberCount; i++)
            {
                var go = new GameObject($"Ember{i}", typeof(RectTransform), typeof(Image));
                var rect = (RectTransform)go.transform;
                rect.SetParent(_flameRoot, false);
                var image = go.GetComponent<Image>();
                image.sprite = sprite;
                image.raycastTarget = false;
                UiSprites.MakeAdditive(image);
                go.SetActive(false);
                _embers[i] = rect;
                _emberImages[i] = image;
            }
        }

        void SpawnEmber()
        {
            if (_embers == null) return;
            int slot = -1;
            for (int i = 0; i < EmberCount; i++)
                if (!_embers[i].gameObject.activeSelf) { slot = i; break; }
            if (slot < 0) return;

            Vector2 size = Card.rect.size;
            var (p, dir) = PerimeterPoint(size, UnityEngine.Random.value * 2f * (size.x + size.y));
            _emberPos[slot] = p + dir * UnityEngine.Random.Range(0f, 14f);
            _emberVel[slot] = dir * UnityEngine.Random.Range(50f, 150f) + Vector2.up * UnityEngine.Random.Range(40f, 120f);
            _emberAge[slot] = 0f;
            _emberLife[slot] = UnityEngine.Random.Range(0.6f, 1.3f);
            _emberSize[slot] = UnityEngine.Random.Range(5f, 12f);
            _embers[slot].gameObject.SetActive(true);
        }

        void UpdateEmbers(float amount, float dt, float now)
        {
            if (_embers == null) return;

            // About 26 sparks a second at full fire, more in the reveal burst.
            _emberDebt += dt * 26f * amount;
            while (_emberDebt >= 1f) { SpawnEmber(); _emberDebt -= 1f; }

            for (int i = 0; i < EmberCount; i++)
            {
                if (!_embers[i].gameObject.activeSelf) continue;
                _emberAge[i] += dt;
                float k = _emberAge[i] / _emberLife[i];
                if (k >= 1f) { _embers[i].gameObject.SetActive(false); continue; }

                // Buoyant (drifts up), slowed by drag, wobbling sideways on the heat.
                var vel = _emberVel[i];
                vel.y += 90f * dt;
                vel *= 1f - 0.9f * dt;
                vel.x += (Mathf.PerlinNoise(i * 7.3f + _seed, now * 3f) - 0.5f) * 160f * dt;
                _emberVel[i] = vel;
                _emberPos[i] += vel * dt;

                // Gold, cooling to red as it fades; shrinks as it burns out.
                var color = Color.Lerp(new Color(1f, 0.85f, 0.45f), new Color(1f, 0.30f, 0.05f), k);
                color.a = (1f - k) * Mathf.Clamp01(_emberAge[i] * 10f);
                _emberImages[i].color = color;
                float s = _emberSize[i] * (1f - 0.6f * k);
                _embers[i].sizeDelta = new Vector2(s, s);
                _embers[i].anchoredPosition = _emberPos[i];
            }
        }

        // ---- the reveal shockwave -------------------------------------------

        void BuildShockwave()
        {
            var sprite = UiSprites.Load("fx/ring");
            if (sprite == null) return;
            var go = new GameObject("Shockwave", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(_flameRoot, false);
            float d = Mathf.Max(Card.rect.width, Card.rect.height) * 1.1f;
            rect.sizeDelta = new Vector2(d, d);
            _shockwave = go.GetComponent<Image>();
            _shockwave.sprite = sprite;
            _shockwave.raycastTarget = false;
            UiSprites.MakeAdditive(_shockwave);
            go.SetActive(false);
        }

        void UpdateShockwave(float now)
        {
            if (_shockwave == null) return;
            float p = _burstStart >= 0f ? (now - _burstStart) / ShockwaveSeconds : 1f;
            bool on = p < 1f;
            _shockwave.gameObject.SetActive(on);
            if (!on) return;
            float eased = 1f - (1f - p) * (1f - p);             // fast out, slowing
            _shockwave.rectTransform.localScale = Vector3.one * (0.6f + 2.6f * eased);
            _shockwave.color = new Color(1f, 0.82f, 0.38f, (1f - p) * (1f - p) * 0.9f);
        }

        /// <summary>A point on the card's rim, distance d clockwise from the top-
        /// left corner, and the outward direction there (diagonal at corners).</summary>
        static (Vector2 point, Vector2 outward) PerimeterPoint(Vector2 size, float d)
        {
            float hw = size.x * 0.5f, hh = size.y * 0.5f;
            d = Mathf.Repeat(d, 2f * (size.x + size.y));
            Vector2 p;
            if (d < size.x) p = new Vector2(-hw + d, hh);                          // top
            else if ((d -= size.x) < size.y) p = new Vector2(hw, hh - d);          // right
            else if ((d -= size.y) < size.x) p = new Vector2(hw - d, -hh);         // bottom
            else p = new Vector2(-hw, -hh + (d - size.x));                          // left
            return (p, new Vector2(p.x / hw, p.y / hh).normalized);
        }

        // ---- fallback: sprite tongues (only if the fire shader is unavailable) --

        void BuildFlames()
        {
            var sprite = UiSprites.Load("fx/flame");
            if (sprite == null || Card == null) return;
            EnsureFlameRoot();

            Vector2 size = Card.rect.size;
            float hw = size.x * 0.5f;
            float perimeter = 2f * (size.x + size.y);

            // Its own container, so switching it off never hides the embers or shockwave.
            var holder = new GameObject("SpriteFlames", typeof(RectTransform));
            _fallbackRoot = (RectTransform)holder.transform;
            _fallbackRoot.SetParent(_flameRoot, false);
            _fallbackRoot.SetAsFirstSibling();

            // The continuous base of the fire: a soft rounded band just outside
            // the card's edge, so the flames read as one ring, not separate tongues.
            var rimGo = new GameObject("FireRim", typeof(RectTransform), typeof(Image));
            var rimRect = (RectTransform)rimGo.transform;
            rimRect.SetParent(_fallbackRoot, false);
            rimRect.sizeDelta = size + new Vector2(36f, 36f);
            _fireRim = rimGo.GetComponent<Image>();
            UiSprites.MakeRounded(_fireRim, new Color(1f, 0.55f, 0.12f, 0f), 0.5f);
            _fireRim.raycastTarget = false;

            _flames = new RectTransform[FlameCount];
            _flameImages = new Image[FlameCount];
            _flameAngles = new float[FlameCount];
            for (int i = 0; i < FlameCount; i++)
            {
                // Evenly around the rim, starting top-middle; corner flames fan diagonally.
                var (p, dir) = PerimeterPoint(size, (i + 0.5f) / FlameCount * perimeter + hw);

                var flame = new GameObject($"Flame{i}", typeof(RectTransform), typeof(Image));
                var rect = (RectTransform)flame.transform;
                rect.SetParent(_fallbackRoot, false);
                rect.pivot = new Vector2(0.5f, 0f);   // grows out from its base on the rim
                rect.sizeDelta = new Vector2(size.x * 0.32f, size.y * 0.30f);
                rect.anchoredPosition = p - dir * 6f;
                _flameAngles[i] = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;

                var image = flame.GetComponent<Image>();
                image.sprite = sprite;
                image.raycastTarget = false;
                _flames[i] = rect;
                _flameImages[i] = image;
            }
            _fallbackRoot.gameObject.SetActive(false);
        }

        /// <summary>Fallback fire: the sprite tongues breathe with the same flare
        /// envelope as the shader fire.</summary>
        void UpdateFlames(float amount, float now)
        {
            if (_fallbackRoot == null) return;
            bool on = amount > 0.01f;
            _fallbackRoot.gameObject.SetActive(on);
            if (!on) return;

            float flare = Flare(now);
            float reach = amount * (0.3f + 0.95f * flare);

            if (_fireRim != null)
            {
                var rim = Color.Lerp(new Color(1f, 0.50f, 0.10f), new Color(1f, 0.80f, 0.30f), flare);
                rim.a = Mathf.Clamp01(amount) * (0.45f + 0.45f * flare);
                _fireRim.color = rim;
                _fireRim.rectTransform.localScale = Vector3.one * (1f + 0.035f * flare * amount);
            }

            for (int i = 0; i < _flames.Length; i++)
            {
                float flick = Mathf.PerlinNoise(i * 3.7f + _seed, now * 7f);
                float tall = reach * (0.85f + 0.3f * flick);
                float wide = 1f + 0.12f * Mathf.PerlinNoise(now * 5f, i * 1.9f + _seed);
                float sway = (Mathf.PerlinNoise(now * 4f, i * 1.3f) - 0.5f) * 8f;

                _flames[i].localScale = new Vector3(wide, tall, 1f);
                _flames[i].localRotation = Quaternion.Euler(0f, 0f, _flameAngles[i] + sway);

                // Hotter (more gold) at the peak of each flare, deeper orange as it falls back.
                var color = Color.Lerp(new Color(1f, 0.45f, 0.08f), new Color(1f, 0.88f, 0.40f),
                                       0.35f + 0.5f * flare + 0.15f * flick);
                color.a = Mathf.Clamp01(amount * 1.2f) * (0.75f + 0.25f * flick);
                _flameImages[i].color = color;
            }
        }

        /// <summary>Shows the card already face up, with no animation (a redraw
        /// of a card that was flipped earlier).</summary>
        public void SetFaceUp()
        {
            FaceUp = true;
            Front.SetActive(true);
            Back.SetActive(false);
        }

        // ---- the deal: flying out of the ripped pack into place --------------
        const float DealSeconds = 0.45f;
        Vector2 _dealOffset;
        float _dealStart = -1f;

        /// <summary>
        /// Starts the card back inside the ripped pack (<paramref name="offset"/>
        /// from its resting spot, small and tilted) and flies it out into place
        /// after <paramref name="delay"/>. Applied immediately, so it never
        /// flashes at its resting spot first.
        /// </summary>
        public void DealFrom(Vector2 offset, float delay)
        {
            _dealOffset = offset;
            _dealStart = Time.unscaledTime + delay;
            Card.anchoredPosition = BasePosition + offset;
            Card.localScale = Vector3.one * (BaseScale * 0.3f);
            Card.localRotation = Quaternion.Euler(0f, 0f, 12f);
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
            float lift = 0f;

            // ---- the deal: 0 = still in the pack, 1 = in place
            float dealt = 1f;
            if (_dealStart >= 0f)
            {
                float dp = Mathf.Clamp01((now - _dealStart) / DealSeconds);
                dealt = 1f - Mathf.Pow(1f - dp, 3f);
                if (dp >= 1f) _dealStart = -1f;
            }
            bool dealing = dealt < 1f;

            // ---- the tell: builds while hovered (and through the flip itself)
            bool waitingToFlip = _flipStart >= 0f && !FaceUp;
            bool tell = Tier > TierNone && !FaceUp && !dealing && (_hover || waitingToFlip);
            float target = !tell ? 0f : Tier == TierEpic ? 0.4f : Tier == TierMythic ? 0.65f : 1f;
            // A Legendary winds up slowly, so it escalates the longer you hover.
            float rise = Legendary ? 0.7f : 1.6f;
            _intensity = Mathf.MoveTowards(_intensity, target, dt * (tell ? rise : 3f));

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
                    if (Tier > TierNone) _burstStart = now;
                    if (Legendary) for (int i = 0; i < 24; i++) SpawnEmber();   // a shower of sparks on the reveal
                    Flipped?.Invoke();
                }
            }

            // ---- shake: Perlin wobble. Epic: a nudge. Mythic: the old epic shake.
            // Legendary: grows with the square of the build-up — it gets violent.
            float amp = Tier == TierEpic ? 2.5f * _intensity
                      : Tier == TierMythic ? 4f * _intensity
                      : 8f * _intensity * _intensity;
            float speed = Legendary ? 34f : 28f;
            float sx = (Mathf.PerlinNoise(_seed, now * speed) - 0.5f) * 2f * amp;
            float sy = (Mathf.PerlinNoise(now * speed, _seed) - 0.5f) * 2f * amp;

            if (!FaceUp && _hover && Tier == TierNone) scale = 1.04f;   // plain lift: nothing special inside
            if (tell) scale = 1f + 0.05f * _intensity;
            if (tell && Legendary)
            {
                // Heartbeat: a sharp thump every ~0.6s, and the card rises off the table.
                float beat = Mathf.Pow(Mathf.Max(0f, Mathf.Sin(now * 10.5f)), 10f);
                scale += 0.05f * beat * _intensity;
                lift = 10f * _intensity;
            }

            // ---- glow + rays (Mythic and Legendary)
            float pulse = 0.5f + 0.5f * Mathf.Sin(now * (Legendary ? 9f : 6f));
            float lights = HasLights ? _intensity : 0f;
            float glowAlpha = lights * (0.55f + 0.35f * pulse);
            float glowScale = 1f + 0.15f * lights + 0.08f * pulse * lights;
            float raysAlpha = lights * 0.75f;
            float rays2Alpha = Legendary ? lights * 0.6f : 0f;

            // ---- reveal burst (+ white flash for a Legendary)
            float flashAlpha = 0f;
            if (_burstStart >= 0f)
            {
                float p = (now - _burstStart) / BurstSeconds;
                if (p >= 1f) _burstStart = -1f;
                else
                {
                    float fade = 1f - p;
                    if (HasLights)
                    {
                        glowAlpha = Mathf.Max(glowAlpha, fade);
                        glowScale = 1f + (Legendary ? 2f : 1.2f) * p;
                        raysAlpha = Mathf.Max(raysAlpha, fade * 0.9f);
                        if (Legendary) rays2Alpha = Mathf.Max(rays2Alpha, fade * 0.8f);
                    }
                    scale = 1f + (Tier == TierEpic ? 0.08f : Legendary ? 0.22f : 0.15f) * fade * fade;
                    float fp = (now - _burstStart) / FlashSeconds;
                    if (Legendary && fp < 1f) flashAlpha = 1f - fp;
                }
            }

            // A revealed Mythic/Legendary keeps a halo so it stands out in the row;
            // a Legendary's rays keep turning slowly too.
            if (FaceUp && HasLights && _burstStart < 0f)
            {
                glowAlpha = 0.28f + 0.1f * pulse;
                glowScale = 1f;
                raysAlpha = Legendary ? 0.25f : 0f;
                rays2Alpha = 0f;
            }

            // ---- Legendary fire: builds with the hover, flares out huge on the
            // reveal (with a shockwave and a shower of sparks), then keeps
            // burning low around the revealed card.
            if (Legendary)
            {
                float fire = tell ? _intensity : 0f;
                if (_burstStart >= 0f)
                {
                    float fade = 1f - (now - _burstStart) / BurstSeconds;
                    fire = Mathf.Max(fire, 0.45f + 1.55f * fade);
                }
                else if (FaceUp) fire = 0.45f;
                UpdateFire(fire, now);
                UpdateEmbers(fire, dt, now);
                UpdateShockwave(now);
            }

            if (dealing) scale *= Mathf.Lerp(0.3f, 1f, dealt);
            Card.anchoredPosition = BasePosition + _dealOffset * (1f - dealt) + new Vector2(sx, sy + lift);
            Card.localRotation = Quaternion.Euler(0f, 0f, sx * 0.4f + 12f * (1f - dealt));
            Card.localScale = new Vector3(flipX * scale * BaseScale, scale * BaseScale, 1f);

            SetTint(Glow, TierColor, glowAlpha);
            if (Glow != null) Glow.rectTransform.localScale = Vector3.one * glowScale;

            // A Legendary's fire IS its effect: no spinning rays (Mythic keeps them).
            if (Legendary) { raysAlpha = 0f; rays2Alpha = 0f; }

            SetTint(Rays, TierColor, raysAlpha);
            if (Rays != null)
                Rays.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -now * (Legendary ? 55f : 40f));

            SetTint(Rays2, Color.Lerp(TierColor, Color.white, 0.5f), rays2Alpha);
            if (Rays2 != null)
            {
                Rays2.rectTransform.localRotation = Quaternion.Euler(0f, 0f, now * 95f);
                Rays2.rectTransform.localScale = Vector3.one * (0.75f + 0.1f * pulse);
            }

            if (Flash != null)
            {
                SetTint(Flash, Color.white, flashAlpha);
                Flash.rectTransform.localScale = Vector3.one * (1f + 3f * (1f - flashAlpha));
            }

            // Legendary light sweep: a bright band gliding across the card back.
            if (Shine != null)
            {
                bool sweeping = tell && Legendary;
                Shine.gameObject.SetActive(sweeping);
                if (sweeping)
                {
                    float w = ((RectTransform)Shine.parent).rect.width;
                    float t = Mathf.Repeat(now * 0.9f, 1f);
                    Shine.anchoredPosition = new Vector2(Mathf.Lerp(-w, w, t), 0f);
                    var img = Shine.GetComponent<Image>();
                    if (img != null) img.color = new Color(1f, 0.95f, 0.75f, 0.55f * _intensity);
                }
            }
        }

        static void SetTint(Image image, Color color, float alpha)
        {
            if (image == null) return;
            color.a = Mathf.Clamp01(alpha);
            image.color = color;
            image.enabled = color.a > 0.01f;
        }
    }
}
