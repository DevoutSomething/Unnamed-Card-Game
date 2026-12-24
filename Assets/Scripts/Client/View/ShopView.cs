using System;
using System.Linq;
using Game.Cards;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The shop screen: a full-screen overlay shown only during the Shop slot,
    /// on top of the board. Main view: a scrollable grid of the viewer's shop
    /// offers (click to buy). Header: gold, a live countdown, a free-once-per-
    /// visit "New Deck" reroll, a "Remove Card" button, and Done Shopping.
    ///
    /// "Remove Card" pulls up a full-width overlay over the offers — a
    /// scrollable view of the viewer's current deck, each card with a Remove
    /// button (cost scaling shown live) — doubling as the shop's "look at your
    /// deck" view, since browsing it is exactly what removing from it needs.
    ///
    /// In a hot-seat match (no fixed acting player — see GameController.IsHotSeat)
    /// the Shop slot has no single active player the way an Action slot does,
    /// so a small P1/P2 toggle lets both players act in turn on the one shared
    /// screen; online, ShopViewerId is always the client's own fixed player id
    /// and the toggle is hidden.
    ///
    /// An event that hands out a pack (Bountiful) borrows this screen to open it:
    /// the same pack panel and timer, with everything that sells or edits hidden.
    ///
    /// Built once (Build), shown/hidden with SetVisible, rebuilt from scratch
    /// every Redraw — same brute-force philosophy as BoardView.
    /// </summary>
    public class ShopView
    {
        const float CardW = 240f, CardH = 336f;
        const float DeckScale = 0.4f;

        /// <summary>Extra height each deck cell reserves below the card for its
        /// Remove button.</summary>
        const float DeckCellButtonBand = 40f;

        // Price states. Affordable reads as a live price; unaffordable greys the
        // whole tile out rather than just recoloring the number, so "can't buy"
        // is legible from across the shelf without reading anything.
        static readonly Color PriceBarColor = new Color(0.12f, 0.14f, 0.18f, 0.96f);
        static readonly Color PriceBarLockedColor = new Color(0.10f, 0.11f, 0.13f, 0.96f);
        static readonly Color PriceTextColor = new Color(1f, 0.84f, 0.35f);
        static readonly Color PriceTextLockedColor = new Color(0.50f, 0.53f, 0.60f);
        // Done Shopping: blue to click, a green "✓ DONE" stamp once clicked.
        static readonly Color DoneIdleColor = new Color(0.25f, 0.45f, 0.75f);
        static readonly Color DoneWaitingColor = new Color(0.20f, 0.68f, 0.32f);
        static readonly Color DoneWaitingText = new Color(0.50f, 0.92f, 0.60f);
        static readonly Color OpponentWaitingText = new Color(1f, 0.6f, 0.55f);
        const float LockedCardAlpha = 0.35f;

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _canvasRoot;
        Text _goldLabel;
        Text _rerollLabel;
        Text _timerLabel;
        Text _statusLabel;
        Button _doneButton;
        Text _doneLabel;
        bool _waitingOnOpponent;   // we're done, they aren't: the status line pulses
        Button _removeCardButton;
        GameObject _deckPanelRoot;
        Text _deckCountLabel;
        RectTransform _deckGrid;

        GameObject _hotSeatToggle;
        readonly Button[] _hotSeatButtons = new Button[2];
        readonly Text[] _hotSeatLabels = new Text[2];

        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        // Packs: the shop sells packs and nothing else, so the whole middle of
        // the screen is one SHELF of pack tiles — one per shop slot, sized to
        // fit however many the lineup has — with a details card underneath that
        // fills in for whichever tile you're hovering. The opening panel takes
        // the shop over while a pack's cards are being picked; the selection is
        // local until Add/Skip sends it.
        const float PackTileAspect = 190f / 130f;    // the pack art's shape
        const float PackTileMaxW = 250f;
        const float PackTileGap = 22f;
        // Under the art: the price strip, then a row of little buttons for the
        // things that belong to the SLOT rather than to the pack in it — its
        // stock and its reroll.
        const float PackPriceBandH = 30f;
        const float PackFooterH = 32f;
        const float PackTileBandH = PackPriceBandH + PackFooterH + 6f;
        const float PackHoverLift = 14f;             // how far a hovered tile rises
        const float PackHoverSpeed = 9f;             // of the lift, per second
        const float HoverCardH = 246f;
        const float PackCardScale = 0.9f;
        static readonly Color PackSelectedColor = new Color(0.30f, 0.85f, 0.45f);
        static readonly Color RerollChipColor = new Color(0.26f, 0.32f, 0.52f, 0.96f);
        static readonly Color RerollChipSpentColor = new Color(0.17f, 0.19f, 0.25f, 0.96f);
        static readonly Color StockChipColor = new Color(0.14f, 0.16f, 0.21f, 0.96f);
        static readonly Color StockSoldOutColor = new Color(1f, 0.45f, 0.42f);
        static readonly Color StockSpareColor = new Color(0.45f, 0.88f, 0.60f);
        RectTransform _packShelf;
        GameObject _packShelfPanel;   // the shelf, its title and the details card
        Text _titleLabel;
        Text _eventDoneLabel;         // an event's pack is dealt with: waiting for the other one
        RectTransform _hoverCard;
        Text _hoverName, _hoverTier, _hoverBody, _hoverPrice, _hoverHint;
        GameObject _packPanelRoot;
        Text _packTitle;
        RectTransform _packCardsRow;
        Button _packAddButton;
        Text _packAddLabel;
        readonly System.Collections.Generic.HashSet<int> _packSelected = new System.Collections.Generic.HashSet<int>();
        readonly System.Collections.Generic.HashSet<int> _packFlipped = new System.Collections.Generic.HashSet<int>();
        string _packSelectionKey;   // which open pack _packSelected/_packFlipped/_packCells belong to
        Button _packFlipAllButton;
        Button _packSkipButton;

        // Ripping the pack open before the cards show (PackRipFx).
        PackRipFx _rip;
        Image _ripTop, _ripBody;
        Button _ripButton;
        bool _packRipped;           // the on-screen pack has been ripped and its cards dealt
        string _packName = "PACK";

        /// <summary>The open pack's cells, built once per pack so a redraw mid-
        /// flip doesn't cut the animation off; selection just restyles them.</summary>
        class PackCell
        {
            public int Id;
            public CardInstance Card;
            public GameObject Cell;
            public Image Background;
            public Text Rarity;
            public Text Tag;
            public PackCardFx Fx;
        }
        readonly System.Collections.Generic.List<PackCell> _packCells = new System.Collections.Generic.List<PackCell>();

        /// <summary>One pack position on the shelf. Lift is the child that
        /// actually moves on hover, so the hit area (Root) stays put — a tile
        /// that rose out from under the cursor would flicker between hovered
        /// and not.</summary>
        class PackTile
        {
            public int SlotIndex;
            public string PackId;
            public RectTransform Lift;
            public Image Glow;
            public Image Shadow;
            public bool Usable;
            public float Raised;      // 0..1, eased toward Target every frame
            public float Target;
        }
        readonly System.Collections.Generic.List<PackTile> _packTiles =
            new System.Collections.Generic.List<PackTile>();
        int _hoveredTile = -1;

        GameState _lastState;
        Player _lastPlayer;

        // ------------------------------------------------------------------
        // Build (once)
        // ------------------------------------------------------------------

        public void Build(GameController controller, CardDatabase db, CardSkinLibrary skins)
        {
            _controller = controller;
            _db = db;
            _skins = skins;

            var canvasGo = new GameObject("ShopCanvas",
                typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            _canvasRoot = canvasGo;
            var canvas = canvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10; // drawn above the board canvas
            var scaler = canvasGo.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920, 1080);
            scaler.matchWidthOrHeight = 0.5f;

            var bg = AddRect(canvasGo.transform, "Background", Vector2.zero, Vector2.one);
            bg.gameObject.AddComponent<Image>().color = new Color(0.055f, 0.065f, 0.085f, 0.98f);

            BuildHeader(canvasGo.transform);
            BuildPackShelf(canvasGo.transform, new Vector2(0.02f, 0.06f), new Vector2(0.98f, 0.84f));
            BuildDeckPanel(canvasGo.transform, new Vector2(0.02f, 0.06f), new Vector2(0.98f, 0.84f));
            BuildPackPanel(canvasGo.transform, new Vector2(0.02f, 0.06f), new Vector2(0.98f, 0.84f));
            BuildTimerWarnings(canvasGo.transform);

            // Built last so it's the final sibling — the hover preview floats
            // above the offers grid AND the deck panel alike.
            _preview.Build(canvasGo.transform, _db, _skins);

            _canvasRoot.SetActive(false);
        }

        /// <summary>The "Remove Card" overlay: a solid panel over the same
        /// region the offers grid occupies, with its own sub-header (card
        /// count + a Back button) and the deck's scrollable grid below it.</summary>
        void BuildDeckPanel(Transform canvas, Vector2 anchorMin, Vector2 anchorMax)
        {
            _deckPanelRoot = new GameObject("DeckPanel", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)_deckPanelRoot.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _deckPanelRoot.GetComponent<Image>().color = new Color(0.055f, 0.065f, 0.085f, 0.99f);

            var subHeader = AddRect(rect, "SubHeader", new Vector2(0, 1), new Vector2(1, 1));
            subHeader.pivot = new Vector2(0.5f, 1);
            subHeader.sizeDelta = new Vector2(0, 48);
            subHeader.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.12f, 0.16f, 0.96f);

            _deckCountLabel = AddLabel(subHeader, "Count", new Vector2(0, 0), new Vector2(1, 1), 20, TextAnchor.MiddleLeft);
            ((RectTransform)_deckCountLabel.transform).offsetMin = new Vector2(20, 0);

            AddButton(subHeader, "BackButton", new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                new Vector2(-100, 0), new Vector2(180, 38), "Back to Shop", 16,
                () => SetDeckPanelOpen(false));

            var gridArea = AddRect(rect, "GridArea", Vector2.zero, Vector2.one);
            gridArea.offsetMax = new Vector2(0, -48); // leave room for the sub-header

            _deckGrid = BuildScrollGridContent(gridArea, CardW * DeckScale, CardH * DeckScale + DeckCellButtonBand);

            _deckPanelRoot.SetActive(false);
        }

        // ------------------------------------------------------------------
        // Packs
        // ------------------------------------------------------------------

        /// <summary>The shelf: a row of pack tiles across the whole shop, with
        /// the hover details card pinned underneath them.</summary>
        void BuildPackShelf(Transform canvas, Vector2 anchorMin, Vector2 anchorMax)
        {
            _eventDoneLabel = AddLabel(canvas, "EventDone", anchorMin, anchorMax, 28, TextAnchor.MiddleCenter);
            _eventDoneLabel.color = DoneWaitingText;
            _eventDoneLabel.gameObject.SetActive(false);

            var panel = AddRect(canvas, "PackShelf", anchorMin, anchorMax);
            _packShelfPanel = panel.gameObject;
            panel.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.04f);

            var title = AddLabel(panel, "Title", new Vector2(0, 1), new Vector2(1, 1), 22, TextAnchor.MiddleCenter);
            ((RectTransform)title.transform).pivot = new Vector2(0.5f, 1);
            ((RectTransform)title.transform).sizeDelta = new Vector2(0, 44);
            title.text = "PACKS";
            title.fontStyle = FontStyle.Bold;

            // Tiles fill what is left between the title and the details card.
            // Positioned by hand rather than by a layout group: a hovered tile
            // moves, and a layout group would fight it back into line.
            _packShelf = AddRect(panel, "Tiles", Vector2.zero, Vector2.one);
            _packShelf.offsetMax = new Vector2(0, -44);
            _packShelf.offsetMin = new Vector2(0, HoverCardH);

            BuildHoverCard(panel);
        }

        /// <summary>
        /// The details card under the shelf: what the hovered pack holds, its
        /// odds, its tags and what it costs YOU. On hover rather than always
        /// on, because six tiles each carrying a paragraph is unreadable.
        /// </summary>
        void BuildHoverCard(RectTransform panel)
        {
            _hoverCard = AddRect(panel, "HoverCard", new Vector2(0.5f, 0), new Vector2(0.5f, 0));
            _hoverCard.pivot = new Vector2(0.5f, 0);
            _hoverCard.anchoredPosition = new Vector2(0, 18);
            _hoverCard.sizeDelta = new Vector2(1180, HoverCardH - 36);
            var background = _hoverCard.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(background, new Color(0.09f, 0.11f, 0.15f, 0.97f));
            background.raycastTarget = false;   // never steals a click from a tile

            _hoverName = AddLabel(_hoverCard, "Name", new Vector2(0, 1), new Vector2(0.7f, 1), 26, TextAnchor.UpperLeft);
            ((RectTransform)_hoverName.transform).pivot = new Vector2(0.5f, 1);
            ((RectTransform)_hoverName.transform).sizeDelta = new Vector2(-48, 38);
            ((RectTransform)_hoverName.transform).anchoredPosition = new Vector2(0, -16);
            _hoverName.fontStyle = FontStyle.Bold;

            _hoverTier = AddLabel(_hoverCard, "Tier", new Vector2(0.7f, 1), new Vector2(1, 1), 17, TextAnchor.UpperRight);
            ((RectTransform)_hoverTier.transform).pivot = new Vector2(0.5f, 1);
            ((RectTransform)_hoverTier.transform).sizeDelta = new Vector2(-28, 34);
            ((RectTransform)_hoverTier.transform).anchoredPosition = new Vector2(0, -18);
            _hoverTier.color = new Color(0.62f, 0.67f, 0.76f);

            _hoverBody = AddLabel(_hoverCard, "Body", new Vector2(0, 0), new Vector2(1, 1), 17, TextAnchor.UpperLeft);
            ((RectTransform)_hoverBody.transform).offsetMin = new Vector2(26, 52);
            ((RectTransform)_hoverBody.transform).offsetMax = new Vector2(-26, -58);
            _hoverBody.supportRichText = true;
            _hoverBody.horizontalOverflow = HorizontalWrapMode.Wrap;
            _hoverBody.lineSpacing = 1.25f;
            _hoverBody.color = new Color(0.84f, 0.87f, 0.92f);

            _hoverPrice = AddLabel(_hoverCard, "Price", new Vector2(0, 0), new Vector2(1, 0), 22, TextAnchor.LowerRight);
            ((RectTransform)_hoverPrice.transform).pivot = new Vector2(0.5f, 0);
            ((RectTransform)_hoverPrice.transform).sizeDelta = new Vector2(-28, 36);
            ((RectTransform)_hoverPrice.transform).anchoredPosition = new Vector2(0, 14);
            _hoverPrice.fontStyle = FontStyle.Bold;
            _hoverPrice.color = PriceTextColor;

            _hoverHint = AddLabel(_hoverCard, "Hint", Vector2.zero, Vector2.one, 18, TextAnchor.MiddleCenter);
            _hoverHint.text = "Hover a pack to see what is in it.";
            _hoverHint.color = new Color(0.52f, 0.56f, 0.64f);
        }

        /// <summary>The pack-opening takeover: a title, the pack's cards in a
        /// row (click to select/deselect), and Add Selected / Skip.</summary>
        void BuildPackPanel(Transform canvas, Vector2 anchorMin, Vector2 anchorMax)
        {
            _packPanelRoot = new GameObject("PackPanel", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)_packPanelRoot.transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            _packPanelRoot.GetComponent<Image>().color = new Color(0.04f, 0.045f, 0.065f, 0.99f);

            _packTitle = AddLabel(rect, "Title", new Vector2(0, 0.84f), new Vector2(1, 1), 30, TextAnchor.MiddleCenter);
            _packTitle.fontStyle = FontStyle.Bold;
            _packTitle.supportRichText = true;

            _packCardsRow = AddRect(rect, "Cards", new Vector2(0, 0.18f), new Vector2(1, 0.84f));
            var row = _packCardsRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.childAlignment = TextAnchor.MiddleCenter;
            row.spacing = 36f;
            row.childControlWidth = false;
            row.childControlHeight = false;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = false;

            _packAddButton = AddButton(rect, "AddButton", new Vector2(0.5f, 0.08f), new Vector2(0.5f, 0.08f),
                new Vector2(-130, 0), new Vector2(240, 56), "Add Selected", 20, () =>
                {
                    var keep = new int[_packSelected.Count];
                    _packSelected.CopyTo(keep);
                    _controller.ResolvePack(keep);
                });
            _packAddButton.image.color = new Color(0.20f, 0.55f, 0.30f);
            _packAddLabel = _packAddButton.GetComponentInChildren<Text>(true);

            _packSkipButton = AddButton(rect, "SkipButton", new Vector2(0.5f, 0.08f), new Vector2(0.5f, 0.08f),
                new Vector2(130, 0), new Vector2(240, 56), "Skip Pack", 20,
                () => _controller.ResolvePack(new int[0]));
            _packSkipButton.image.color = new Color(0.45f, 0.25f, 0.25f);

            _packFlipAllButton = AddButton(rect, "FlipAllButton", new Vector2(0.5f, 0.08f), new Vector2(0.5f, 0.08f),
                new Vector2(390, 0), new Vector2(200, 56), "Flip All", 20, FlipAllPackCards);
            _packFlipAllButton.image.color = new Color(0.55f, 0.45f, 0.15f);

            // Last, so the sealed pack sits over the cards (they fly out from
            // behind it) and the Rip button sits over the swipe area.
            BuildRipStage(rect);
            _ripButton = AddButton(rect, "RipButton", new Vector2(0.5f, 0.08f), new Vector2(0.5f, 0.08f),
                Vector2.zero, new Vector2(300, 56), "Rip Pack  (Space / R)", 20, () => RipIfWaiting());
            _ripButton.image.color = new Color(0.75f, 0.50f, 0.12f);

            _packPanelRoot.SetActive(false);
        }

        /// <summary>The sealed pack you rip open (PackRipFx): its two torn halves,
        /// the light that leaks out of the tear, the burst, and the seam glint.
        /// The whole panel is the swipe area.</summary>
        void BuildRipStage(RectTransform panel)
        {
            var stage = new GameObject("RipStage", typeof(RectTransform), typeof(Image), typeof(PackRipFx));
            var stageRect = (RectTransform)stage.transform;
            stageRect.SetParent(panel, false);
            stageRect.anchorMin = Vector2.zero;
            stageRect.anchorMax = Vector2.one;
            stageRect.offsetMin = stageRect.offsetMax = Vector2.zero;
            stage.GetComponent<Image>().color = Color.clear;   // catches the swipe anywhere on the panel

            const float packW = 300f * 0.95f, packH = 440f * 0.95f;
            var pack = AddRect(stageRect, "Pack", new Vector2(0.5f, 0.56f), new Vector2(0.5f, 0.56f));
            pack.sizeDelta = new Vector2(packW, packH);

            Image Piece(string name)
            {
                var r = AddRect(pack, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                r.sizeDelta = new Vector2(packW, packH);
                var img = r.gameObject.AddComponent<Image>();
                img.raycastTarget = false;
                r.gameObject.AddComponent<CanvasGroup>().blocksRaycasts = false;
                return img;
            }

            _ripBody = Piece("Body");
            _ripTop = Piece("Top");
            // The strip tears off around the right end of the tear line.
            var top = _ripTop.rectTransform;
            top.pivot = new Vector2(1f, 1f - PackRipFx.TearFromTop);
            top.anchoredPosition = new Vector2(packW * 0.5f, (0.5f - PackRipFx.TearFromTop) * packH);

            Image Light(string name, Vector2 pivot, Vector2 size)
            {
                var r = AddRect(pack, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                r.pivot = pivot;
                r.sizeDelta = size;
                var img = r.gameObject.AddComponent<Image>();
                img.sprite = UiSprites.Glow;
                img.raycastTarget = false;
                img.enabled = false;
                UiSprites.MakeAdditive(img);
                return img;
            }

            _rip = stage.GetComponent<PackRipFx>();
            _rip.Pack = pack;
            _rip.Body = _ripBody.rectTransform;
            _rip.Top = top;
            _rip.BodyGroup = _ripBody.GetComponent<CanvasGroup>();
            _rip.TopGroup = _ripTop.GetComponent<CanvasGroup>();
            _rip.LightLeak = Light("LightLeak", new Vector2(0f, 0.5f), new Vector2(0f, 30f));
            _rip.Burst = Light("Burst", new Vector2(0.5f, 0.5f), new Vector2(packW * 1.1f, packW * 1.1f));
            _rip.Hint = Light("Hint", new Vector2(0.5f, 0.5f), new Vector2(40f, 40f));
            _rip.Ripped = DealPackCards;
            stage.SetActive(false);
        }

        /// <summary>The pack's been ripped: show the cards and fly each one out
        /// of the pack's opening into its spot, one after another.</summary>
        void DealPackCards()
        {
            _packRipped = true;
            _packCardsRow.gameObject.SetActive(true);
            LayoutRebuilder.ForceRebuildLayoutImmediate(_packCardsRow);

            // Just inside the opening, so the cards come up out of the pack.
            Vector3 from = _rip.Pack.TransformPoint(new Vector3(0f, _rip.Pack.rect.height * 0.15f, 0f));
            for (int i = 0; i < _packCells.Count; i++)
            {
                var entry = _packCells[i];
                Vector2 local = ((RectTransform)entry.Cell.transform).InverseTransformPoint(from);
                entry.Fx.DealFrom(local - entry.Fx.BasePosition, 0.05f + i * 0.09f);
            }
            RefreshPackTitle();
            UpdatePackVisuals();
        }

        /// <summary>The instant-rip fallback (Rip button, Space / R). True if a
        /// sealed pack was waiting and is now being ripped.</summary>
        public bool RipIfWaiting()
        {
            if (_rip == null || !_rip.Waiting) return false;
            _rip.RipNow();
            return true;
        }

        /// <summary>A pack's picture (or one of its torn halves, "_top" / "_body"):
        /// the art it names, else the art under its own id, else null.</summary>
        static Sprite PackSprite(Game.Core.Packs.PackDefinition pack, string half = "")
        {
            string id = pack?.Id ?? "free";
            var sprite = string.IsNullOrEmpty(pack?.ArtId) ? null : UiSprites.Load($"packs/pack_{pack.ArtId}{half}");
            return sprite != null ? sprite : UiSprites.Load($"packs/pack_{id}{half}");
        }

        void RedrawPackShelf(GameState state, Player player, bool locked)
        {
            ClearChildren(_packShelf);
            _packTiles.Clear();
            SetHoveredTile(-1);

            bool packOpen = player.OpenPack.Count > 0;

            // The LINEUP IS STATE: one tile per entry in the player's PackStock,
            // which the resolver rolled on shop entry. The view must never
            // decide for itself which packs exist — when it did, the view's
            // filter and the resolver's could drift and a tile could be
            // permanently unbuyable. One list, no drift.
            var slots = new System.Collections.Generic.List<(PackStockEntry Entry, Game.Core.Packs.PackDefinition Pack)>();
            foreach (var entry in player.PackStock)
            {
                var def = Game.Core.Packs.PackCatalog.Get(entry.PackId);
                if (def != null) slots.Add((entry, def));
            }
            if (slots.Count == 0) return;

            // Size the tiles so however many slots the lineup has fit the
            // shelf, capped so a three-slot shop doesn't show three billboards.
            float shelfW = (0.98f - 0.02f) * 1920f;
            float shelfH = (0.84f - 0.06f) * 1080f - 44f - HoverCardH;
            float byWidth = (shelfW - 48f - PackTileGap * (slots.Count - 1)) / slots.Count;
            float byHeight = (shelfH - PackTileBandH - PackHoverLift - 24f) / PackTileAspect;
            float tileW = Mathf.Min(PackTileMaxW, Mathf.Min(byWidth, byHeight));
            float tileH = tileW * PackTileAspect;
            float step = tileW + PackTileGap;
            float firstX = -step * (slots.Count - 1) * 0.5f;

            for (int i = 0; i < slots.Count; i++)
            {
                var (entry, pack) = slots[i];
                // A free SLOT costs nothing however the model prices the pack
                // in it — and this must agree with the resolver, which charges
                // exactly this.
                int price = entry.Free ? 0 : pack.PriceFor(state, player);
                bool claimed = !entry.CanBuy;
                bool affordable = player.Gold >= price;
                bool usable = !locked && !packOpen && !claimed && affordable;

                var root = new GameObject($"Slot{entry.SlotIndex}_{pack.Id}",
                    typeof(RectTransform), typeof(Image), typeof(Button),
                    typeof(CanvasGroup), typeof(PointerHoverRelay));
                var rect = (RectTransform)root.transform;
                rect.SetParent(_packShelf, false);
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = new Vector2(firstX + i * step, 0);
                rect.sizeDelta = new Vector2(tileW, tileH + PackTileBandH);
                root.GetComponent<Image>().color = Color.clear;   // the hit area; the art is a child

                var button = root.GetComponent<Button>();
                button.interactable = usable;
                string packId = pack.Id;
                int slotIndex = entry.SlotIndex;
                button.onClick.AddListener(() => _controller.BuyPack(packId, slotIndex));
                root.GetComponent<CanvasGroup>().alpha = usable || packOpen ? 1f : LockedCardAlpha;

                // The shadow stays on the table while the tile rises off it, so
                // it belongs to the hit area and not to the part that moves.
                var shadow = AddRect(rect, "Shadow", new Vector2(0.5f, 0), new Vector2(0.5f, 0));
                shadow.pivot = new Vector2(0.5f, 0.5f);
                shadow.sizeDelta = new Vector2(tileW * 0.95f, tileH * 0.26f);
                shadow.anchoredPosition = new Vector2(0, 4f);
                var shadowImage = shadow.gameObject.AddComponent<Image>();
                shadowImage.sprite = UiSprites.Glow;
                shadowImage.color = new Color(0f, 0f, 0f, 0f);
                shadowImage.raycastTarget = false;

                var lift = AddRect(rect, "Lift", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                lift.pivot = new Vector2(0.5f, 0.5f);
                lift.sizeDelta = rect.sizeDelta;

                var glow = AddRect(lift, "Glow", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                glow.pivot = new Vector2(0.5f, 0.5f);
                glow.sizeDelta = new Vector2(tileW * 1.35f, (tileH + PackTileBandH) * 1.25f);
                var glowImage = glow.gameObject.AddComponent<Image>();
                glowImage.sprite = UiSprites.Glow;
                glowImage.color = new Color(1f, 0.86f, 0.48f, 0f);
                glowImage.raycastTarget = false;
                UiSprites.MakeAdditive(glowImage);

                var art = AddRect(lift, "Art", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
                art.pivot = new Vector2(0.5f, 1);
                art.sizeDelta = new Vector2(tileW, tileH);
                var artImage = art.gameObject.AddComponent<Image>();
                artImage.sprite = PackSprite(pack);
                artImage.color = artImage.sprite != null ? Color.white : new Color(0.3f, 0.6f, 0.5f);
                artImage.raycastTarget = false;

                // The name sits on the dark band painted into the pack art.
                var name = AddLabel(art, "Name", new Vector2(0.06f, 0.17f), new Vector2(0.94f, 0.32f),
                                    Mathf.RoundToInt(Mathf.Clamp(tileW * 0.085f, 13f, 21f)),
                                    TextAnchor.MiddleCenter);
                name.text = pack.DisplayName.ToUpperInvariant();
                name.fontStyle = FontStyle.Bold;

                // The price strip says the price and only the price. How many
                // are left is a property of the SLOT, and lives below with the
                // reroll — the two things you can change about a slot without
                // changing which pack is in it.
                AddPriceBarText(lift, price == 0 ? "FREE" : $"{price} GOLD", usable,
                                PackFooterH + 6f);

                var footer = AddRect(lift, "Footer", new Vector2(0, 0), new Vector2(1, 0));
                footer.pivot = new Vector2(0.5f, 0);
                footer.sizeDelta = new Vector2(-8f, PackFooterH);
                footer.anchoredPosition = new Vector2(0, 2f);

                // Side by side when the slot can be rerolled, otherwise the
                // stock chip takes the middle on its own.
                float chipH = PackFooterH - 6f;
                float chipW = entry.Rerollable
                    ? (tileW - 8f - 6f) / 2f
                    : Mathf.Min(tileW - 8f, 140f);
                float chipX = entry.Rerollable ? (chipW + 6f) * 0.5f : 0f;

                if (entry.Rerollable)
                {
                    // The count is the player's whole pool, not this slot's, so
                    // every tile shows the same number — which is the honest
                    // thing: spending one here is one fewer everywhere. Spelled
                    // out rather than a recycling glyph, because the built-in
                    // font has no guaranteed U+21BB and a missing-glyph box on
                    // every pack tile is a worse look than a word.
                    var reroll = AddButton(footer, "Reroll",
                        new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                        new Vector2(-chipX, 0), new Vector2(chipW, chipH),
                        $"REROLL {entry.RerollsLeft}", 12,
                        () => _controller.RerollShopSlot(slotIndex));
                    reroll.interactable = !locked && !packOpen && entry.RerollsLeft > 0;
                    // Greyed at zero rather than hidden: "REROLL 0" says why it
                    // can't be clicked, where a missing button says nothing.
                    reroll.image.color = entry.RerollsLeft > 0
                        ? RerollChipColor : RerollChipSpentColor;
                }

                AddStockChip(footer, entry, chipX, chipW, chipH);

                _packTiles.Add(new PackTile
                {
                    SlotIndex = entry.SlotIndex, PackId = pack.Id,
                    Lift = lift, Glow = glowImage, Shadow = shadowImage, Usable = usable,
                });
                int tileIndex = _packTiles.Count - 1;
                var relay = root.GetComponent<PointerHoverRelay>();
                relay.Enter = () => SetHoveredTile(tileIndex);
                relay.Exit = () => { if (_hoveredTile == tileIndex) SetHoveredTile(-1); };
            }
        }

        void SetHoveredTile(int index)
        {
            _hoveredTile = index;
            for (int i = 0; i < _packTiles.Count; i++)
                _packTiles[i].Target = i == index ? 1f : 0f;
            ShowHoverDetails(index);
        }

        /// <summary>Eases the hovered tile up off the shelf, fading its shadow
        /// and glow in with it. Driven from the per-frame countdown tick rather
        /// than a coroutine, because a Redraw destroys and respawns every tile
        /// and a coroutine would be left tweening a dead transform.</summary>
        void TickPackHover()
        {
            float step = Time.unscaledDeltaTime * PackHoverSpeed;
            foreach (var tile in _packTiles)
            {
                if (tile.Lift == null) continue;              // respawned mid-tween
                if (Mathf.Approximately(tile.Raised, tile.Target)) continue;
                tile.Raised = Mathf.MoveTowards(tile.Raised, tile.Target, step);

                tile.Lift.anchoredPosition = new Vector2(0, tile.Raised * PackHoverLift);
                if (tile.Glow != null)
                {
                    var color = tile.Glow.color;
                    color.a = tile.Raised * (tile.Usable ? 0.5f : 0.18f);
                    tile.Glow.color = color;
                }
                if (tile.Shadow != null)
                {
                    var color = tile.Shadow.color;
                    color.a = tile.Raised * 0.45f;
                    tile.Shadow.color = color;
                }
            }
        }

        /// <summary>Fills the details card for a hovered tile, or shows the
        /// hint when nothing is hovered.</summary>
        void ShowHoverDetails(int tileIndex)
        {
            bool show = tileIndex >= 0 && tileIndex < _packTiles.Count &&
                        _lastState != null && _lastPlayer != null;
            var pack = show ? Game.Core.Packs.PackCatalog.Get(_packTiles[tileIndex].PackId) : null;
            var entry = show ? _lastPlayer.FindSlot(_packTiles[tileIndex].SlotIndex) : null;
            show = pack != null && entry != null;

            _hoverHint.gameObject.SetActive(!show);
            _hoverName.gameObject.SetActive(show);
            _hoverTier.gameObject.SetActive(show);
            _hoverBody.gameObject.SetActive(show);
            _hoverPrice.gameObject.SetActive(show);
            if (!show) return;

            _hoverName.text = pack.DisplayName;
            _hoverTier.text = $"{pack.Tier.ToString().ToUpperInvariant()} PACK";

            var body = new System.Text.StringBuilder();
            if (!string.IsNullOrEmpty(pack.Description)) body.Append(pack.Description).Append('\n');

            string odds = PackOddsText(pack, _lastPlayer);
            if (!string.IsNullOrEmpty(odds)) body.Append("ODDS   ").Append(odds).Append('\n');
            body.Append(PackPoolText(pack));
            if (pack.OneTribe)
                body.Append("   TRIBES   ").Append(string.Join(", ", PackRoller.TribesFor(pack,
                    new Game.Core.Packs.PackContext(_lastState, _lastPlayer))));
            body.Append('\n');
            body.Append("STOCK   ").Append(StockText(entry));
            if (pack.Tags != null && pack.Tags.Count > 0)
                body.Append("        TAGS   ").Append(string.Join(", ", pack.Tags));
            _hoverBody.text = body.ToString();

            int worth = pack.PriceFor(_lastState, _lastPlayer);
            int price = entry.Free ? 0 : worth;
            _hoverPrice.text = entry.Free
                ? (worth > 0 ? $"FREE   (worth {worth})" : "FREE")
                : $"{price} GOLD";
            _hoverPrice.color = _lastPlayer.Gold >= price ? PriceTextColor : PriceTextLockedColor;
        }

        static string StockText(PackStockEntry entry)
        {
            if (entry.IsUnlimited) return "unlimited";
            if (entry.Remaining <= 0) return "sold out";
            return entry.Remaining == 1 ? "1 left in this slot"
                                        : $"{entry.Remaining} left in this slot";
        }

        /// <summary>
        /// What a pack's card slots are likely to produce, as one line of
        /// percentages. Each card slot contributes an equal share, split inside
        /// itself by its own rarity table — or given whole to the rarity its
        /// filter pins, which is how a fixed-rarity pack like the Test Pack
        /// reads as one of each.
        ///
        /// The player's pack luck (the Lucky augment) is counted; their hero isn't:
        /// a weight no card can satisfy still shows here, because the shop is not
        /// the place to learn about a content gap. F1 ▸ Simulate a pack is.
        /// Public so a test can hold it to what is really rolled.
        /// </summary>
        public static string PackOddsText(Game.Core.Packs.PackDefinition pack, Player player)
        {
            var share = new System.Collections.Generic.Dictionary<Rarity, float>();
            int cardSlots = 0;
            bool anyUnweighted = false;
            bool bent = false;   // luck changed these odds: say so

            foreach (var slot in pack.Slots)
            {
                if (slot == null || !slot.IsCardSlot) continue;
                cardSlots++;

                var weights = PackRoller.WeightsFor(slot, player);
                bent |= weights != slot.Weights;
                if (weights != null && weights.Count > 0)
                {
                    int total = 0;
                    foreach (var pair in weights) total += Mathf.Max(0, pair.Value);
                    if (total <= 0) { anyUnweighted = true; continue; }
                    foreach (var pair in weights)
                        if (pair.Value > 0) Accumulate(share, pair.Key, pair.Value / (float)total);
                }
                else if (slot.Filter != null && slot.Filter.RarityExact.HasValue)
                {
                    Accumulate(share, slot.Filter.RarityExact.Value, 1f);
                }
                else anyUnweighted = true;
            }

            if (cardSlots == 0) return "";

            var parts = new System.Collections.Generic.List<string>();
            foreach (var rarity in RarityOrder)
            {
                if (!share.TryGetValue(rarity, out float weight) || weight <= 0f) continue;
                float percent = weight / cardSlots * 100f;
                // Small odds keep a decimal: 1.6% must not read as 2%.
                string shown = percent >= 10f ? $"{percent:0}%" : $"{percent:0.#}%";
                string hex = CardPalette.RarityHex(rarity);
                parts.Add($"<color=#{hex}>{rarity}</color> {shown}");
            }
            if (bent) parts.Add($"<color=#{LuckHex}>(+{PackRoller.LuckOf(player)}% luck)</color>");
            if (anyUnweighted) parts.Add(parts.Count == 0 ? "any rarity" : "plus unweighted slots");
            string cards = cardSlots == 1 ? "1 card" : $"{cardSlots} cards";
            return parts.Count == 0 ? cards : cards + "  -  " + string.Join("  ", parts);
        }

        const string LuckHex = "7CE08A";

        static readonly Rarity[] RarityOrder =
            { Rarity.Common, Rarity.Rare, Rarity.Epic, Rarity.Mythic, Rarity.Legendary };

        static void Accumulate(System.Collections.Generic.Dictionary<Rarity, float> share,
                               Rarity rarity, float amount)
        {
            share.TryGetValue(rarity, out float existing);
            share[rarity] = existing + amount;
        }

        /// <summary>Where the pack draws from, in one line. Deliberately coarse:
        /// the exact filters are an authoring concern, and what a player needs
        /// to know is whether this pack is theirs or is anybody's.</summary>
        static string PackPoolText(Game.Core.Packs.PackDefinition pack)
        {
            int cardSlots = 0, heroPool = 0;
            foreach (var slot in pack.Slots)
            {
                if (slot == null || !slot.IsCardSlot) continue;
                cardSlots++;
                if (slot.Filter != null && slot.Filter.HeroPool) heroPool++;
            }
            if (cardSlots == 0) return "No cards in this pack.";
            if (heroPool == cardSlots) return "From the cards your hero can be offered.";
            if (heroPool == 0) return "From the whole card set.";
            return "Some slots roll from your classes, some from the whole set.";
        }

        /// <summary>How much of this SLOT is left, shaped like the reroll
        /// button beside it: both are about the slot, not about the pack that
        /// happens to be sitting in it.</summary>
        static void AddStockChip(Transform footer, PackStockEntry entry,
                                 float x, float width, float height)
        {
            string label;
            Color color;
            if (!entry.CanBuy) { label = "0 LEFT"; color = StockSoldOutColor; }
            else if (entry.IsUnlimited) { label = "NO LIMIT"; color = StockSpareColor; }
            else if (entry.Remaining > 1) { label = $"{entry.Remaining} LEFT"; color = StockSpareColor; }
            else { label = "1 LEFT"; color = new Color(0.66f, 0.70f, 0.78f); }

            var chip = AddRect(footer, "Stock", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            chip.pivot = new Vector2(0.5f, 0.5f);
            chip.sizeDelta = new Vector2(width, height);
            chip.anchoredPosition = new Vector2(x, 0);
            var background = chip.gameObject.AddComponent<Image>();
            background.color = StockChipColor;
            background.raycastTarget = false;      // the buy click belongs to the tile

            var text = AddLabel(chip, "Text", Vector2.zero, Vector2.one, 12, TextAnchor.MiddleCenter);
            text.text = label;
            text.fontStyle = FontStyle.Bold;
            text.color = color;
        }

        /// <param name="bottomOffset">Lifts the strip clear of the footer row
        /// of buttons below it.</param>
        static void AddPriceBarText(Transform cell, string text, bool active,
                                    float bottomOffset = 0f)
        {
            var rect = AddRect(cell, "PriceBar", new Vector2(0, 0), new Vector2(1, 0));
            rect.pivot = new Vector2(0.5f, 0);
            rect.sizeDelta = new Vector2(0, PackPriceBandH);
            rect.anchoredPosition = new Vector2(0, bottomOffset);
            var background = rect.gameObject.AddComponent<Image>();
            background.color = active ? PriceBarColor : PriceBarLockedColor;
            background.raycastTarget = false;
            var label = AddLabel(rect, "Text", Vector2.zero, Vector2.one, 15, TextAnchor.MiddleCenter);
            label.text = text;
            label.fontStyle = FontStyle.Bold;
            label.color = active ? PriceTextColor : PriceTextLockedColor;
        }

        void RedrawOpenPack(Player player)
        {
            bool open = player.OpenPack.Count > 0;
            _packPanelRoot.SetActive(open);
            if (!open)
            {
                if (_packSelectionKey != null) _preview.Unpin();   // its cards just left the screen
                ClearChildren(_packCardsRow);
                _packCells.Clear();
                _packSelected.Clear();
                _packFlipped.Clear();
                _packSelectionKey = null;
                _packRipped = false;
                if (_rip != null) _rip.gameObject.SetActive(false);
                return;
            }

            var pack = Game.Core.Packs.PackCatalog.Get(player.OpenPackId);

            // A different pack than the one on screen: start fresh — sealed, to be
            // ripped, its cards face down and held back until then. The same pack
            // (a redraw for any other reason) keeps everything, so a rip or flip
            // in progress plays out instead of being rebuilt away.
            string key = string.Join(",", player.OpenPack.ConvertAll(c => c.InstanceId.ToString()));
            if (key != _packSelectionKey)
            {
                _packSelected.Clear();
                _packFlipped.Clear();
                _packSelectionKey = key;
                // A pack rebuilt mid-pick (hot-seat P1/P2 switch): the server's
                // selection is the truth — those cards come back flipped and picked.
                foreach (int id in player.OpenPackSelected) { _packSelected.Add(id); _packFlipped.Add(id); }
                BuildPackCells(player);
                StartRip(pack);
            }

            string tribe = pack != null && pack.OneTribe ? SharedTribe(player) : null;
            _packName = ((pack?.DisplayName ?? "Pack") + (tribe == null ? "" : $" - {tribe}")).ToUpperInvariant();
            RefreshPackTitle();

            UpdatePackVisuals();
        }

        /// <summary>The tribe a one-tribe pack came out as, read off its cards:
        /// the first tribe all of them share.</summary>
        string SharedTribe(Player player)
        {
            var defs = player.OpenPack.ConvertAll(c => _db?.Get(c.DefinitionId));
            if (defs.Contains(null)) return null;
            return defs[0].Tribes.Find(t => defs.TrueForAll(d => d.HasTribe(t)));
        }

        void RefreshPackTitle()
        {
            _packTitle.text = _packRipped
                ? $"{_packName}\n<size=18><color=#A0A8B8>Flip the cards, then choose which go into your deck — any number, or none</color></size>"
                : $"RIP YOUR {_packName}\n<size=18><color=#A0A8B8>Swipe across the top to tear it open — or press Space / R</color></size>";
        }

        /// <summary>Puts the sealed pack up to be ripped; the cards stay hidden
        /// until it is (DealPackCards). Without the torn-half art, the whole pack
        /// image stands in and just drops away when ripped.</summary>
        void StartRip(Game.Core.Packs.PackDefinition pack)
        {
            _packRipped = false;
            _packCardsRow.gameObject.SetActive(false);

            var top = PackSprite(pack, "_top");
            var body = PackSprite(pack, "_body");
            _ripTop.sprite = top;
            _ripTop.enabled = top != null;
            _ripBody.sprite = body != null ? body : PackSprite(pack);
            _ripBody.color = _ripBody.sprite != null ? Color.white : new Color(0.3f, 0.6f, 0.5f);
            _rip.Begin();
        }

        void BuildPackCells(Player player)
        {
            _preview.Unpin();
            ClearChildren(_packCardsRow);
            _packCells.Clear();

            foreach (var card in player.OpenPack)
            {
                var def = _db?.Get(card.DefinitionId);
                var rarity = def?.Rarity ?? Rarity.Common;
                int tier = rarity == Rarity.Legendary ? PackCardFx.TierLegendary
                         : rarity == Rarity.Mythic ? PackCardFx.TierMythic
                         : rarity == Rarity.Epic ? PackCardFx.TierEpic
                         : PackCardFx.TierNone;
                bool legendary = tier == PackCardFx.TierLegendary;

                // Face down: no hover preview, or it would give the card away.
                var cell = MakeCardCell(_packCardsRow, null);
                var cellRect = (RectTransform)cell.transform;
                cellRect.sizeDelta = new Vector2(CardW * PackCardScale, CardH * PackCardScale + 40f);

                var glow = AddFxImage(cellRect, "Glow", "glow", CardW * PackCardScale * 1.9f, CardH * PackCardScale * 1.6f);
                var rays = AddFxImage(cellRect, "Rays", "rays", CardH * PackCardScale * 2.2f, CardH * PackCardScale * 2.2f);
                var rays2 = legendary
                    ? AddFxImage(cellRect, "Rays2", "rays", CardH * PackCardScale * 1.8f, CardH * PackCardScale * 1.8f)
                    : null;

                var holder = AddRect(cellRect, "Card", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                holder.sizeDelta = new Vector2(CardW, CardH);

                var view = CardViewFactory.Spawn(card, holder, _db, _skins);
                GameObject front = view != null ? view.gameObject : new GameObject("Front", typeof(RectTransform));
                if (view != null) PlaceCardView(view, 1f, 0f);

                var back = AddRect(holder, "Back", Vector2.zero, Vector2.one);
                var backImage = back.gameObject.AddComponent<Image>();
                backImage.sprite = UiSprites.CardBack;
                backImage.color = backImage.sprite != null ? Color.white : new Color(0.10f, 0.12f, 0.22f);
                backImage.raycastTarget = false;
                front.SetActive(false);

                // Legendary: a light band that sweeps across the back (clipped to it),
                // and a white flash that goes off on reveal (drawn over everything).
                RectTransform shine = null;
                Image flash = null;
                if (legendary)
                {
                    back.gameObject.AddComponent<RectMask2D>();
                    shine = AddRect(back, "Shine", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
                    shine.sizeDelta = new Vector2(CardW * 0.22f, CardH * 1.6f);
                    shine.localRotation = Quaternion.Euler(0f, 0f, -22f);
                    var shineImage = shine.gameObject.AddComponent<Image>();
                    shineImage.sprite = UiSprites.Glow;
                    shineImage.raycastTarget = false;
                    shine.gameObject.SetActive(false);
                }

                var rarityLabel = AddLabel(cellRect, "Rarity", new Vector2(0, 1), new Vector2(1, 1), 18, TextAnchor.MiddleCenter);
                ((RectTransform)rarityLabel.transform).pivot = new Vector2(0.5f, 0);
                ((RectTransform)rarityLabel.transform).sizeDelta = new Vector2(0, 30);
                rarityLabel.text = rarity.ToString().ToUpperInvariant();
                rarityLabel.fontStyle = FontStyle.Bold;
                rarityLabel.color = CardPalette.OfRarity(rarity);

                var tag = AddLabel(cellRect, "Tag", new Vector2(0, 0), new Vector2(1, 0), 17, TextAnchor.MiddleCenter);
                ((RectTransform)tag.transform).pivot = new Vector2(0.5f, 0);
                ((RectTransform)tag.transform).sizeDelta = new Vector2(0, 30);
                tag.fontStyle = FontStyle.Bold;

                if (legendary)
                    flash = AddFxImage(cellRect, "Flash", "glow", CardW * PackCardScale * 1.4f, CardH * PackCardScale * 1.1f);

                var fx = cell.AddComponent<PackCardFx>();
                fx.Card = holder;
                fx.Front = front;
                fx.Back = back.gameObject;
                fx.Glow = glow;
                fx.Rays = rays;
                fx.Rays2 = rays2;
                fx.Shine = shine;
                fx.Flash = flash;
                fx.Tier = tier;
                fx.TierColor = CardPalette.OfRarity(rarity);
                fx.BaseScale = PackCardScale;
                fx.BasePosition = new Vector2(0f, 20f);

                var entry = new PackCell
                {
                    Id = card.InstanceId, Card = card, Cell = cell, Background = cell.GetComponent<Image>(),
                    Rarity = rarityLabel, Tag = tag, Fx = fx,
                };
                _packCells.Add(entry);

                // Already picked before a rebuild: show it face up straight away.
                if (_packFlipped.Contains(card.InstanceId))
                {
                    fx.SetFaceUp();
                    _preview.Attach(cell, card);   // a click picks it; right-click pins
                }

                fx.Flipped = () =>
                {
                    _preview.Attach(entry.Cell, entry.Card);   // safe to preview now
                    UpdatePackVisuals();
                };

                cell.GetComponent<Button>().onClick.AddListener(() =>
                {
                    if (!entry.Fx.FaceUp)
                    {
                        if (entry.Fx.Flipping) return;
                        _packFlipped.Add(entry.Id);
                        entry.Fx.Flip();
                        UpdatePackVisuals();
                        return;
                    }
                    if (!_packSelected.Remove(entry.Id)) _packSelected.Add(entry.Id);
                    UpdatePackVisuals();
                    // Kept on the server too: if the timer runs out, these are what get added.
                    var ids = new int[_packSelected.Count];
                    _packSelected.CopyTo(ids);
                    _controller.SelectPackCards(ids);
                });
            }
        }

        /// <summary>Restyles the pack cells in place: what each label says,
        /// which are selected, and the Add / Flip All buttons.</summary>
        void UpdatePackVisuals()
        {
            bool anyFaceDown = false;
            foreach (var entry in _packCells)
            {
                bool faceUp = entry.Fx.FaceUp;
                bool selected = faceUp && _packSelected.Contains(entry.Id);
                anyFaceDown |= !faceUp && !_packFlipped.Contains(entry.Id);

                entry.Background.color = selected ? new Color(0.30f, 0.85f, 0.45f, 0.25f) : new Color(0, 0, 0, 0.3f);
                entry.Rarity.gameObject.SetActive(faceUp);   // no spoilers before the flip
                entry.Tag.text = !faceUp ? (entry.Fx.Flipping ? "" : "click to flip")
                               : selected ? "✓ ADDING" : "click to add";
                entry.Tag.color = selected ? PackSelectedColor : PriceTextLockedColor;
            }

            // Sealed: only the Rip button. Ripped: flip / add / skip.
            _ripButton.gameObject.SetActive(!_packRipped);
            _packAddButton.gameObject.SetActive(_packRipped);
            _packSkipButton.gameObject.SetActive(_packRipped);
            _packFlipAllButton.gameObject.SetActive(_packRipped && anyFaceDown);
            _packAddLabel.text = _packSelected.Count == 0 ? "Add Selected" : $"Add {_packSelected.Count} to Deck";
            _packAddButton.interactable = _packSelected.Count > 0;
        }

        /// <summary>Flips every still-face-down card, one after another.</summary>
        void FlipAllPackCards()
        {
            float delay = 0f;
            foreach (var entry in _packCells)
            {
                if (entry.Fx.FaceUp || entry.Fx.Flipping) continue;
                _packFlipped.Add(entry.Id);
                entry.Fx.Flip(delay);
                delay += 0.35f;
            }
            UpdatePackVisuals();
        }

        static Image AddFxImage(RectTransform parent, string name, string sprite, float w, float h)
        {
            var rect = AddRect(parent, name, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f));
            rect.sizeDelta = new Vector2(w, h);
            rect.anchoredPosition = new Vector2(0f, 20f);
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = UiSprites.Load("fx/" + sprite);
            image.raycastTarget = false;
            image.enabled = false;   // PackCardFx turns it on when there's something to show
            return image;
        }

        void SetDeckPanelOpen(bool open)
        {
            _deckPanelRoot.SetActive(open);
            _preview.Hide();   // the cells behind/in front of it just changed
            _preview.Unpin();
        }

        void BuildHeader(Transform canvas)
        {
            var bar = AddRect(canvas, "Header", new Vector2(0, 0.86f), new Vector2(1, 1));
            bar.gameObject.AddComponent<Image>().color = new Color(0.10f, 0.12f, 0.16f, 0.98f);

            // Same hairline the board's stat bar uses, so the two screens read
            // as one game rather than two prototypes.
            var edge = AddRect(bar, "Edge", new Vector2(0, 0), new Vector2(1, 0));
            edge.pivot = new Vector2(0.5f, 1);
            edge.sizeDelta = new Vector2(0, 2f);
            edge.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.08f);

            var title = AddLabel(bar, "Title", new Vector2(0, 0), new Vector2(0.25f, 1), 30, TextAnchor.MiddleLeft);
            _titleLabel = title;   // "SHOP" or "EVENT", see Redraw
            title.fontStyle = FontStyle.Bold;
            ((RectTransform)title.transform).offsetMin = new Vector2(24, 0);

            _goldLabel = AddLabel(bar, "Gold", new Vector2(0.25f, 0), new Vector2(0.37f, 1), 24, TextAnchor.MiddleLeft);
            _goldLabel.color = new Color(1f, 0.85f, 0.3f);

            _rerollLabel = AddLabel(bar, "Rerolls", new Vector2(0.37f, 0), new Vector2(0.45f, 1), 19, TextAnchor.MiddleLeft);
            _rerollLabel.color = new Color(0.55f, 0.72f, 1f);
            _rerollLabel.fontStyle = FontStyle.Bold;

            _timerLabel = AddLabel(bar, "Timer", new Vector2(0.45f, 0), new Vector2(0.62f, 1), 26, TextAnchor.MiddleLeft);
            _timerLabel.fontStyle = FontStyle.Bold;

            _statusLabel = AddLabel(bar, "Status", new Vector2(0.62f, 0), new Vector2(1f, 1), 18, TextAnchor.MiddleRight);
            ((RectTransform)_statusLabel.transform).offsetMax = new Vector2(-410, 0);
            _statusLabel.color = OpponentWaitingText;

            _removeCardButton = AddButton(bar, "RemoveCardButton", new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                new Vector2(-380, 0), new Vector2(180, 48), "Edit Draw Pile", 16,
                () => SetDeckPanelOpen(true));

            _doneButton = AddButton(bar, "DoneButton", new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                new Vector2(-190, 0), new Vector2(170, 48), "Done Shopping", 18,
                () => _controller.EndShop());
            _doneLabel = _doneButton.GetComponentInChildren<Text>();

            BuildHotSeatToggle(bar);
        }

        void BuildHotSeatToggle(Transform header)
        {
            _hotSeatToggle = new GameObject("HotSeatToggle", typeof(RectTransform));
            var rect = (RectTransform)_hotSeatToggle.transform;
            rect.SetParent(header, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0, 0.5f);
            rect.anchoredPosition = new Vector2(210, 0);
            rect.sizeDelta = new Vector2(160, 40);

            for (int i = 0; i < 2; i++)
            {
                int playerId = i;
                var btn = AddButton(rect, $"P{i + 1}Toggle", new Vector2(0, 0), new Vector2(0, 0),
                    new Vector2(40 + i * 84, 0), new Vector2(76, 40), $"P{i + 1}", 16,
                    () => _controller.SetHotSeatShopper(playerId));
                _hotSeatButtons[i] = btn;
                _hotSeatLabels[i] = btn.GetComponentInChildren<Text>();
            }
        }

        /// <summary>The Scroll+clip+GridLayoutGroup content alone, filling
        /// whatever parent rect it's given — factored out of BuildScrollGrid so
        /// BuildDeckPanel can drop it below its own sub-header instead of
        /// filling an entire top-level panel.
        ///
        /// Clips with RectMask2D, NOT Mask: a Mask stencils its children against
        /// its own graphic's alpha, so a see-through mask image (the panel's
        /// background is painted by the parent here, not by this rect) writes an
        /// empty stencil and silently culls every card. RectMask2D clips purely
        /// by rectangle and needs no graphic at all.</summary>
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
            grid.spacing = new Vector2(16, 16);
            grid.padding = new RectOffset(16, 16, 16, 16);
            gridGo.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            var scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.content = gridRect;
            scroll.horizontal = false;

            return gridRect;
        }

        /// <summary>GameController calls this every redraw while CurrentSlotType
        /// is Shop, so "visible" is often already true — only reset the deck
        /// panel closed on the actual hidden->visible transition (a fresh shop
        /// visit), not on every redraw within the same visit.</summary>
        public void SetVisible(bool visible)
        {
            bool wasVisible = _canvasRoot.activeSelf;
            _canvasRoot.SetActive(visible);
            if (visible && !wasVisible) SetDeckPanelOpen(false);
            if (!visible) { _preview.Hide(); _preview.Unpin(); }
        }

        // ------------------------------------------------------------------
        // Redraw (every event batch, while the Shop slot is active)
        // ------------------------------------------------------------------

        /// <summary>Called every frame while the Shop slot is active (see
        /// GameController.Update) so the countdown ticks smoothly without the
        /// cost of a full Redraw (which respawns every card view). Safe to
        /// call even when the shop canvas is hidden.</summary>
        public void TickCountdown(GameState state)
        {
            UpdateTimerLabel(state);
            TickPackHover();

            // Done and waiting: a slow breathe on the status line, so it reads as
            // "still waiting" rather than a frozen screen.
            if (_waitingOnOpponent)
            {
                var c = DoneWaitingText;
                c.a = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 3f);
                _statusLabel.color = c;
            }
        }

        void UpdateTimerLabel(GameState state)
        {
            if (!state.ShopDeadlineUtc.HasValue)
            {
                _timerLabel.text = "";
                return;
            }

            double remaining = Math.Max(0, (state.ShopDeadlineUtc.Value - DateTime.UtcNow).TotalSeconds);
            _timerLabel.text = $"{Math.Ceiling(remaining):0}s";
            _timerLabel.color = remaining <= WarnAtSeconds ? new Color(1f, 0.4f, 0.35f) : Color.white;
            TickTimerWarnings(remaining, state.ShopDeadlineUtc.Value);
        }

        // ------------------------------------------------------------------
        // Last-seconds warnings
        // ------------------------------------------------------------------

        const int WarnAtSeconds = 15;
        GameObject _warnBanner;
        CanvasGroup _warnGroup;
        Text _bigCount;
        DateTime _warnedFor;          // the deadline the 15 s banner was already shown for
        float _warnShownAt = -10f;
        int _lastWhole = -1;
        float _secondTickAt = -10f;   // when the timer last ticked over (its pulse)

        /// <summary>The 15-second banner (under the header) and the big 3-2-1
        /// numbers (centre). Both ignore clicks, so they never get in the way.</summary>
        void BuildTimerWarnings(Transform canvas)
        {
            var banner = AddRect(canvas, "TimeWarning", new Vector2(0.5f, 0.84f), new Vector2(0.5f, 0.84f));
            banner.pivot = new Vector2(0.5f, 1f);
            banner.anchoredPosition = new Vector2(0f, -10f);
            banner.sizeDelta = new Vector2(640f, 74f);
            var bg = banner.gameObject.AddComponent<Image>();
            UiSprites.MakeRounded(bg, new Color(0.35f, 0.07f, 0.06f, 0.94f));
            bg.raycastTarget = false;
            _warnGroup = banner.gameObject.AddComponent<CanvasGroup>();
            _warnGroup.blocksRaycasts = false;
            _warnGroup.interactable = false;

            var title = AddLabel(banner, "Title", new Vector2(0, 0.45f), new Vector2(1, 1), 28, TextAnchor.MiddleCenter);
            title.text = $"{WarnAtSeconds} SECONDS LEFT";
            title.fontStyle = FontStyle.Bold;
            title.color = new Color(1f, 0.85f, 0.8f);
            var detail = AddLabel(banner, "Detail", new Vector2(0, 0), new Vector2(1, 0.48f), 15, TextAnchor.MiddleCenter);
            detail.text = "An open pack will be submitted with the cards you've selected";
            detail.color = new Color(1f, 0.75f, 0.7f);
            _warnBanner = banner.gameObject;
            _warnBanner.SetActive(false);

            _bigCount = AddLabel(canvas, "Countdown", new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), 220, TextAnchor.MiddleCenter);
            _bigCount.rectTransform.sizeDelta = new Vector2(400f, 300f);
            _bigCount.fontStyle = FontStyle.Bold;
            _bigCount.gameObject.SetActive(false);
        }

        void TickTimerWarnings(double remaining, DateTime deadline)
        {
            float now = Time.unscaledTime;
            int whole = (int)Math.Ceiling(remaining);

            // The banner: once per shop visit, as the clock crosses 15 s.
            if (whole <= WarnAtSeconds && whole > 0 && _warnedFor != deadline)
            {
                _warnedFor = deadline;
                _warnShownAt = now;
            }
            float bt = now - _warnShownAt;
            bool bannerOn = bt < 3.4f;
            _warnBanner.SetActive(bannerOn);
            if (bannerOn) _warnGroup.alpha = Mathf.Clamp01(bt / 0.25f) * Mathf.Clamp01((3.4f - bt) / 0.6f);

            // The timer label pulses once a second through the last 15.
            if (whole != _lastWhole)
            {
                _lastWhole = whole;
                _secondTickAt = now;
            }
            float pulse = whole <= WarnAtSeconds && whole > 0 ? Mathf.Clamp01(1f - (now - _secondTickAt) / 0.35f) : 0f;
            _timerLabel.rectTransform.localScale = Vector3.one * (1f + 0.25f * pulse);

            // 3, 2, 1: a big number pops in the middle and fades — present, but
            // translucent and short, so it doesn't get in the way of a last click.
            bool counting = whole >= 1 && whole <= 3 && remaining > 0;
            _bigCount.gameObject.SetActive(counting);
            if (counting)
            {
                float t = Mathf.Clamp01((now - _secondTickAt) / 0.85f);
                _bigCount.text = whole.ToString();
                _bigCount.rectTransform.localScale = Vector3.one * Mathf.Lerp(1.5f, 1f, 1f - Mathf.Pow(1f - t, 3f));
                _bigCount.color = new Color(1f, 0.45f, 0.40f, 0.55f * (1f - t));
            }
        }

        public void Redraw(GameState state, int viewerPlayerId)
        {
            var player = state.Players[viewerPlayerId];
            var opponent = state.Players[1 - viewerPlayerId];

            // Every cell is about to be torn down and respawned, so any preview
            // anchored to one of them is already stale.
            _preview.Hide();

            UpdateTimerLabel(state);
            _goldLabel.text = $"GOLD {player.Gold}";
            // The header's number is the whole shelf's; spending one is
            // slot-specific, which is what the chips under each pack say. The
            // chip only exists when there are some — an always-visible
            // "REROLLS 0" would advertise a resource most matches never see.
            int rerolls = player.TotalShopRerolls;
            bool isEvent = state.CurrentSlotType == SlotType.Event;
            _titleLabel.text = isEvent ? "EVENT" : "SHOP";
            _goldLabel.gameObject.SetActive(!isEvent);
            _doneButton.gameObject.SetActive(!isEvent);
            _removeCardButton.gameObject.SetActive(!isEvent);
            _packShelfPanel.SetActive(!isEvent);
            _rerollLabel.gameObject.SetActive(rerolls > 0);
            _rerollLabel.text = rerolls == 1 ? "1 REROLL" : $"{rerolls} REROLLS";
            // At an event there is no Done button: dealing with your pack is being done.
            bool IsDone(Player p) => isEvent ? p.OpenPack.Count == 0 : p.ShopReady;
            bool locked = IsDone(player), opponentDone = IsDone(opponent);
            _eventDoneLabel.gameObject.SetActive(isEvent && locked);
            _eventDoneLabel.text = $"Waiting for P{opponent.Id + 1} to open their pack…";

            // Done Shopping, once clicked, becomes a full-colour green "✓ DONE"
            // stamp — the old greyed-out button read as "can't click", not "you
            // already did" — and the status line says who we're waiting for.
            _waitingOnOpponent = locked && !opponentDone;
            var colors = _doneButton.colors;
            colors.disabledColor = locked ? Color.white : ColorBlock.defaultColorBlock.disabledColor;
            _doneButton.colors = colors;
            _doneButton.image.color = locked ? DoneWaitingColor : DoneIdleColor;
            _doneLabel.text = locked ? "✓ DONE" : "Done Shopping";
            if (locked)
            {
                _statusLabel.text = opponentDone ? "" : "Done! Waiting for opponent…";
                _statusLabel.color = DoneWaitingText;
            }
            else
            {
                _statusLabel.text = opponentDone ? "opponent is waiting on you..." : "";
                _statusLabel.color = OpponentWaitingText;
            }

            _doneButton.interactable = !locked;
            _removeCardButton.interactable = !locked;
            _deckCountLabel.text = $"YOUR DRAW PILE ({player.Deck.Count} cards)";

            bool hotSeat = _controller.IsHotSeat;
            _hotSeatToggle.SetActive(hotSeat);
            if (hotSeat)
            {
                for (int i = 0; i < 2; i++)
                {
                    bool selected = i == viewerPlayerId;
                    _hotSeatButtons[i].image.color = selected ? new Color(0.25f, 0.55f, 0.95f) : new Color(0.3f, 0.3f, 0.32f);
                    _hotSeatLabels[i].text = IsDone(state.Players[i]) ? $"P{i + 1} ✓" : $"P{i + 1}";
                }
            }

            _lastState = state;
            _lastPlayer = player;
            bool packOpen = player.OpenPack.Count > 0;
            _doneButton.interactable = !locked && !packOpen;   // finish the pack first

            RedrawPackShelf(state, player, locked);
            RedrawDeck(player, locked);
            RedrawOpenPack(player);
        }

        /// <summary>The draw pile, and only the draw pile — the shop edits what
        /// you'll draw, never your hand or the guys already deployed.</summary>
        void RedrawDeck(Player player, bool locked)
        {
            ClearChildren(_deckGrid);

            // Every removal this visit costs the same scaling price, so the
            // whole list previews one figure — it's the NEXT removal's cost.
            int cost = CommandResolver.NextRemoveCost(player);
            bool affordable = player.Gold >= cost;

            foreach (var card in player.Deck)
            {
                var wrapper = MakeCardCell(_deckGrid, card);
                // The cell reserves DeckCellButtonBand at the bottom for the
                // button; lift the card by half that so they don't overlap.
                var view = CardViewFactory.Spawn(card, wrapper.transform, _db, _skins);
                if (view != null) PlaceCardView(view, DeckScale, DeckCellButtonBand * 0.5f);

                var removed = card;
                var removeBtn = AddButton(wrapper.transform, "Remove",
                    new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0, 16),
                    new Vector2(CardW * DeckScale - 8, 28), $"Remove ({cost}g)", 13,
                    () => _controller.RemoveCardFromDeck(removed));
                removeBtn.interactable = !locked && affordable;
            }
        }

        /// <summary>A clickable, hoverable card slot: background + Button +
        /// hover reporting (the caller spawns the CardView into it) + an
        /// optional corner tag.</summary>
        GameObject MakeCardCell(Transform parent, CardInstance card)
        {
            var wrapper = new GameObject("Cell", typeof(RectTransform), typeof(Image), typeof(Button));
            var rect = (RectTransform)wrapper.transform;
            rect.SetParent(parent, false);
            wrapper.GetComponent<Image>().color = new Color(0, 0, 0, 0.3f);

            _preview.Attach(wrapper, card, pinOnClick: true);
            return wrapper;
        }

        /// <param name="yOffset">Shifts the card up inside its cell, so a deck
        /// cell's Remove button (anchored along the bottom) has clear room
        /// instead of sitting on top of the card art.</param>
        static void PlaceCardView(CardView view, float scale, float yOffset = 0f)
        {
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0, yOffset);
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);

            var rootImage = view.GetComponent<Image>();
            if (rootImage != null) rootImage.raycastTarget = false; // clicks go to the wrapper's Button
        }

        // ------------------------------------------------------------------
        // helpers (mirrors BoardView's — kept local rather than shared, since
        // this is the only other view built entirely from code)
        // ------------------------------------------------------------------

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
