using System;
using System.Collections.Generic;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The turn box: one small card sitting on the End Phase button that answers
    /// the three things a player wants to know about the turn order, in order of
    /// importance —
    ///
    ///     ╭───────────────────────────╮
    ///     │ ▣  YOUR TURN              │   whose turn it is (word + colour)
    ///     │    Play guys              │   what they can do right now
    ///     │    ●  ●  ○  ○   ◆         │   who's next, and when the fight comes
    ///     ╰───────────────────────────╯
    ///
    /// Like PvZ Heroes' turn indicator it has two faces that flip over as the
    /// turn changes hands: YOURS (cool blue) and THEIRS (warm coral) — the same
    /// colours as the two sides of the board — plus amber for combat and gold for
    /// the interlude. The icon tile says what the turn is for (a guy on the guy
    /// slot, a sparkle on the spell slot), so colour is never the only cue.
    ///
    /// The pips are the current stretch in play order (e.g. THEM YOU YOU THEM),
    /// then an amber diamond for the fight (amber = combat, as on the COMBAT
    /// face): solid pip = that player's turn start (draw, then guys), hollow =
    /// their spell slot. Played pips fade; the current one is larger. (Tiny
    /// crossed swords were tried for the fight marker — at real size they blur
    /// into a hash; the diamond reads instantly.)
    ///
    /// Calm by design: nothing moves unless something changed — a flip when the
    /// turn changes hands, a small pop when the same player moves on to their
    /// spell slot — and the only idle motion is the current pip breathing while
    /// it's YOUR live turn (the one moment the box wants you to act).
    /// Pure view (reads GameState only), so it's online-safe by construction.
    /// </summary>
    public class TurnTrackerView
    {
        // ---- layout (easily changeable) ----------------------------------
        // The same width as the End Phase button under it, so the two read as one control.
        const float BoxW = 240f;
        const float BoxH = 86f;
        const float Pad = 14f;
        const float PanelRadius = 14f;
        const float TileSize = 48f;
        const float TileRadius = 12f;
        const float TextGap = 12f;
        const float PipSize = 9f;
        const float PipGap = 7f;
        const float PipNowScale = 1.45f;
        const float FightDiagonal = 11f;   // the fight diamond, tip to tip
        const float PastAlpha = 0.25f;
        const float LaterAlpha = 0.7f;

        // ---- motion (easily changeable) ----------------------------------
        const float FlipSeconds = 0.34f;   // the turn changing hands
        const float PopSeconds = 0.22f;    // the same hands moving on to their next slot
        const float FadeSeconds = 0.2f;    // first appearance

        // ---- palette -------------------------------------------------------
        static readonly Color PanelColor = new Color(0.07f, 0.08f, 0.115f, 0.96f);
        const float PanelTint = 0.16f;     // how much of the face's colour washes into the panel
        static readonly Color YoursColor = new Color(0.30f, 0.60f, 1f);
        static readonly Color TheirsColor = new Color(0.94f, 0.40f, 0.36f);
        static readonly Color CombatColor = new Color(0.98f, 0.58f, 0.24f);
        static readonly Color InterludeColor = new Color(0.95f, 0.75f, 0.30f);
        static readonly Color TitleColor = new Color(0.97f, 0.98f, 1f);

        /// <summary>UiSprites.Rounded's corner radius in px (gen_placeholder_art.rounded).</summary>
        const float SpriteCornerPx = 16f;

        enum Side { Yours, Theirs, Combat, Interlude }
        enum Icon { Guy, Spell, Swords, Symbol }
        enum When { Past, Now, Later }

        struct Pip
        {
            public bool Yours;
            public bool TurnStart;   // the owner's first slot of the stretch: draw, then guys
            public When Timing;
        }

        /// <summary>Everything one face of the box shows. Composed from the state
        /// on Redraw; applied straight away, or — mid-flip — once the card is edge-on.</summary>
        sealed class Look
        {
            public Side Side;
            public int ActorId = -1;          // the acting player, so a hot-seat handover flips too
            public Icon Icon;
            public string Symbol;             // Icon.Symbol only
            public string Title;
            public string Subtitle;
            public string CountdownFormat;    // e.g. "Starts in {0}": counts down to Deadline instead of Subtitle
            public DateTime? Deadline;
            public bool Live;                 // a turn actually being played (not just up next)
            public readonly List<Pip> Pips = new List<Pip>();
            public When Fight = When.Later;   // the fight diamond after the pips
        }

        class PipRefs
        {
            public RectTransform Root;
            public Image Halo, Dot, Hole;
        }

        GameObject _root;
        CanvasGroup _group;
        RectTransform _card;          // the part that flips
        Image _panel;
        Image _tileGlow;
        RectTransform _tile;
        Image _tileImage;
        GameObject _guyIcon, _spellIcon, _swordsIcon;
        Text _symbol;
        Text _title, _subtitle;
        RectTransform _pipRow;
        readonly List<PipRefs> _pips = new List<PipRefs>();
        RectTransform _fight;
        Image _fightHalo;
        Image _fightMark;

        Look _shown;       // on the card now
        Look _pending;     // waiting for the flip to reach edge-on
        bool _visible;
        float _flipStartedAt = -1f, _popStartedAt = -1f, _fadeStartedAt = -1f;
        Image _breathing;  // the current pip's halo, while it's YOUR live turn
        Color _breathingColor;
        string _lastSubtitle;

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        /// <summary>Builds the box anchored to the canvas' bottom-right corner,
        /// its own bottom-right corner at <paramref name="offset"/>. Hidden until
        /// the first Redraw.</summary>
        public void Build(Transform canvas, Vector2 offset)
        {
            var root = BoardView.AddRect(canvas, "TurnBox", new Vector2(1, 0), new Vector2(1, 0));
            root.pivot = new Vector2(1, 0);
            root.anchoredPosition = offset;
            root.sizeDelta = new Vector2(BoxW, BoxH);
            _root = root.gameObject;
            _group = _root.AddComponent<CanvasGroup>();
            _group.blocksRaycasts = false;   // purely informational: never eats a click
            _group.interactable = false;

            // The card pivots on its centre, so it flips in place.
            _card = BoardView.AddRect(root, "Card", Vector2.zero, Vector2.one);
            _card.pivot = new Vector2(0.5f, 0.5f);

            // A soft drop shadow, the panel, then a hairline of light along the top edge.
            var shadow = BoardView.AddRect(_card, "Shadow", Vector2.zero, Vector2.one);
            shadow.offsetMin = new Vector2(-2f, -6f);
            shadow.offsetMax = new Vector2(2f, -2f);
            Rounded(shadow, new Color(0f, 0f, 0f, 0.35f), PanelRadius);

            _panel = Rounded(BoardView.AddRect(_card, "Panel", Vector2.zero, Vector2.one), PanelColor, PanelRadius);

            var sheen = BoardView.AddRect(_card, "Sheen", new Vector2(0, 1), new Vector2(1, 1));
            sheen.offsetMin = new Vector2(PanelRadius, -2f);
            sheen.offsetMax = new Vector2(-PanelRadius, -1f);
            Solid(sheen, new Color(1f, 1f, 1f, 0.07f));

            BuildTile();

            float textX = Pad + TileSize + TextGap;
            float textW = BoxW - textX - Pad;
            _title = Label("Title", textX, 12f, textW, 24f, 20, FontStyle.Bold);
            _subtitle = Label("Subtitle", textX, 36f, textW, 18f, 14, FontStyle.Normal);

            _pipRow = BoardView.AddRect(_card, "Pips", new Vector2(0, 1), new Vector2(0, 1));
            _pipRow.pivot = new Vector2(0, 0.5f);
            _pipRow.sizeDelta = new Vector2(textW, 14f);
            _pipRow.anchoredPosition = new Vector2(textX, -66f);

            // The fight: a small amber diamond (a softened square turned 45°).
            _fight = Group(_pipRow, "Fight");
            _fight.anchorMin = _fight.anchorMax = new Vector2(0, 0.5f);
            _fightHalo = Halo(_fight, 28f);
            float side = FightDiagonal / Mathf.Sqrt(2f);
            var diamond = Sized(_fight, "Diamond", new Vector2(side, side), Vector2.zero);
            diamond.localRotation = Quaternion.Euler(0f, 0f, 45f);
            _fightMark = Rounded(diamond, CombatColor, 1.5f);

            _root.SetActive(false);
        }

        /// <summary>The coloured icon tile on the left, with every icon built once
        /// (Apply shows the one the face needs).</summary>
        void BuildTile()
        {
            var at = new Vector2(Pad + TileSize * 0.5f, 0f);   // from the card's left-middle

            var glow = BoardView.AddRect(_card, "TileGlow", new Vector2(0, 0.5f), new Vector2(0, 0.5f));
            glow.sizeDelta = new Vector2(TileSize + 24f, TileSize + 24f);
            glow.anchoredPosition = at;
            _tileGlow = GlowImage(glow);

            _tile = BoardView.AddRect(_card, "Tile", new Vector2(0, 0.5f), new Vector2(0, 0.5f));
            _tile.sizeDelta = new Vector2(TileSize, TileSize);
            _tile.anchoredPosition = at;
            _tileImage = Rounded(_tile, YoursColor, TileRadius);

            // Guy slot: head and shoulders.
            var guy = Group(_tile, "Guy");
            Disc(guy, 14f, new Vector2(0f, 8f));
            Rounded(Sized(guy, "Shoulders", new Vector2(26f, 14f), new Vector2(0f, -9f)), Color.white, 7f);
            _guyIcon = guy.gameObject;

            // Spell slot: a four-point sparkle with a small one beside it.
            var spell = Group(_tile, "Spell");
            Sparkle(spell, 30f, new Vector2(-3f, -3f));
            Sparkle(spell, 12f, new Vector2(11f, 11f));
            _spellIcon = spell.gameObject;

            // Combat: crossed swords.
            _swordsIcon = BuildSwords(_tile).gameObject;

            // Interlude: one bold symbol ($ shop, + augment, ! event).
            _symbol = BoardView.AddLabel(_tile, "Symbol", Vector2.zero, Vector2.one, 26, TextAnchor.MiddleCenter);
            _symbol.fontStyle = FontStyle.Bold;
            _symbol.color = Color.white;
        }

        /// <summary>Two swords crossed at 45° — blade, guard, grip and pommel each —
        /// so the mark reads as a fight, not as a close-button X.</summary>
        static RectTransform BuildSwords(RectTransform parent)
        {
            var root = Group(parent, "Swords");
            root.anchoredPosition = new Vector2(0f, 1.5f);   // optically centred
            foreach (float angle in new[] { 45f, -45f })
            {
                var sword = Group(root, "Sword");
                sword.localRotation = Quaternion.Euler(0f, 0f, angle);
                Rounded(Sized(sword, "Blade", new Vector2(4f, 24f), new Vector2(0f, 5f)), Color.white, 2f);
                Rounded(Sized(sword, "Guard", new Vector2(13f, 3.5f), new Vector2(0f, -8.5f)), Color.white, 1.75f);
                Solid(Sized(sword, "Grip", new Vector2(3f, 6f), new Vector2(0f, -13f)), Color.white);
                Disc(sword, 5.5f, new Vector2(0f, -17.5f));
            }
            return root;
        }

        /// <summary>A four-point sparkle: two long thin diamonds crossed (a square
        /// turned 45° inside a squashed parent becomes a rhombus).</summary>
        static void Sparkle(RectTransform parent, float size, Vector2 at)
        {
            var star = Group(parent, "Sparkle");
            star.anchoredPosition = at;
            float side = size / Mathf.Sqrt(2f);
            foreach (var squash in new[] { new Vector3(0.3f, 1f, 1f), new Vector3(1f, 0.3f, 1f) })
            {
                var axis = Group(star, "Axis");
                axis.localScale = squash;
                var diamond = Sized(axis, "Diamond", new Vector2(side, side), Vector2.zero);
                diamond.localRotation = Quaternion.Euler(0f, 0f, 45f);
                Solid(diamond, Color.white);
            }
        }

        PipRefs NewPip()
        {
            var refs = new PipRefs();
            refs.Root = BoardView.AddRect(_pipRow, "Pip", new Vector2(0, 0.5f), new Vector2(0, 0.5f));
            refs.Root.sizeDelta = new Vector2(PipSize, PipSize);
            refs.Halo = Halo(refs.Root, PipSize * 3.2f);
            refs.Dot = Disc(refs.Root, PipSize, Vector2.zero);
            refs.Hole = Disc(refs.Root, PipSize * 0.42f, Vector2.zero);   // hollow = spell slot
            _pips.Add(refs);
            return refs;
        }

        // ------------------------------------------------------------------
        // Redraw (every event batch)
        // ------------------------------------------------------------------

        public void Redraw(GameState state, int viewerPlayerId)
        {
            if (_root == null) return;

            // The draft is a one-off ceremony, and the game-over screen says it all.
            if (state.InDraft || state.IsGameOver)
            {
                _root.SetActive(false);
                _visible = false;
                _shown = _pending = null;
                _flipStartedAt = _popStartedAt = _fadeStartedAt = -1f;
                _card.localScale = Vector3.one;
                _tile.localScale = Vector3.one;
                return;
            }

            var look = Compose(state, viewerPlayerId);
            float now = Time.unscaledTime;

            if (!_visible)
            {
                _root.SetActive(true);
                _visible = true;
                Apply(look);
                _group.alpha = 0f;
                _fadeStartedAt = now;
                return;
            }

            var heading = _pending ?? _shown;   // what the card shows, or is turning to show
            bool handsChanged = look.Side != heading.Side ||
                                (look.ActorId >= 0 && heading.ActorId >= 0 && look.ActorId != heading.ActorId);
            if (handsChanged)
            {
                // Flip to the other face. Already turning away? Just retarget —
                // the new face goes on when the card is edge-on.
                _pending = look;
                if (_flipStartedAt < 0f || FlipProgress(now) >= 0.5f) _flipStartedAt = now;
            }
            else if (_pending != null)
            {
                _pending = look;   // still turning towards this face: show the latest of it
            }
            else
            {
                bool moved = look.Icon != _shown.Icon || look.Title != _shown.Title ||
                             SubtitleOf(look) != SubtitleOf(_shown);
                Apply(look);
                if (moved) _popStartedAt = now;
            }
        }

        /// <summary>What the box should say for this state, from this viewer's side.</summary>
        static Look Compose(GameState state, int viewerPlayerId)
        {
            var look = new Look();

            if (state.AwaitingChoicesAfterCombat || state.CurrentSlotType == SlotType.Combat)
            {
                look.Side = Side.Combat;
                look.Icon = Icon.Swords;
                look.Title = "COMBAT";
                look.Subtitle = state.AwaitingChoicesAfterCombat ? "Waiting on a choice" : "Every lane fights";
                AddStretch(look, state, viewerPlayerId);
                return look;
            }

            var slot = state.CurrentSlotType;
            if (slot == SlotType.Action)
            {
                bool yours = state.ActivePlayerId == viewerPlayerId;
                bool guys = state.IsMainActionSlot;
                look.Side = yours ? Side.Yours : Side.Theirs;
                look.ActorId = state.ActivePlayerId;
                look.Icon = guys ? Icon.Guy : Icon.Spell;
                look.Title = yours ? "YOUR TURN" : "THEIR TURN";
                look.Subtitle = yours ? (guys ? "Play guys" : "Cast spells")
                                      : (guys ? "Playing guys" : "Casting spells");
                if (state.IsNewTurnPending())
                {
                    // The post-combat beat: the turn is up next, not live yet.
                    look.CountdownFormat = "Starts in {0}";
                    look.Deadline = state.NewTurnStartsUtc;
                }
                else look.Live = true;
                AddStretch(look, state, viewerPlayerId);
                return look;
            }

            // The interlude (shop / augment / event): no stretch to show.
            look.Side = Side.Interlude;
            look.Icon = Icon.Symbol;
            look.Symbol = slot == SlotType.Shop ? "$" : slot == SlotType.Augment ? "+" : "!";
            look.Title = slot == SlotType.Shop ? "SHOP" : slot == SlotType.Augment ? "AUGMENT" : "EVENT";
            look.Subtitle = slot == SlotType.Shop ? "Spend your gold"
                          : slot == SlotType.Augment ? "Pick an augment" : "The match changes";
            if (state.InterludeOpensUtc.HasValue && DateTime.UtcNow < state.InterludeOpensUtc.Value)
            {
                look.CountdownFormat = "Opens in {0}";
                look.Deadline = state.InterludeOpensUtc;
            }
            return look;
        }

        /// <summary>The pips: every action slot of the stretch the current slot
        /// belongs to (the run of action slots up to the next combat), in order,
        /// then that combat. Read from the rotation table, so it follows any change to it.</summary>
        static void AddStretch(Look look, GameState state, int viewerPlayerId)
        {
            int at = state.SlotIndex;
            int fight = Array.FindIndex(Rotation.Slots, at, s => s.Type == SlotType.Combat);
            if (fight < 0) return;

            int start = fight;
            while (start > 0 && Rotation.Slots[start - 1].Type == SlotType.Action) start--;

            for (int i = start; i < fight; i++)
            {
                look.Pips.Add(new Pip
                {
                    Yours = Rotation.Slots[i].PlayerId == viewerPlayerId,
                    TurnStart = Rotation.IsMainActionSlot[i],
                    Timing = i < at ? When.Past : i == at ? When.Now : When.Later,
                });
            }
            look.Fight = at < fight ? When.Later : When.Now;
        }

        /// <summary>Puts a look on the card, right now.</summary>
        void Apply(Look look)
        {
            _shown = look;
            var color = ColorOf(look.Side);
            var panel = Color.Lerp(PanelColor, color, PanelTint);
            panel.a = PanelColor.a;
            _panel.color = panel;

            _tileImage.color = color;
            _tileGlow.color = WithAlpha(color, 0.28f);
            _tileGlow.enabled = _tileGlow.sprite != null;
            _guyIcon.SetActive(look.Icon == Icon.Guy);
            _spellIcon.SetActive(look.Icon == Icon.Spell);
            _swordsIcon.SetActive(look.Icon == Icon.Swords);
            _symbol.gameObject.SetActive(look.Icon == Icon.Symbol);
            _symbol.text = look.Symbol ?? "";

            _title.text = look.Title;
            _title.color = TitleColor;
            _lastSubtitle = SubtitleOf(look);
            _subtitle.text = _lastSubtitle;
            _subtitle.color = Color.Lerp(color, Color.white, 0.5f);

            ApplyPips(look, panel);
        }

        void ApplyPips(Look look, Color panel)
        {
            _breathing = null;
            bool any = look.Pips.Count > 0;
            _pipRow.gameObject.SetActive(any);
            if (!any) return;

            float step = PipSize + PipGap;
            var hole = WithAlpha(panel, 1f);   // the hollow centre matches the panel behind it
            for (int i = 0; i < Mathf.Max(look.Pips.Count, _pips.Count); i++)
            {
                if (i >= look.Pips.Count)
                {
                    _pips[i].Root.gameObject.SetActive(false);
                    continue;
                }

                var refs = i < _pips.Count ? _pips[i] : NewPip();
                var pip = look.Pips[i];
                var color = pip.Yours ? YoursColor : TheirsColor;
                bool now = pip.Timing == When.Now;

                refs.Root.gameObject.SetActive(true);
                refs.Root.anchoredPosition = new Vector2(PipSize * 0.5f + i * step, 0f);
                refs.Root.localScale = Vector3.one * (now ? PipNowScale : 1f);
                refs.Dot.color = WithAlpha(color, AlphaOf(pip.Timing));
                refs.Hole.gameObject.SetActive(!pip.TurnStart);
                refs.Hole.color = hole;
                refs.Halo.enabled = now && refs.Halo.sprite != null;
                refs.Halo.color = WithAlpha(color, 0.35f);

                if (now && look.Live && look.Side == Side.Yours && refs.Halo.enabled)
                {
                    _breathing = refs.Halo;
                    _breathingColor = color;
                }
            }

            // The fight, a little apart from the turns before it.
            _fight.anchoredPosition = new Vector2(PipSize * 0.5f + look.Pips.Count * step + 4f, 0f);
            _fight.localScale = Vector3.one * (look.Fight == When.Now ? 1.25f : 1f);
            _fightMark.color = WithAlpha(CombatColor, AlphaOf(look.Fight));
            _fightHalo.enabled = look.Fight == When.Now && _fightHalo.sprite != null;
            _fightHalo.color = WithAlpha(CombatColor, 0.4f);
        }

        // ------------------------------------------------------------------
        // Per frame
        // ------------------------------------------------------------------

        /// <summary>Runs the fade-in, the flip, the pop, any countdown, and the
        /// current pip's breathing. Cheap and idle when nothing is changing.</summary>
        public void Tick()
        {
            if (!_visible) return;
            float now = Time.unscaledTime;

            if (_fadeStartedAt >= 0f)
            {
                float u = (now - _fadeStartedAt) / FadeSeconds;
                _group.alpha = Mathf.Clamp01(u);
                if (u >= 1f) _fadeStartedAt = -1f;
            }

            if (_flipStartedAt >= 0f)
            {
                float t = FlipProgress(now);
                if (t < 0.5f)
                {
                    float u = t * 2f;
                    _card.localScale = new Vector3(1f - u * u, 1f, 1f);       // speed up into edge-on
                }
                else
                {
                    if (_pending != null)
                    {
                        Apply(_pending);
                        _pending = null;
                    }
                    float u = Mathf.Clamp01((t - 0.5f) * 2f);
                    float k = 1f - (1f - u) * (1f - u) * (1f - u);         // ease back out to full width
                    _card.localScale = new Vector3(k, 1f, 1f);
                    if (t >= 1f)
                    {
                        _card.localScale = Vector3.one;
                        _flipStartedAt = -1f;
                    }
                }
            }

            if (_popStartedAt >= 0f)
            {
                float u = (now - _popStartedAt) / PopSeconds;
                float s = u >= 1f ? 1f : Mathf.LerpUnclamped(0.82f, 1f, EaseOutBack(u));
                _tile.localScale = new Vector3(s, s, 1f);
                if (u >= 1f) _popStartedAt = -1f;
            }

            // "Starts in 2" / "Opens in 3" count down by themselves.
            if (_shown != null && _shown.CountdownFormat != null)
            {
                string text = SubtitleOf(_shown);
                if (text != _lastSubtitle)
                {
                    _lastSubtitle = text;
                    _subtitle.text = text;
                }
            }

            if (_breathing != null)
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(now * 3f);
                _breathing.color = WithAlpha(_breathingColor, 0.22f + 0.45f * pulse);
            }
        }

        float FlipProgress(float now) => (now - _flipStartedAt) / FlipSeconds;

        // ------------------------------------------------------------------
        // Helpers
        // ------------------------------------------------------------------

        static string SubtitleOf(Look look)
        {
            if (look.CountdownFormat == null || !look.Deadline.HasValue) return look.Subtitle;
            double left = (look.Deadline.Value - DateTime.UtcNow).TotalSeconds;
            return string.Format(look.CountdownFormat, Math.Max(0, (int)Math.Ceiling(left)));
        }

        static Color ColorOf(Side side) => side switch
        {
            Side.Yours => YoursColor,
            Side.Theirs => TheirsColor,
            Side.Combat => CombatColor,
            _ => InterludeColor,
        };

        static float AlphaOf(When timing) => timing switch
        {
            When.Past => PastAlpha,
            When.Now => 1f,
            _ => LaterAlpha,
        };

        static Color WithAlpha(Color c, float a) => new Color(c.r, c.g, c.b, a);

        /// <summary>Overshoots a touch, then settles — for the pop.</summary>
        static float EaseOutBack(float u)
        {
            const float c1 = 1.4f, c3 = c1 + 1f;
            float v = u - 1f;
            return 1f + c3 * v * v * v + c1 * v * v;
        }

        Text Label(string name, float x, float top, float width, float height, int size, FontStyle style)
        {
            var label = BoardView.AddLabel(_card, name, new Vector2(0, 1), new Vector2(0, 1), size, TextAnchor.MiddleLeft);
            var rect = (RectTransform)label.transform;
            rect.pivot = new Vector2(0, 1);
            rect.sizeDelta = new Vector2(width, height);
            rect.anchoredPosition = new Vector2(x, -top);
            label.fontStyle = style;
            return label;
        }

        /// <summary>An empty, zero-size rect at the parent's centre — a pivot to hang shapes on.</summary>
        static RectTransform Group(RectTransform parent, string name)
        {
            var rect = BoardView.AddRect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.sizeDelta = Vector2.zero;
            return rect;
        }

        static RectTransform Sized(RectTransform parent, string name, Vector2 size, Vector2 at)
        {
            var rect = BoardView.AddRect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.sizeDelta = size;
            rect.anchoredPosition = at;
            return rect;
        }

        /// <summary>A rounded rect with the given corner radius (in UI units).</summary>
        static Image Rounded(RectTransform rect, Color color, float radius)
        {
            var image = rect.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(image, color, SpriteCornerPx / radius);
            image.raycastTarget = false;
            return image;
        }

        static Image Disc(RectTransform parent, float diameter, Vector2 at) =>
            Rounded(Sized(parent, "Disc", new Vector2(diameter, diameter), at), Color.white, diameter * 0.5f);

        static Image Solid(RectTransform rect, Color color)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        static Image GlowImage(RectTransform rect)
        {
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = UiSprites.Glow;
            image.raycastTarget = false;
            return image;
        }

        /// <summary>A soft glow behind a pip or marker; off until it's the current one.</summary>
        static Image Halo(RectTransform parent, float size)
        {
            var image = GlowImage(Sized(parent, "Halo", new Vector2(size, size), Vector2.zero));
            image.enabled = false;
            return image;
        }
    }
}
