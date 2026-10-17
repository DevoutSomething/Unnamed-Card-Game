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
    /// Built once (Build), shown/hidden with SetVisible, rebuilt from scratch
    /// every Redraw — same brute-force philosophy as BoardView.
    /// </summary>
    public class ShopView
    {
        const float CardW = 240f, CardH = 336f;
        const float OfferScale = 0.55f;
        const float DeckScale = 0.4f;

        /// <summary>Extra height each deck cell reserves below the card for its
        /// Remove button.</summary>
        const float DeckCellButtonBand = 40f;

        /// <summary>Extra height each offer cell reserves below the card for its
        /// price bar.</summary>
        const float OfferCellPriceBand = 34f;

        // Offer states. Affordable reads as a live price; unaffordable greys the
        // whole cell out rather than just recoloring the number, so "can't buy"
        // is legible from across the grid without reading anything.
        static readonly Color PriceBarColor = new Color(0.12f, 0.14f, 0.18f, 0.96f);
        static readonly Color PriceBarLockedColor = new Color(0.10f, 0.11f, 0.13f, 0.96f);
        static readonly Color PriceTextColor = new Color(1f, 0.84f, 0.35f);
        static readonly Color PriceTextLockedColor = new Color(0.50f, 0.53f, 0.60f);
        const float LockedCardAlpha = 0.35f;

        // Must match CommandResolver's ShopRemoveBaseCost/ShopRemoveCostIncrement —
        // duplicated here only for a live cost-preview label; the server is the
        // sole source of truth and re-validates on every RemoveCardFromDeckCommand.
        const int RemoveBaseCost = 5;
        const int RemoveCostIncrement = 5;

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _canvasRoot;
        Text _goldLabel;
        Text _timerLabel;
        Text _statusLabel;
        Button _doneButton;
        Button _removeCardButton;
        RectTransform _offersGrid;

        GameObject _deckPanelRoot;
        Text _deckCountLabel;
        RectTransform _deckGrid;

        GameObject _hotSeatToggle;
        readonly Button[] _hotSeatButtons = new Button[2];
        readonly Text[] _hotSeatLabels = new Text[2];

        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        // Packs: a column of pack tiles left of the offers grid, and the
        // opening panel that takes over the shop while a pack's cards are
        // being picked. The selection is local until Add/Skip sends it.
        const float PackTileW = 130f, PackTileH = 190f;   // three tiles fit the column
        const float PackCardScale = 0.9f;
        static readonly Color PackSelectedColor = new Color(0.30f, 0.85f, 0.45f);
        RectTransform _packColumn;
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
        Player _lastPlayer;
        static readonly System.Collections.Generic.Dictionary<string, Sprite> _packSprites =
            new System.Collections.Generic.Dictionary<string, Sprite>();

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
            BuildPackColumn(canvasGo.transform, new Vector2(0.02f, 0.06f), new Vector2(0.135f, 0.84f));
            _offersGrid = BuildScrollGrid(canvasGo.transform, "Offers",
                new Vector2(0.145f, 0.06f), new Vector2(0.98f, 0.84f),
                CardW * OfferScale, CardH * OfferScale + OfferCellPriceBand);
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

        void BuildPackColumn(Transform canvas, Vector2 anchorMin, Vector2 anchorMax)
        {
            var panel = AddRect(canvas, "PackColumn", anchorMin, anchorMax);
            panel.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0.04f);

            var title = AddLabel(panel, "Title", new Vector2(0, 1), new Vector2(1, 1), 22, TextAnchor.MiddleCenter);
            ((RectTransform)title.transform).pivot = new Vector2(0.5f, 1);
            ((RectTransform)title.transform).sizeDelta = new Vector2(0, 44);
            title.text = "PACKS";
            title.fontStyle = FontStyle.Bold;

            _packColumn = AddRect(panel, "Tiles", Vector2.zero, Vector2.one);
            _packColumn.offsetMax = new Vector2(0, -44);
            var layout = _packColumn.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.spacing = 18f;
            layout.padding = new RectOffset(0, 0, 6, 6);
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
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
                img.sprite = FxSprite("glow");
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

        static Sprite PackSprite(string packId)
        {
            if (_packSprites.TryGetValue(packId, out var cached)) return cached;
            // Loaded as a texture and wrapped at runtime, so it works however
            // Unity happened to import the PNG (Default or Sprite).
            var tex = Resources.Load<Texture2D>($"UI/packs/pack_{packId}");
            var sprite = tex == null ? null
                : Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            _packSprites[packId] = sprite;
            return sprite;
        }

        void RedrawPackColumn(GameState state, Player player, bool locked)
        {
            ClearChildren(_packColumn);
            bool packOpen = player.OpenPack.Count > 0;

            // The LINEUP IS STATE: one tile per entry in the player's PackStock,
            // which the resolver filled on shop entry. The view must never decide
            // for itself which packs exist — when it did, the view's filter and
            // the resolver's could drift and a tile could be permanently
            // unbuyable. One list, no drift.
            var slots = new System.Collections.Generic.List<(PackStockEntry Entry, Game.Core.Packs.PackDefinition Pack)>();
            foreach (var entry in player.PackStock)
            {
                var def = Game.Core.Packs.PackCatalog.Get(entry.PackId);
                if (def != null) slots.Add((entry, def));
            }

            // Size the tiles so however many packs are listed fit the column
            // (up to the full PackTileW x PackTileH when there's room).
            const float columnH = (0.84f - 0.06f) * 1080f - 44f - 12f;   // panel height minus title + padding
            float perTile = (columnH - 18f * (slots.Count - 1)) / Mathf.Max(1, slots.Count);
            float tileH = Mathf.Min(PackTileH, perTile - 34f);
            float tileW = tileH * (PackTileW / PackTileH);

            foreach (var (entry, pack) in slots)
            {
                // This SLOT's own supply: -1 = unlimited, 0 = sold out.
                int remaining = entry.Remaining;
                bool claimed = !entry.CanBuy;
                // Must be the player's price, not the global one, or the tile
                // and the resolver disagree about what a pack costs.
                int price = pack.PriceFor(state, player);
                bool affordable = player.Gold >= price;
                bool usable = !locked && !packOpen && !claimed && affordable;

                var tile = new GameObject($"Pack_{pack.Id}", typeof(RectTransform), typeof(Image), typeof(Button),
                                          typeof(CanvasGroup));
                var rect = (RectTransform)tile.transform;
                rect.SetParent(_packColumn, false);
                rect.sizeDelta = new Vector2(tileW, tileH + 34f);
                tile.GetComponent<Image>().color = Color.clear;   // the hit area; the art is its child
                var button = tile.GetComponent<Button>();
                button.interactable = usable;
                string packId = pack.Id;
                button.onClick.AddListener(() => _controller.BuyPack(packId));
                tile.GetComponent<CanvasGroup>().alpha = usable || packOpen ? 1f : LockedCardAlpha;

                var art = AddRect(rect, "Art", new Vector2(0.5f, 1), new Vector2(0.5f, 1));
                art.pivot = new Vector2(0.5f, 1);
                art.sizeDelta = new Vector2(tileW, tileH);
                var artImage = art.gameObject.AddComponent<Image>();
                artImage.sprite = PackSprite(pack.Id);
                artImage.color = artImage.sprite != null ? Color.white : new Color(0.3f, 0.6f, 0.5f);
                artImage.raycastTarget = false;

                // The name sits on the dark band painted into the pack art.
                var name = AddLabel(art, "Name", new Vector2(0.08f, 0.17f), new Vector2(0.92f, 0.32f), 19, TextAnchor.MiddleCenter);
                name.text = pack.DisplayName.ToUpperInvariant();
                name.fontStyle = FontStyle.Bold;

                // A slot with more than one left says so, since "SOLD OUT"
                // arriving with no warning reads as a bug.
                string priceText = claimed ? "SOLD OUT" : price == 0 ? "FREE" : $"{price} GOLD";
                if (!claimed && remaining > 1) priceText += $"  (x{remaining})";
                AddPriceBarText(rect, priceText, usable);
            }
        }

        static void AddPriceBarText(Transform cell, string text, bool active)
        {
            var rect = AddRect(cell, "PriceBar", new Vector2(0, 0), new Vector2(1, 0));
            rect.pivot = new Vector2(0.5f, 0);
            rect.sizeDelta = new Vector2(0, 28f);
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
                StartRip(pack?.Id ?? "free");
            }

            _packName = (pack?.DisplayName ?? "Pack").ToUpperInvariant();
            RefreshPackTitle();

            UpdatePackVisuals();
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
        void StartRip(string packId)
        {
            _packRipped = false;
            _packCardsRow.gameObject.SetActive(false);

            var top = UiSprites.Load($"packs/pack_{packId}_top");
            var body = UiSprites.Load($"packs/pack_{packId}_body");
            _ripTop.sprite = top;
            _ripTop.enabled = top != null;
            _ripBody.sprite = body ?? PackSprite(packId);
            _ripBody.color = _ripBody.sprite != null ? Color.white : new Color(0.3f, 0.6f, 0.5f);
            _rip.Begin();
        }

        void BuildPackCells(Player player)
        {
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
                backImage.sprite = FxSprite("card_back");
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
                    shineImage.sprite = FxSprite("glow");
                    shineImage.raycastTarget = false;
                    shine.gameObject.SetActive(false);
                }

                var rarityLabel = AddLabel(cellRect, "Rarity", new Vector2(0, 1), new Vector2(1, 1), 18, TextAnchor.MiddleCenter);
                ((RectTransform)rarityLabel.transform).pivot = new Vector2(0.5f, 0);
                ((RectTransform)rarityLabel.transform).sizeDelta = new Vector2(0, 30);
                rarityLabel.text = rarity.ToString().ToUpperInvariant();
                rarityLabel.fontStyle = FontStyle.Bold;
                rarityLabel.color = RarityColor(rarity);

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
                fx.TierColor = legendary ? new Color(1f, 0.80f, 0.22f) : RarityColor(rarity);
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
                    _preview.Attach(cell, card);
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
            image.sprite = FxSprite(sprite);
            image.raycastTarget = false;
            image.enabled = false;   // PackCardFx turns it on when there's something to show
            return image;
        }

        static Sprite FxSprite(string name)
        {
            string key = "fx/" + name;
            if (_packSprites.TryGetValue(key, out var cached)) return cached;
            var tex = Resources.Load<Texture2D>($"UI/fx/{name}");
            var sprite = tex == null ? null
                : Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f));
            _packSprites[key] = sprite;
            return sprite;
        }

        static Color RarityColor(Rarity rarity) => rarity switch
        {
            Rarity.Rare => new Color(0.35f, 0.62f, 1f),
            Rarity.Epic => new Color(0.75f, 0.45f, 1f),
            Rarity.Mythic => new Color(1f, 0.30f, 0.28f),
            Rarity.Legendary => new Color(1f, 0.78f, 0.22f),
            _ => new Color(0.75f, 0.77f, 0.80f),
        };

        void SetDeckPanelOpen(bool open)
        {
            _deckPanelRoot.SetActive(open);
            _preview.Hide();   // the cells behind/in front of it just changed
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
            title.text = "SHOP";
            title.fontStyle = FontStyle.Bold;
            ((RectTransform)title.transform).offsetMin = new Vector2(24, 0);

            _goldLabel = AddLabel(bar, "Gold", new Vector2(0.25f, 0), new Vector2(0.45f, 1), 24, TextAnchor.MiddleLeft);
            _goldLabel.color = new Color(1f, 0.85f, 0.3f);

            _timerLabel = AddLabel(bar, "Timer", new Vector2(0.45f, 0), new Vector2(0.62f, 1), 26, TextAnchor.MiddleLeft);
            _timerLabel.fontStyle = FontStyle.Bold;

            _statusLabel = AddLabel(bar, "Status", new Vector2(0.62f, 0), new Vector2(1f, 1), 18, TextAnchor.MiddleRight);
            ((RectTransform)_statusLabel.transform).offsetMax = new Vector2(-410, 0);
            _statusLabel.color = new Color(1f, 0.6f, 0.55f);

            _removeCardButton = AddButton(bar, "RemoveCardButton", new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                new Vector2(-380, 0), new Vector2(180, 48), "Edit Draw Pile", 16,
                () => SetDeckPanelOpen(true));

            _doneButton = AddButton(bar, "DoneButton", new Vector2(1, 0.5f), new Vector2(1, 0.5f),
                new Vector2(-190, 0), new Vector2(170, 48), "Done Shopping", 18,
                () => _controller.EndShop());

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

        /// <summary>A scrollable, cell-sized grid anchored to a sub-region of the
        /// canvas — the same GridLayoutGroup+ScrollRect construction CardGallery
        /// uses for its full-screen debug grid, parameterized down to one panel.</summary>
        static RectTransform BuildScrollGrid(Transform canvas, string name,
            Vector2 anchorMin, Vector2 anchorMax, float cellW, float cellH)
        {
            var panelGo = new GameObject(name + "Panel", typeof(RectTransform), typeof(Image));
            var panelRect = (RectTransform)panelGo.transform;
            panelRect.SetParent(canvas, false);
            panelRect.anchorMin = anchorMin;
            panelRect.anchorMax = anchorMax;
            panelRect.offsetMin = Vector2.zero;
            panelRect.offsetMax = Vector2.zero;
            panelGo.GetComponent<Image>().color = new Color(1f, 1f, 1f, 0.04f);

            return BuildScrollGridContent(panelRect, cellW, cellH);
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
            if (!visible) _preview.Hide();
        }

        // ------------------------------------------------------------------
        // Redraw (every event batch, while the Shop slot is active)
        // ------------------------------------------------------------------

        /// <summary>Called every frame while the Shop slot is active (see
        /// GameController.Update) so the countdown ticks smoothly without the
        /// cost of a full Redraw (which respawns every card view). Safe to
        /// call even when the shop canvas is hidden.</summary>
        public void TickCountdown(GameState state) => UpdateTimerLabel(state);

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
            _statusLabel.text = opponent.ShopReady && !player.ShopReady ? "opponent is waiting on you..." : "";

            bool locked = player.ShopReady;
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
                    _hotSeatLabels[i].text = state.Players[i].ShopReady ? $"P{i + 1} ✓" : $"P{i + 1}";
                }
            }

            _lastPlayer = player;
            bool packOpen = player.OpenPack.Count > 0;
            _doneButton.interactable = !locked && !packOpen;   // finish the pack first

            RedrawPackColumn(state, player, locked);
            RedrawOffers(player, locked);
            RedrawDeck(player, locked);
            RedrawOpenPack(player);
        }

        void RedrawOffers(Player player, bool locked)
        {
            ClearChildren(_offersGrid);

            foreach (var card in player.ShopOffers)
            {
                var def = _db?.Get(card.DefinitionId);
                int price = def?.GoldCost ?? 0;
                bool affordable = player.Gold >= price;

                var wrapper = MakeCardCell(_offersGrid, card);
                var button = wrapper.GetComponent<Button>();
                button.interactable = !locked && affordable;
                button.onClick.AddListener(() => _controller.BuyCard(card));

                var view = CardViewFactory.Spawn(card, wrapper.transform, _db, _skins);
                if (view != null)
                {
                    // Lifted clear of the price bar the cell reserves below it.
                    PlaceCardView(view, OfferScale, OfferCellPriceBand * 0.5f);

                    // Dim the card itself, not just its price — an unaffordable
                    // offer should read as unavailable at a glance. Hovering
                    // still shows it at full strength in the preview.
                    var group = view.gameObject.AddComponent<CanvasGroup>();
                    group.alpha = affordable ? 1f : LockedCardAlpha;
                }

                AddPriceBar(wrapper.transform, price, affordable);
            }
        }

        /// <summary>The offer's price on its own bar under the card, so the cost
        /// is always readable at cell size instead of tucked in a corner.</summary>
        static void AddPriceBar(Transform cell, int price, bool affordable)
        {
            var rect = AddRect(cell, "PriceBar", new Vector2(0, 0), new Vector2(1, 0));
            rect.pivot = new Vector2(0.5f, 0);
            rect.sizeDelta = new Vector2(-10f, OfferCellPriceBand - 9f);
            rect.anchoredPosition = new Vector2(0, 5f);

            var background = rect.gameObject.AddComponent<Image>();
            background.color = affordable ? PriceBarColor : PriceBarLockedColor;
            background.raycastTarget = false;   // the click belongs to the cell

            var label = AddLabel(rect, "Text", Vector2.zero, Vector2.one, 15, TextAnchor.MiddleCenter);
            label.text = $"{price} GOLD";
            label.fontStyle = FontStyle.Bold;
            label.color = affordable ? PriceTextColor : PriceTextLockedColor;
        }

        /// <summary>The draw pile, and only the draw pile — the shop edits what
        /// you'll draw, never your hand or the guys already deployed.</summary>
        void RedrawDeck(Player player, bool locked)
        {
            ClearChildren(_deckGrid);

            // Every removal this visit costs the same scaling price, so the
            // whole list previews one figure — it's the NEXT removal's cost.
            int cost = RemoveBaseCost + RemoveCostIncrement * player.ShopRemovalsThisVisit;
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

            _preview.Attach(wrapper, card);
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
