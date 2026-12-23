using System.Linq;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.Server;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The Heroes screen: every hero on the left; on the right the one you clicked,
    /// with how it plays, the cards it starts with and the skins you can put on it.
    ///
    /// Looking at a hero changes nothing. Only two things here do: clicking a skin
    /// (equipped and saved at once) and "Play as", which makes the hero yours.
    /// What's equipped is read from the controller's Loadout on every redraw, never
    /// remembered here, so this can't disagree with the Collection or a match.
    /// </summary>
    public class HeroesView
    {
        const float CardW = 240f, CardH = 336f;

        // ------------------------------------------------------ easily changeable
        // Laid out for 1920x1080. The two panels sit side by side under the title.
        const float PanelTop = 140f, PanelH = 900f;
        const float RosterX = 40f, RosterW = 600f, RosterPad = 20f;
        const float DetailX = 664f, DetailW = 1216f, DetailPad = 28f;

        // Roster: 3 x 176 + 2 x 16 = 560, the panel's width inside its padding.
        const int RosterColumns = 3;
        const float TileW = 176f, TileH = 224f, TileGap = 16f, TilePortrait = 152f;

        // The clicked hero: portrait and button on the left, words beside them, and
        // everything from LowerTop down for the deck and the skins.
        const float PortraitSize = 300f, PlayH = 56f;
        const float LowerTop = 420f;

        // Deck: 9 x 120 + 8 x 10 = 1160, the panel's width inside its padding.
        const int DeckColumns = 9;
        const float ThumbScale = 0.5f, ThumbGap = 10f, CountH = 22f;
        const float SkinW = 150f, SkinH = 176f, SkinPortrait = 116f;

        const string NormalSkinName = "Classic";   // what a hero's normal look is called
        const string NoDeckText = "No set starter deck yet. This hero is dealt 10 random cards from their pool.";

        static readonly Color SelectedColor = new Color(0.13f, 0.24f, 0.40f);
        static readonly Color ClassChip = new Color(0.20f, 0.36f, 0.60f);
        static readonly Color TagChip = UiKit.Quiet;

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;
        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        GameObject _root;
        RectTransform _roster;      // the hero tiles
        Image _portrait;
        Button _play;
        RectTransform _about;       // name, chips, summary
        RectTransform _lower;       // starter deck, skins

        string _shownId;            // the hero being looked at, not necessarily yours

        // ------------------------------------------------------------------
        // Build
        // ------------------------------------------------------------------

        public void Build(GameController controller, CardDatabase db, CardSkinLibrary skins)
        {
            _controller = controller;
            _db = db;
            _skins = skins;

            _root = UiKit.NewCanvas("HeroesCanvas", 60);
            var canvas = _root.transform;
            UiKit.MenuBackground(canvas);
            UiKit.ScreenTitle(canvas, "HEROES", "Click a hero to see how it plays and to change its skin.");
            UiKit.BackButton(canvas, _controller.OnBackToMainMenuClicked);
            BuildRoster(canvas);
            BuildDetail(canvas);
            _preview.Build(canvas, db, skins);   // last, so an enlarged card is on top of everything

            _root.SetActive(false);
        }

        void BuildRoster(Transform canvas)
        {
            var panel = AddPanel(canvas, "Roster", RosterX, RosterW);
            UiKit.Scroll(UiKit.Fill(panel, "Inner", RosterPad), "Tiles", out _roster, TileGap, new Vector2(TileW, TileH));
            FixColumns(_roster.GetComponent<GridLayoutGroup>(), RosterColumns);
        }

        void BuildDetail(Transform canvas)
        {
            var topLeft = new Vector2(0f, 1f);
            var panel = AddPanel(canvas, "Detail", DetailX, DetailW);

            var frame = UiKit.Rect(panel, "Portrait", topLeft, new Vector2(DetailPad, -DetailPad),
                                   new Vector2(PortraitSize, PortraitSize));
            _portrait = AddPortrait(frame, 6f);
            _play = UiKit.Button(panel, "Play", "", UiKit.Go, topLeft,
                                 new Vector2(DetailPad, -(DetailPad + PortraitSize + 14f)), new Vector2(PortraitSize, PlayH),
                                 () =>
                                 {
                                     _controller.SetPreferredHero(_shownId);
                                     Redraw();
                                 }, 22);

            // Both of these scroll, so a long summary or a big deck is never cut off
            // and never runs into what's below it.
            float aboutX = DetailPad + PortraitSize + 28f;
            var about = UiKit.Rect(panel, "About", topLeft, new Vector2(aboutX, -DetailPad),
                                   new Vector2(DetailW - aboutX - DetailPad, PortraitSize + 14f + PlayH));
            UiKit.Scroll(about, "Scroll", out _about, 12f);

            var lower = UiKit.Rect(panel, "Lower", topLeft, new Vector2(DetailPad, -LowerTop),
                                   new Vector2(DetailW - DetailPad * 2f, PanelH - LowerTop - DetailPad));
            UiKit.Scroll(lower, "Scroll", out _lower, 6f);
        }

        static RectTransform AddPanel(Transform canvas, string name, float x, float width)
        {
            var panel = UiKit.Rect(canvas, name, new Vector2(0f, 1f), new Vector2(x, -PanelTop), new Vector2(width, PanelH));
            UiKit.Rounded(panel, UiKit.Panel, 20f, raycast: true);
            return panel;
        }

        // ------------------------------------------------------------------
        // Show and hide
        // ------------------------------------------------------------------

        /// <summary>Opens on the hero you play.</summary>
        public void Show()
        {
            _controller.EnsureHeroesPicked();
            _root.SetActive(true);   // before drawing: only active layouts can be measured
            var mine = HeroRuntime.Database.Get(_controller.GetSelectedHero(0));
            Look(mine ?? HeroRuntime.Database.All.FirstOrDefault());
        }

        public void Hide()
        {
            _preview.Unpin();
            _preview.Hide();
            _root.SetActive(false);
        }

        void Look(HeroDefinition hero)
        {
            _shownId = hero?.HeroId;
            _about.anchoredPosition = Vector2.zero;   // back to the top
            _lower.anchoredPosition = Vector2.zero;
            Redraw();
        }

        // ------------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------------

        void Redraw()
        {
            // The small cards are about to be replaced; don't leave one's copy floating.
            _preview.Unpin();
            _preview.Hide();
            UiKit.Clear(_roster);
            UiKit.Clear(_about);
            UiKit.Clear(_lower);

            foreach (var hero in HeroRuntime.Database.All) AddHeroTile(hero);

            var shown = HeroRuntime.Database.Get(_shownId);
            _portrait.transform.parent.gameObject.SetActive(shown != null);
            _play.gameObject.SetActive(shown != null);
            if (shown == null)
            {
                UiKit.FlowLabel(_about, "NoHeroes", "No heroes found. Run Cards > Pipeline > Import All.", 20, UiKit.Warn);
                return;
            }

            _portrait.sprite = HeroPortraits.For(shown.HeroId, EquippedSkin(shown));
            bool mine = shown.HeroId == _controller.GetSelectedHero(0);
            UiKit.SetButton(_play, !mine, UiKit.Go);   // greyed out = already chosen
            UiKit.SetFitted(UiKit.LabelOf(_play), mine ? "Your hero" : $"Play as {shown.DisplayName}", PortraitSize - 30f);

            DrawAbout(shown);
            DrawDeck(shown);
            UiKit.FlowGap(_lower, 2f);
            DrawSkins(shown);
        }

        void AddHeroTile(HeroDefinition hero)
        {
            var tile = AddTile(_roster, $"Hero_{hero.HeroId}", hero.HeroId == _shownId, () => Look(hero));
            var frame = UiKit.Rect(tile, "Portrait", new Vector2(0.5f, 1f), new Vector2(0f, -12f),
                                   new Vector2(TilePortrait, TilePortrait));
            AddPortrait(frame, 0f).sprite = HeroPortraits.For(hero.HeroId, EquippedSkin(hero));

            AddTileLabel(tile, "Name", hero.DisplayName, 19, UiKit.Ink, TileW, 12f + TilePortrait + 6f, 26f);
            if (hero.HeroId == _controller.GetSelectedHero(0))
                AddTileLabel(tile, "Yours", "YOUR HERO", 13, UiKit.Good, TileW, 12f + TilePortrait + 32f, 20f);
        }

        void DrawAbout(HeroDefinition hero)
        {
            UiKit.FlowLabel(_about, "Name", hero.DisplayName, 40, UiKit.Ink, FontStyle.Bold);

            var chips = UiKit.FlowRow(_about, "Chips", 34f);
            var row = chips.gameObject.AddComponent<HorizontalLayoutGroup>();
            row.spacing = 8f;
            row.childControlWidth = row.childControlHeight = true;
            row.childForceExpandWidth = false;
            row.childForceExpandHeight = true;
            foreach (var archetype in hero.Archetypes.Where(a => a != Archetype.Colorless).Distinct())
                AddChip(chips, archetype.ToString(), ClassChip);
            foreach (string tag in hero.Tags) AddChip(chips, tag, TagChip);

            if (!string.IsNullOrWhiteSpace(hero.Summary))
                UiKit.FlowLabel(_about, "Summary", hero.Summary, 20, UiKit.Ink);
        }

        /// <summary>A word on a pill exactly as wide as the word needs.</summary>
        static void AddChip(Transform row, string text, Color color)
        {
            var chip = BoardView.AddRect(row, "Chip_" + text, Vector2.zero, Vector2.zero);
            UiKit.Rounded(chip, color, 17f);
            chip.gameObject.AddComponent<LayoutElement>().flexibleWidth = 0f;   // never stretched to fill the row
            var layout = chip.gameObject.AddComponent<HorizontalLayoutGroup>();
            layout.padding = new RectOffset(14, 14, 0, 0);
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = layout.childForceExpandHeight = true;
            var label = UiKit.FlowLabel(chip, "Text", text, 16, UiKit.Ink, FontStyle.Bold, TextAnchor.MiddleCenter);
            label.horizontalOverflow = HorizontalWrapMode.Overflow;   // one word or two, never a second line
        }

        void DrawDeck(HeroDefinition hero)
        {
            AddHeading("STARTER DECK");
            if (hero.BaseDeck.Count == 0)
            {
                UiKit.FlowLabel(_lower, "NoDeck", NoDeckText, 18, UiKit.InkDim);
                return;
            }

            var grid = AddGrid("Deck", new Vector2(CardW * ThumbScale, CardH * ThumbScale + CountH), ThumbGap, DeckColumns);
            foreach (var (cardId, quantity) in hero.BaseDeck)
            {
                var def = _db.Get(cardId);
                if (def == null)
                {
                    Debug.LogWarning($"HeroesView: {hero.HeroId}'s starter deck has '{cardId}', which is not a card.");
                    continue;
                }
                AddDeckCard(grid, hero, def, quantity);
            }
        }

        /// <summary>One card of the starter deck, in the art this hero would play it
        /// with. The count goes under the card, where it can't cover its numbers.</summary>
        void AddDeckCard(Transform grid, HeroDefinition hero, CardDefinition def, int quantity)
        {
            var slot = BoardView.AddRect(grid, "Card_" + def.CardId, Vector2.zero, Vector2.zero);
            var cell = UiKit.Rect(slot, "Cell", new Vector2(0.5f, 1f), Vector2.zero,
                                  new Vector2(CardW * ThumbScale, CardH * ThumbScale));
            cell.gameObject.AddComponent<Image>().color = Color.clear;   // invisible, but feels the pointer

            var art = _controller.Loadout.ArtFor(def.CardId, hero.HeroId, _skins);
            var card = CardFactory.Preview(def, art != null ? art.ArtId : null);
            var view = CardViewFactory.Spawn(card, cell, _db, _skins);
            if (view != null) PlaceCardView(view, ThumbScale);
            _preview.Attach(cell.gameObject, card, pinOnClick: true);

            if (quantity > 1)
                UiKit.Label(slot, "Count", $"x{quantity}", 16, UiKit.Ink, new Vector2(0.5f, 0f), Vector2.zero,
                            new Vector2(CardW * ThumbScale, CountH), TextAnchor.MiddleCenter, FontStyle.Bold);
        }

        void DrawSkins(HeroDefinition hero)
        {
            AddHeading("SKINS");
            int columns = Mathf.FloorToInt((DetailW - DetailPad * 2f + ThumbGap) / (SkinW + ThumbGap));
            var grid = AddGrid("Skins", new Vector2(SkinW, SkinH), ThumbGap, columns);
            AddSkinTile(grid, hero, null, NormalSkinName);
            foreach (var skin in hero.Skins) AddSkinTile(grid, hero, skin.SkinId, skin.Name);
        }

        /// <param name="skinId">Null = the hero's normal look.</param>
        void AddSkinTile(Transform grid, HeroDefinition hero, string skinId, string name)
        {
            bool equipped = EquippedSkin(hero) == skinId;
            var tile = AddTile(grid, $"Skin_{skinId ?? HeroSkin.BaseId}", equipped, () =>
            {
                _controller.Loadout.PickSkin(hero.HeroId, skinId);
                _controller.Loadout.Save();
                Redraw();
            });
            var frame = UiKit.Rect(tile, "Portrait", new Vector2(0.5f, 1f), new Vector2(0f, -10f),
                                   new Vector2(SkinPortrait, SkinPortrait));
            AddPortrait(frame, 0f).sprite = HeroPortraits.For(hero.HeroId, skinId);

            AddTileLabel(tile, "Name", name, 16, UiKit.Ink, SkinW, 10f + SkinPortrait + 4f, 22f);
            if (equipped) AddTileLabel(tile, "Equipped", "EQUIPPED", 13, UiKit.Good, SkinW, 10f + SkinPortrait + 26f, 18f);
        }

        /// <summary>The skin this hero is wearing, null for the normal look. A saved
        /// skin the hero no longer has counts as the normal look: that's what it
        /// shows as, and one tile should always say EQUIPPED.</summary>
        string EquippedSkin(HeroDefinition hero)
        {
            string skinId = _controller.Loadout.SkinOf(hero.HeroId);
            return hero.Skins.Any(s => s.SkinId == skinId) ? skinId : null;
        }

        // ------------------------------------------------------------------
        // Pieces
        // ------------------------------------------------------------------

        static RectTransform AddTile(Transform grid, string name, bool selected, System.Action onClick)
        {
            // The grid decides the size, so none is given here.
            var button = UiKit.Button(grid, name, "", selected ? SelectedColor : UiKit.Quiet, new Vector2(0.5f, 0.5f),
                                      Vector2.zero, Vector2.zero, onClick, 16, 14f);
            return (RectTransform)button.transform;
        }

        static void AddTileLabel(RectTransform tile, string name, string text, int size, Color color,
                                 float tileWidth, float top, float height)
        {
            float width = tileWidth - 16f;
            var label = UiKit.Label(tile, name, "", size, color, new Vector2(0.5f, 1f), new Vector2(0f, -top),
                                    new Vector2(width, height), TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.SetFitted(label, text, width);
        }

        static Image AddPortrait(RectTransform frame, float border)
        {
            if (border > 0f) UiKit.Rounded(frame, UiKit.Quiet, 12f);
            var image = UiKit.Fill(frame, "Picture", border).gameObject.AddComponent<Image>();
            image.preserveAspect = true;
            image.raycastTarget = false;
            return image;
        }

        void AddHeading(string text) =>
            UiKit.Label(UiKit.FlowRow(_lower, "Heading", 26f), text, 17, UiKit.InkDim, TextAnchor.MiddleLeft, FontStyle.Bold);

        /// <summary>A grid inside the lower scroll area, as tall as its rows need.</summary>
        RectTransform AddGrid(string name, Vector2 cell, float gap, int columns)
        {
            var rect = BoardView.AddRect(_lower, name, Vector2.zero, Vector2.zero);
            var grid = rect.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = cell;
            grid.spacing = new Vector2(gap, gap);
            grid.childAlignment = TextAnchor.UpperLeft;
            FixColumns(grid, columns);
            return rect;
        }

        static void FixColumns(GridLayoutGroup grid, int columns)
        {
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = columns;
        }

        /// <summary>Centres a card in its cell. Cards are always 240x336 inside, so a
        /// small one is the whole thing scaled down.</summary>
        static void PlaceCardView(CardView view, float scale)
        {
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);
            foreach (var graphic in view.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;   // hovering and clicking belong to the cell
        }
    }
}
