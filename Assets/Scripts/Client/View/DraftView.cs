using System;
using Game.Cards;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The keep-4-cut-4 draft screen: a full-screen overlay shown only during the
    /// one-time opening ceremony (GameState.InDraft), before turn 1. Offers are
    /// presented one at a time, large, in the center; below the card a green KEEP
    /// and a red CUT button with the budget left of each. The right panel shows the
    /// cards currently in the drafting player's deck (hover to enlarge, like the
    /// hand); the left panel shows the cards cut so far. A countdown sits in the
    /// header — when it runs out the server auto-keeps the next cards for you.
    ///
    /// The draft is sequential: player 0 decides on all their offers, then player 1
    /// (GameState.DraftingPlayerId names who's up). This view always renders for
    /// whoever the server says is drafting.
    ///
    /// Built once (Build), shown/hidden with SetVisible, rebuilt from scratch every
    /// Redraw — same brute-force philosophy as ShopView/BoardView.
    /// </summary>
    public class DraftView
    {
        const float CardW = 240f, CardH = 336f;
        const float CenterScale = 1.4f;   // the on-offer card, big enough to read
        const float SideScale = 0.4f;     // deck / cut side-panel thumbnails

        static readonly Color KeepColor = new Color(0.20f, 0.65f, 0.30f);
        static readonly Color KeepColorOff = new Color(0.16f, 0.30f, 0.20f);
        static readonly Color CutColor = new Color(0.75f, 0.25f, 0.25f);
        static readonly Color CutColorOff = new Color(0.34f, 0.18f, 0.18f);

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _canvasRoot;
        Text _timerLabel;
        Text _statusLabel;
        Text _countsLabel;
        Text _progressLabel;

        RectTransform _centerHolder;
        Text _waitingLabel;   // online only: shown in place of the card while the opponent drafts
        Button _keepButton;
        Button _cutButton;

        Text _deckCountLabel;
        RectTransform _deckGrid;
        Text _cutCountLabel;
        RectTransform _cutGrid;

        /// <summary>The card on offer right now, updated every Redraw. The keep/cut
        /// buttons are wired once in Build and read this at click time, so they
        /// always act on whatever is currently centered.</summary>
        CardInstance _current;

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
            bg.gameObject.AddComponent<Image>().color = new Color(0.055f, 0.065f, 0.085f, 0.98f);

            BuildHeader(canvasGo.transform);

            _cutGrid = BuildSidePanel(canvasGo.transform, "CutPanel",
                new Vector2(0.01f, 0.06f), new Vector2(0.24f, 0.89f), out _cutCountLabel);
            _deckGrid = BuildSidePanel(canvasGo.transform, "DeckPanel",
                new Vector2(0.76f, 0.06f), new Vector2(0.99f, 0.89f), out _deckCountLabel);

            _centerHolder = AddRect(canvasGo.transform, "CenterHolder",
                new Vector2(0.27f, 0.30f), new Vector2(0.73f, 0.89f));

            _waitingLabel = AddLabel(canvasGo.transform, "Waiting",
                new Vector2(0.27f, 0.30f), new Vector2(0.73f, 0.89f), 30, TextAnchor.MiddleCenter);
            _waitingLabel.horizontalOverflow = HorizontalWrapMode.Wrap;
            _waitingLabel.color = new Color(0.80f, 0.84f, 0.92f);
            _waitingLabel.gameObject.SetActive(false);

            _keepButton = AddButton(canvasGo.transform, "KeepButton",
                new Vector2(0.5f, 0.20f), new Vector2(0.5f, 0.20f),
                new Vector2(-150, 0), new Vector2(240, 64), "KEEP", 24, () => OnKeepClicked());
            _keepButton.image.color = KeepColor;

            _cutButton = AddButton(canvasGo.transform, "CutButton",
                new Vector2(0.5f, 0.20f), new Vector2(0.5f, 0.20f),
                new Vector2(150, 0), new Vector2(240, 64), "CUT", 24, () => OnCutClicked());
            _cutButton.image.color = CutColor;

            _countsLabel = AddLabel(canvasGo.transform, "Counts",
                new Vector2(0.27f, 0.11f), new Vector2(0.73f, 0.16f), 24, TextAnchor.MiddleCenter);
            _countsLabel.fontStyle = FontStyle.Bold;

            _progressLabel = AddLabel(canvasGo.transform, "Progress",
                new Vector2(0.27f, 0.06f), new Vector2(0.73f, 0.10f), 18, TextAnchor.MiddleCenter);
            _progressLabel.color = new Color(0.7f, 0.75f, 0.85f);

            // Built last so the enlarged hover copy floats above both side panels.
            _preview.Build(canvasGo.transform, _db, _skins);

            _canvasRoot.SetActive(false);
        }

        void BuildHeader(Transform canvas)
        {
            var bar = AddRect(canvas, "Header", new Vector2(0, 0.90f), new Vector2(1, 1));
            bar.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.12f, 0.16f, 0.98f);

            var edge = AddRect(bar, "Edge", new Vector2(0, 0), new Vector2(1, 0));
            edge.pivot = new Vector2(0.5f, 1);
            edge.sizeDelta = new Vector2(0, 2f);
            edge.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.08f);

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

        /// <summary>A titled, scrollable card column (the deck / cut lists). Returns
        /// the grid the caller fills; the count label is handed back to relabel.</summary>
        RectTransform BuildSidePanel(Transform canvas, string name,
            Vector2 anchorMin, Vector2 anchorMax, out Text countLabel)
        {
            var panelGo = new GameObject(name, typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)panelGo.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            panelGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.04f);

            var subHeader = AddRect(rect, "SubHeader", new Vector2(0, 1), new Vector2(1, 1));
            subHeader.pivot = new Vector2(0.5f, 1);
            subHeader.sizeDelta = new Vector2(0, 44);
            subHeader.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.12f, 0.16f, 0.96f);

            countLabel = AddLabel(subHeader, "Count", Vector2.zero, Vector2.one, 17, TextAnchor.MiddleCenter);
            countLabel.fontStyle = FontStyle.Bold;

            var gridArea = AddRect(rect, "GridArea", Vector2.zero, Vector2.one);
            gridArea.offsetMax = new Vector2(0, -44); // leave room for the sub-header

            return BuildScrollGridContent(gridArea, CardW * SideScale, CardH * SideScale);
        }

        // ------------------------------------------------------------------
        // Show / tick / redraw
        // ------------------------------------------------------------------

        public void SetVisible(bool visible)
        {
            _canvasRoot.SetActive(visible);
            if (!visible) _preview.Hide();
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

        /// <param name="viewerPlayerId">Online, this client's fixed player id: while
        /// it isn't their turn they get a waiting screen over their OWN deck —
        /// never the opponent's offers. Null in hot-seat, where the screen always
        /// follows whoever is drafting.</param>
        public void Redraw(GameState state, int? viewerPlayerId = null)
        {
            if (state.DraftingPlayerId < 0 || state.DraftingPlayerId >= state.Players.Length) return;

            bool myTurn = !viewerPlayerId.HasValue || viewerPlayerId.Value == state.DraftingPlayerId;
            var drafter = state.Players[state.DraftingPlayerId];
            var player = myTurn ? drafter : state.Players[viewerPlayerId.Value];

            // Every cell is about to be torn down, so any hover preview is stale.
            _preview.Hide();

            UpdateTimerLabel(state);
            ClearChildren(_centerHolder);

            if (myTurn)
            {
                _statusLabel.text = viewerPlayerId.HasValue
                    ? "YOUR PICKS"
                    : $"PLAYER {state.DraftingPlayerId + 1} — choose";

                bool hasCard = player.DraftIndex >= 0 && player.DraftIndex < player.DraftOffers.Count;
                _current = hasCard ? player.DraftOffers[player.DraftIndex] : null;

                if (hasCard)
                {
                    var view = CardViewFactory.Spawn(_current, _centerHolder, _db, _skins);
                    if (view != null) PlaceCardView(view, CenterScale);
                }

                _countsLabel.text = $"KEEPS LEFT: {player.DraftKeepsRemaining}     CUTS LEFT: {player.DraftCutsRemaining}";
                _progressLabel.text = hasCard
                    ? $"Card {player.DraftIndex + 1} of {player.DraftOffers.Count}"
                    : "";

                _keepButton.interactable = hasCard && player.DraftKeepsRemaining > 0;
                _cutButton.interactable = hasCard && player.DraftCutsRemaining > 0;
                _keepButton.image.color = _keepButton.interactable ? KeepColor : KeepColorOff;
                _cutButton.image.color = _cutButton.interactable ? CutColor : CutColorOff;
            }
            else
            {
                // The draft is sequential: the opponent is mid-picks. Show only
                // their progress, never which cards they're looking at.
                _current = null;
                _statusLabel.text = "OPPONENT IS DRAFTING";
                _waitingLabel.text = player.DraftReady
                    ? "Your picks are locked in.\nWaiting for your opponent to finish theirs…"
                    : "Your opponent picks first.\nYour cards are up next…";
                _countsLabel.text = "";
                _progressLabel.text = drafter.DraftOffers.Count > 0
                    ? $"Opponent: card {Math.Min(drafter.DraftIndex + 1, drafter.DraftOffers.Count)} of {drafter.DraftOffers.Count}"
                    : "";
            }

            _waitingLabel.gameObject.SetActive(!myTurn);
            _keepButton.gameObject.SetActive(myTurn);
            _cutButton.gameObject.SetActive(myTurn);

            RedrawCardColumn(_deckGrid, player.Deck);
            _deckCountLabel.text = $"YOUR DECK ({player.Deck.Count})";

            RedrawCardColumn(_cutGrid, player.DraftCut);
            _cutCountLabel.text = $"CUT ({player.DraftCut.Count})";
        }

        /// <summary>Fills a side panel with read-only, hover-to-enlarge thumbnails.</summary>
        void RedrawCardColumn(RectTransform grid, System.Collections.Generic.List<CardInstance> cards)
        {
            ClearChildren(grid);
            foreach (var card in cards)
            {
                var wrapper = MakeCardCell(grid, card);
                var view = CardViewFactory.Spawn(card, wrapper.transform, _db, _skins);
                if (view != null) PlaceCardView(view, SideScale);
            }
        }

        void OnKeepClicked()
        {
            if (_current != null) _controller.KeepDraftCard(_current);
        }

        void OnCutClicked()
        {
            if (_current != null) _controller.CutDraftCard(_current);
        }

        // ------------------------------------------------------------------
        // helpers (mirror ShopView's — kept local, the codebase's convention
        // for its from-code views rather than a shared UI toolkit)
        // ------------------------------------------------------------------

        /// <summary>A hoverable card slot: transparent background so the enlarged
        /// preview reads against the panel, plus hover reporting.</summary>
        GameObject MakeCardCell(Transform parent, CardInstance card)
        {
            var wrapper = new GameObject("Cell", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)wrapper.transform;
            rect.SetParent(parent, false);
            wrapper.GetComponent<Image>().color = new Color(0, 0, 0, 0.3f);

            _preview.Attach(wrapper, card, inspectOnClick: true);
            return wrapper;
        }

        static void PlaceCardView(CardView view, float scale)
        {
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);

            var rootImage = view.GetComponent<Image>();
            if (rootImage != null) rootImage.raycastTarget = false; // hover belongs to the cell
        }

        static RectTransform BuildScrollGridContent(Transform parent, float cellW, float cellH)
        {
            var scrollGo = new GameObject("Scroll", typeof(RectTransform), typeof(ScrollRect), typeof(RectMask2D));
            var scrollRect = (RectTransform)scrollGo.transform;
            scrollRect.SetParent(parent, false);
            scrollRect.anchorMin = Vector2.zero;
            scrollRect.anchorMax = Vector2.one;
            scrollRect.offsetMin = Vector2.zero;
            scrollRect.offsetMax = Vector2.zero;

            var gridGo = new GameObject("Content", typeof(RectTransform), typeof(GridLayoutGroup), typeof(ContentSizeFitter));
            var gridRect = (RectTransform)gridGo.transform;
            gridRect.SetParent(scrollRect, false);
            gridRect.anchorMin = new Vector2(0, 1);
            gridRect.anchorMax = new Vector2(1, 1);
            gridRect.pivot = new Vector2(0.5f, 1);
            gridRect.offsetMin = Vector2.zero;
            gridRect.offsetMax = Vector2.zero;

            var grid = gridGo.GetComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(cellW, cellH);
            grid.spacing = new Vector2(10, 10);
            grid.padding = new RectOffset(10, 10, 10, 10);
            grid.childAlignment = TextAnchor.UpperCenter;
            gridGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = gridRect;
            scroll.horizontal = false;

            return gridRect;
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

            go.GetComponent<Image>().color = new Color(0.25f, 0.45f, 0.75f);
            var button = go.GetComponent<Button>();
            button.onClick.AddListener(onClick);

            var text = AddLabel(rect, "Label", Vector2.zero, Vector2.one, fontSize, TextAnchor.MiddleCenter);
            text.text = label;
            text.fontStyle = FontStyle.Bold;

            return button;
        }
    }
}
