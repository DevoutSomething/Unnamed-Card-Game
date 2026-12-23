using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The keep-4-cut-4 draft screen, Reels/Shorts style: the card on offer
    /// sits big in the middle; a red CUT panel on the left and a green KEEP panel
    /// on the right each hold one slot per pick (4 + 4 by default), filling in
    /// as you decide — so what you've kept, what you've cut and what's left are
    /// all visible at a glance. Decide with the big ✕ CUT / KEEP ✓ buttons, by
    /// swiping the card left (cut) or right (keep), or with ← / A and → / D.
    /// A countdown sits in the header — when it runs out the server auto-keeps
    /// the next cards for you.
    ///
    /// Online the draft is simultaneous (GameState.SimultaneousDraft): both players
    /// pick at once on one shared timer, and whoever finishes first sees a waiting
    /// message over their own slots — never the opponent's offers. Hot-seat it is
    /// sequential: player 0 decides on all their offers, then player 1
    /// (GameState.DraftingPlayerId).
    ///
    /// Built once (Build), shown/hidden with SetVisible, rebuilt every Redraw.
    /// </summary>
    public class DraftView
    {
        const float CardW = 240f, CardH = 336f;
        const float CenterScale = 1.4f;   // the on-offer card, big enough to read
        const float SlotScale = 0.6f;     // a filled keep/cut slot

        static readonly Color KeepColor = new Color(0.20f, 0.68f, 0.32f);
        static readonly Color KeepColorOff = new Color(0.16f, 0.30f, 0.20f);
        static readonly Color CutColor = new Color(0.82f, 0.26f, 0.24f);
        static readonly Color CutColorOff = new Color(0.34f, 0.18f, 0.18f);

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _canvasRoot;
        Text _timerLabel;
        Text _statusLabel;
        Text _progressLabel;
        Text _hintLabel;

        RectTransform _centerHolder;
        DraftSwipe _swipe;
        Text _waitingLabel;   // online only: shown in place of the card while the opponent drafts
        Button _keepButton;
        Button _cutButton;

        RectTransform _keepSlots, _cutSlots;
        Text _keepTitle, _cutTitle;

        /// <summary>The card on offer right now, updated every Redraw. The keep/cut
        /// buttons, swipe and keys all read this at decision time, so they always
        /// act on whatever is currently centered.</summary>
        CardInstance _current;
        bool _canKeep, _canCut;
        int _lastViewer = -1;

        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller, CardDatabase db, CardSkinLibrary skins)
        {
            _controller = controller;
            _db = db;
            _skins = skins;

            var canvasGo = new GameObject("DraftCanvas",
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvasRoot = canvasGo;
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 15; // above the board; the draft never coexists with shop/augment
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var bg = AddRect(canvasGo.transform, "Background", Vector2.zero, Vector2.one);
            var bgImage = bg.gameObject.AddComponent<Image>();
            bgImage.sprite = UiSprites.Load("fx/board_bg");
            bgImage.color = bgImage.sprite != null ? new Color(0.85f, 0.85f, 0.9f) : new Color(0.055f, 0.065f, 0.085f, 0.98f);

            BuildHeader(canvasGo.transform);

            _cutSlots = BuildSlotPanel(canvasGo.transform, "CutPanel",
                new Vector2(0.02f, 0.08f), new Vector2(0.27f, 0.88f), CutColor, out _cutTitle);
            _keepSlots = BuildSlotPanel(canvasGo.transform, "KeepPanel",
                new Vector2(0.73f, 0.08f), new Vector2(0.98f, 0.88f), KeepColor, out _keepTitle);

            // The card on offer: a swipe area whose inner rect follows your drag.
            _centerHolder = AddRect(canvasGo.transform, "CenterHolder",
                new Vector2(0.29f, 0.26f), new Vector2(0.71f, 0.88f));
            var catcher = _centerHolder.gameObject.AddComponent<Image>();
            catcher.color = Color.clear;   // catches the swipe
            var swipeRect = AddRect(_centerHolder, "Swipe", Vector2.zero, Vector2.one);
            _swipe = _centerHolder.gameObject.AddComponent<DraftSwipe>();
            _swipe.Card = swipeRect;
            _swipe.KeepStamp = AddStamp(_centerHolder, "KEEP ✓", KeepColor, new Vector2(0.75f, 0.85f), -14f);
            _swipe.CutStamp = AddStamp(_centerHolder, "✕ CUT", CutColor, new Vector2(0.25f, 0.85f), 14f);
            _swipe.CanKeep = () => _canKeep;
            _swipe.CanCut = () => _canCut;
            _swipe.Keep = TryKeep;
            _swipe.Cut = TryCut;
            _swipe.Dragging = _preview.SetSuppressed;   // the card's text would stay behind as it moves

            _waitingLabel = AddLabel(canvasGo.transform, "Waiting",
                new Vector2(0.29f, 0.26f), new Vector2(0.71f, 0.88f), 30, TextAnchor.MiddleCenter);
            _waitingLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
            _waitingLabel.color = new Color(0.80f, 0.84f, 0.92f);
            _waitingLabel.gameObject.SetActive(false);

            _cutButton = AddButton(canvasGo.transform, "CutButton",
                new Vector2(0.5f, 0.17f), new Vector2(0.5f, 0.17f),
                new Vector2(-175, 0), new Vector2(320, 88), "✕  CUT", 34, () => TryCut());
            _keepButton = AddButton(canvasGo.transform, "KeepButton",
                new Vector2(0.5f, 0.17f), new Vector2(0.5f, 0.17f),
                new Vector2(175, 0), new Vector2(320, 88), "KEEP  ✓", 34, () => TryKeep());

            _hintLabel = AddLabel(canvasGo.transform, "Hint",
                new Vector2(0.29f, 0.07f), new Vector2(0.71f, 0.11f), 17, TextAnchor.MiddleCenter);
            _hintLabel.text = "Swipe the card left to cut, right to keep   ·   ← / A  cut     → / D  keep";
            _hintLabel.color = new Color(0.62f, 0.66f, 0.76f);

            _progressLabel = AddLabel(canvasGo.transform, "Progress",
                new Vector2(0.29f, 0.03f), new Vector2(0.71f, 0.07f), 17, TextAnchor.MiddleCenter);
            _progressLabel.color = new Color(0.62f, 0.66f, 0.76f);

            // Built last so the enlarged hover copy floats above the slots.
            _preview.Build(canvasGo.transform, _db, _skins);

            _canvasRoot.SetActive(false);
        }

        void BuildHeader(Transform canvas)
        {
            var bar = AddRect(canvas, "Header", new Vector2(0, 0.90f), new Vector2(1, 1));
            bar.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.12f, 0.16f, 0.98f);

            var title = AddLabel(bar, "Title", new Vector2(0, 0), new Vector2(0.4f, 1), 28, TextAnchor.MiddleLeft);
            title.text = "DRAFT  —  KEEP 4, CUT 4";
            title.fontStyle = FontStyle.Bold;
            ((RectTransform)title.transform).offsetMin = new Vector2(24, 0);

            _timerLabel = AddLabel(bar, "Timer", new Vector2(0.4f, 0), new Vector2(0.6f, 1), 28, TextAnchor.MiddleCenter);
            _timerLabel.fontStyle = FontStyle.Bold;

            _statusLabel = AddLabel(bar, "Status", new Vector2(0.6f, 0), new Vector2(1, 1), 22, TextAnchor.MiddleRight);
            _statusLabel.color = new Color(1f, 0.85f, 0.4f);
            ((RectTransform)_statusLabel.transform).offsetMax = new Vector2(-24, 0);
        }

        /// <summary>A KEEP or CUT panel: a big coloured title with its count, and a
        /// 2-column grid that Redraw fills with one slot per pick.</summary>
        RectTransform BuildSlotPanel(Transform canvas, string name, Vector2 anchorMin, Vector2 anchorMax,
                                     Color color, out Text title)
        {
            var panel = AddRect(canvas, name, anchorMin, anchorMax);
            var panelImage = panel.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(panelImage, new Color(color.r * 0.25f, color.g * 0.25f, color.b * 0.25f, 0.85f));

            var band = AddRect(panel, "TitleBand", new Vector2(0, 1), new Vector2(1, 1));
            band.pivot = new Vector2(0.5f, 1);
            band.sizeDelta = new Vector2(-24, 78);
            band.anchoredPosition = new Vector2(0, -12);
            var bandImage = band.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(bandImage, color);
            title = AddLabel(band, "Title", Vector2.zero, Vector2.one, 40, TextAnchor.MiddleCenter);
            title.fontStyle = FontStyle.Bold;

            var grid = AddRect(panel, "Slots", Vector2.zero, Vector2.one);
            grid.offsetMax = new Vector2(0, -100);
            var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
            layout.cellSize = new Vector2(CardW * SlotScale, CardH * SlotScale);
            layout.spacing = new Vector2(16, 16);
            layout.padding = new RectOffset(10, 10, 6, 10);
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            layout.constraintCount = 2;
            return grid;
        }

        static Text AddStamp(Transform parent, string text, Color color, Vector2 anchor, float angle)
        {
            var stamp = AddLabel(parent, "Stamp", anchor, anchor, 64, TextAnchor.MiddleCenter);
            stamp.rectTransform.sizeDelta = new Vector2(360, 100);
            stamp.rectTransform.localRotation = Quaternion.Euler(0, 0, angle);
            stamp.text = text;
            stamp.fontStyle = FontStyle.Bold;
            stamp.color = new Color(color.r, color.g, color.b, 0f);
            return stamp;
        }

        // ------------------------------------------------------------------
        // Show / tick / redraw
        // ------------------------------------------------------------------

        public void SetVisible(bool visible)
        {
            _canvasRoot.SetActive(visible);
            if (!visible) { _preview.Hide(); _preview.Unpin(); }
        }

        /// <summary>Called every frame while the Draft phase is active so the
        /// countdown ticks smoothly without a full Redraw. Safe when hidden.</summary>
        public void TickCountdown(GameState state) => UpdateTimerLabel(state);

        void UpdateTimerLabel(GameState state)
        {
            if (!state.DraftDeadlineUtc.HasValue)
            {
                _timerLabel.text = "";
                return;
            }

            double remaining = Math.Max(0, (state.DraftDeadlineUtc.Value - DateTime.UtcNow).TotalSeconds);
            _timerLabel.text = $"{Math.Ceiling(remaining):0}s";
            _timerLabel.color = remaining <= 10 ? new Color(1f, 0.4f, 0.35f) : Color.white;
        }

        /// <summary>A player's hero by display name, or null when they have none
        /// (an unconfigured catalog, or a match started without a pick).</summary>
        static string HeroNameOf(Player player)
            => !string.IsNullOrEmpty(player?.HeroId) &&
               HeroRuntime.Database.TryGet(player.HeroId, out var hero)
                ? hero.DisplayName : null;

        /// <param name="viewerPlayerId">Online, this client's fixed player id: once
        /// their picks are done (or before a sequential draft reaches them) they get
        /// a waiting screen over their OWN slots — never the opponent's offers.
        /// Null in hot-seat, where the screen always follows whoever is drafting.</param>
        public void Redraw(GameState state, int? viewerPlayerId = null)
        {
            if (state.DraftingPlayerId < 0 || state.DraftingPlayerId >= state.Players.Length) return;

            // Whose picks this screen shows: hot-seat, whoever is drafting; online,
            // always this client's own. It's "my turn" while they still have cards
            // to decide on — at once with the opponent in a simultaneous draft,
            // only when the draft has reached them in a sequential one.
            int viewer = viewerPlayerId ?? state.DraftingPlayerId;
            var player = state.Players[viewer];
            var opponent = state.Players[1 - viewer];
            bool myTurn = !player.DraftReady && (state.SimultaneousDraft || viewer == state.DraftingPlayerId);

            _preview.Hide();
            // The draft passing to the other player (hot-seat): not theirs to read.
            if (viewer != _lastViewer) _preview.Unpin();
            _lastViewer = viewer;
            UpdateTimerLabel(state);
            ClearChildren(_swipe.Card);
            _swipe.ResetCard();

            // Kept so far = the offers already decided on, minus the ones cut.
            // Matched by InstanceId, never by reference: online the guest's state
            // is rebuilt from JSON, so DraftCut and DraftOffers hold separate
            // copies of the same card and a reference check matched nothing —
            // every decided card read as kept (8 keeps, 4 cuts).
            int decided = Mathf.Clamp(player.DraftIndex, 0, player.DraftOffers.Count);
            var cutIds = new HashSet<int>(player.DraftCut.Select(c => c.InstanceId));
            var kept = player.DraftOffers.Take(decided).Where(c => !cutIds.Contains(c.InstanceId)).ToList();
            int keepTotal = kept.Count + player.DraftKeepsRemaining;
            int cutTotal = player.DraftCut.Count + player.DraftCutsRemaining;

            if (myTurn)
            {
                // Name the hero. These cards come from that hero's pool and
                // nothing else does, so if an offer looks off-class this line is
                // the first thing to read.
                string hero = HeroNameOf(player);
                _statusLabel.text = viewerPlayerId.HasValue
                    ? (hero == null ? "YOUR PICKS" : $"YOUR PICKS   ·   {hero}")
                    : $"PLAYER {state.DraftingPlayerId + 1} — choose"
                      + (hero == null ? "" : $"   ·   {hero}");

                bool hasCard = player.DraftIndex >= 0 && player.DraftIndex < player.DraftOffers.Count;
                _current = hasCard ? player.DraftOffers[player.DraftIndex] : null;
                if (hasCard)
                {
                    var view = CardViewFactory.Spawn(_current, _swipe.Card, _db, _skins);
                    if (view != null)
                    {
                        PlaceCardView(view, CenterScale);
                        // Big enough to look at already, so hovering adds only its
                        // text — which an art may have left off. The card takes the
                        // pointer for that; a swipe still reaches the area around it.
                        view.GetComponent<Image>().raycastTarget = true;
                        _preview.Attach(view.gameObject, _current, pinOnClick: true, textOnly: true);
                    }
                }

                _canKeep = hasCard && player.DraftKeepsRemaining > 0;
                _canCut = hasCard && player.DraftCutsRemaining > 0;
                _progressLabel.text = hasCard
                    ? $"Card {player.DraftIndex + 1} of {player.DraftOffers.Count}   ·   your deck: {player.Deck.Count} cards"
                    : "";
            }
            else
            {
                // Waiting on the opponent (we're done, or a sequential draft hasn't
                // reached us). Show only their progress, never which cards they're
                // looking at.
                _current = null;
                _canKeep = _canCut = false;
                string theirs = HeroNameOf(opponent);
                _statusLabel.text = theirs == null
                    ? "OPPONENT IS DRAFTING"
                    : $"OPPONENT IS DRAFTING   ·   {theirs}";
                _waitingLabel.text = player.DraftReady
                    ? "Your picks are locked in.\nWaiting for your opponent to finish theirs…"
                    : "Your opponent picks first.\nYour cards are up next…";
                _progressLabel.text = opponent.DraftOffers.Count > 0
                    ? $"Opponent: card {Math.Min(opponent.DraftIndex + 1, opponent.DraftOffers.Count)} of {opponent.DraftOffers.Count}"
                    : "";
            }

            _keepButton.interactable = _canKeep;
            _cutButton.interactable = _canCut;
            _keepButton.image.color = _canKeep ? KeepColor : KeepColorOff;
            _cutButton.image.color = _canCut ? CutColor : CutColorOff;
            _waitingLabel.gameObject.SetActive(!myTurn);
            _keepButton.gameObject.SetActive(myTurn);
            _cutButton.gameObject.SetActive(myTurn);
            _hintLabel.gameObject.SetActive(myTurn);
            _swipe.enabled = myTurn;

            RedrawSlots(_keepSlots, kept, keepTotal, KeepColor);
            RedrawSlots(_cutSlots, player.DraftCut, cutTotal, CutColor);
            _keepTitle.text = $"KEEP  {kept.Count}/{keepTotal}";
            _cutTitle.text = $"CUT  {player.DraftCut.Count}/{cutTotal}";
        }

        /// <summary>One slot per pick: filled slots show the card (hover to
        /// read, click to pin); empty ones are numbered wells, the next one
        /// to fill brighter so you can see where the card will land.</summary>
        void RedrawSlots(RectTransform grid, List<CardInstance> cards, int total, Color color)
        {
            ClearChildren(grid);
            for (int i = 0; i < total; i++)
            {
                var cell = new GameObject($"Slot{i + 1}", typeof(RectTransform), typeof(Image));
                var rect = (RectTransform)cell.transform;
                rect.SetParent(grid, false);
                var image = cell.GetComponent<Image>();

                if (i < cards.Count)
                {
                    UiSprites.MakeRounded(image, new Color(color.r, color.g, color.b, 0.55f), 1.4f);
                    _preview.Attach(cell, cards[i], pinOnClick: true);
                    var view = CardViewFactory.Spawn(cards[i], rect, _db, _skins);
                    if (view != null) PlaceCardView(view, SlotScale * 0.94f);
                }
                else
                {
                    bool next = i == cards.Count;
                    UiSprites.MakeRounded(image, new Color(color.r, color.g, color.b, next ? 0.30f : 0.10f), 1.4f);
                    image.raycastTarget = false;
                    var number = AddLabel(rect, "Number", Vector2.zero, Vector2.one, 54, TextAnchor.MiddleCenter);
                    number.text = (i + 1).ToString();
                    number.fontStyle = FontStyle.Bold;
                    number.color = new Color(1f, 1f, 1f, next ? 0.45f : 0.15f);
                }
            }
        }

        /// <summary>Keep the centered card — button, swipe right, → / D.</summary>
        public bool TryKeep()
        {
            if (_current == null || !_canKeep) return false;
            _preview.Unpin();   // that card is dealt with
            _controller.KeepDraftCard(_current);
            return true;
        }

        /// <summary>Cut the centered card — button, swipe left, ← / A.</summary>
        public bool TryCut()
        {
            if (_current == null || !_canCut) return false;
            _preview.Unpin();
            _controller.CutDraftCard(_current);
            return true;
        }

        // ------------------------------------------------------------------
        // helpers (mirror ShopView's — kept local, the codebase's convention
        // for its from-code views rather than a shared UI toolkit)
        // ------------------------------------------------------------------

        static void PlaceCardView(CardView view, float scale)
        {
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);

            foreach (var graphic in view.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;   // hover/swipe belong to the cell or the swipe area
        }

        static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        static RectTransform AddRect(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            return rect;
        }

        static Text AddLabel(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax,
                             int size, TextAnchor align)
        {
            var rect = AddRect(parent, name, anchorMin, anchorMax);
            var text = rect.gameObject.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.alignment = align;
            text.color = Color.white;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;
            return text;
        }

        static Button AddButton(Transform parent, string name, Vector2 anchorMin, Vector2 anchorMax,
                                Vector2 anchoredPosition, Vector2 size, string label, int fontSize,
                                UnityEngine.Events.UnityAction onClick)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.anchoredPosition = anchoredPosition;
            rect.sizeDelta = size;

            UiSprites.MakeRounded(go.GetComponent<Image>(), new Color(0.25f, 0.45f, 0.75f), 0.8f);
            var button = go.GetComponent<Button>();
            button.onClick.AddListener(onClick);

            var text = AddLabel(rect, "Label", Vector2.zero, Vector2.one, fontSize, TextAnchor.MiddleCenter);
            text.text = label;
            text.fontStyle = FontStyle.Bold;

            return button;
        }
    }
}
