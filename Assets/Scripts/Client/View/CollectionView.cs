using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.Server;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The Collection: every card in the game in one scrolling grid, narrowed down by
    /// the filters above it. Each card wears what you equipped for the hero you're
    /// filtering by. Clicking one opens its detail (CardArtPanel), where arts are
    /// equipped; hovering explains it and a right click keeps that open, as elsewhere.
    ///
    /// What matches is CollectionFilter's business. The cells are made once and only
    /// switched on and off, so typing in the search box stays quick.
    /// </summary>
    public class CollectionView
    {
        // ------------------------------------------------------ easily changeable
        const float CardW = 240f, CardH = 336f;     // a card's own size (CardViewPrefabBuilder)
        const float CardScale = 0.92f;              // 7 to a row, and still readable
        const float CellPad = 5f;                   // the glow around a hovered card
        const float TagStripH = 24f;                // under the card, so the tag never covers one
        const float CellGap = 12f;                  // 7 x 230.8 + 6 x 12 = 1688 of the 1840 there is
        const float SideMargin = 40f, BottomMargin = 24f;
        const float BarY = 112f, BarH = 48f, BarGap = 12f;
        const float GridTop = 180f;
        static readonly Color HoverColor = new Color(1f, 0.85f, 0.4f, 0.9f);
        static readonly Color TokenColor = new Color(0.30f, 0.27f, 0.16f, 1f);

        /// <summary>One card of the grid.</summary>
        class Cell
        {
            public CardDefinition Def;
            public GameObject Root;
            public CardView View;
            public string ArtId;                    // what View shows
            public List<string> SkinNames;          // so the search finds "Rend"
        }

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;

        GameObject _canvas;
        ScrollRect _scroll;
        RectTransform _grid;
        Text _count, _nothing;
        InputField _search;
        UiDropdown _hero, _class, _kind, _cost, _rarity, _ability, _tag;
        CardArtPanel _detail;
        readonly CardPreviewLayer _preview = new CardPreviewLayer();

        readonly CollectionFilter _filter = new CollectionFilter();
        readonly List<Cell> _cells = new List<Cell>();
        bool _filled;

        // ------------------------------------------------------------------
        // Building
        // ------------------------------------------------------------------

        public void Build(GameController controller, CardDatabase db, CardSkinLibrary skins)
        {
            _controller = controller;
            _db = db;
            _skins = skins;

            _canvas = UiKit.NewCanvas("CollectionCanvas", 60);
            var root = _canvas.transform;
            UiKit.MenuBackground(root);
            UiKit.ScreenTitle(root, "COLLECTION");
            UiKit.BackButton(root, () => _controller.OnBackToMainMenuClicked());
            _count = UiKit.Label(root, "Count", "", 20, UiKit.InkDim, new Vector2(1f, 1f), new Vector2(-SideMargin, -40f),
                                 new Vector2(400f, 46f), TextAnchor.MiddleRight);

            BuildFilterBar(root);

            var area = UiKit.Fill(root, "Grid");
            area.offsetMin = new Vector2(SideMargin, BottomMargin);
            area.offsetMax = new Vector2(-SideMargin, -GridTop);
            _scroll = UiKit.Scroll(area, "Cards", out _grid, CellGap,
                                   new Vector2(CardW * CardScale + 2f * CellPad, CardH * CardScale + 2f * CellPad + TagStripH));
            // A panel kept open is drawn where its card was, which scrolling moves.
            _scroll.onValueChanged.AddListener(_ => CloseReading());
            _nothing = UiKit.Label(area, "Nothing", "No cards match.", 24, UiKit.InkDim, new Vector2(0.5f, 0.5f),
                                   Vector2.zero, new Vector2(600f, 40f), TextAnchor.MiddleCenter);

            _detail = new CardArtPanel();
            _detail.Build(root, _controller, _db, _skins, _preview, onEquipped: RefreshArts);
            _preview.Build(root, _db, _skins);      // last: it draws over the grid and the detail

            _canvas.SetActive(false);
        }

        void BuildFilterBar(Transform root)
        {
            var bar = UiKit.Rect(root, "Filters", new Vector2(0.5f, 1f), new Vector2(0f, -BarY), new Vector2(1840f, BarH));
            var left = new Vector2(0f, 0.5f);
            float x = 0f;
            Vector2 At(float width)
            {
                var at = new Vector2(x, 0f);
                x += width + BarGap;
                return at;
            }
            Vector2 Size(float width) => new Vector2(width, BarH);

            // The widths and the 8 gaps add up to the bar's 1840.
            _search = UiKit.Input(bar, "Search", "Search cards...", left, At(354f), Size(354f), 18);
            UiKit.Rounded((RectTransform)_search.transform, UiKit.PanelRaised, 10f, raycast: true);   // the table shows through the usual field
            _search.onValueChanged.AddListener(text => { _filter.Search = text; Apply(); });

            _hero = UiDropdown.Create(bar, "Hero", "Any hero", left, At(210f), Size(210f),
                value => { _filter.HeroId = string.IsNullOrEmpty(value) ? null : value; Apply(); });
            _class = UiDropdown.CreateMulti(bar, "Class", "Any class", left, At(190f), Size(190f),
                values => Set(_filter.Classes, values, Parse<Archetype>));
            _kind = UiDropdown.Create(bar, "Type", "Any type", left, At(140f), Size(140f),
                value => { _filter.Kind = Parse<CardKind>(value); Apply(); });
            _cost = UiDropdown.CreateMulti(bar, "Cost", "Any cost", left, At(150f), Size(150f),
                values => Set(_filter.Costs, values, int.Parse));
            _rarity = UiDropdown.CreateMulti(bar, "Rarity", "Any rarity", left, At(170f), Size(170f),
                values => Set(_filter.Rarities, values, Parse<Rarity>));
            _ability = UiDropdown.CreateMulti(bar, "Ability", "Any ability", left, At(240f), Size(240f),
                values => Set(_filter.AbilityIds, values, v => v), searchable: true);
            _tag = UiDropdown.CreateMulti(bar, "Tag", "Any tag", left, At(190f), Size(190f),
                values => Set(_filter.Tags, values, v => v));
            UiKit.Button(bar, "Clear", "Clear", UiKit.Quiet, left, At(100f), Size(100f), ClearFilters, 18, 10f);
        }

        static T Parse<T>(string value) where T : struct => (T)Enum.Parse(typeof(T), value);

        void Set<T>(List<T> filter, IReadOnlyList<string> values, Func<string, T> read)
        {
            filter.Clear();
            filter.AddRange(values.Select(read));
            Apply();
        }

        // ------------------------------------------------------------------
        // Showing
        // ------------------------------------------------------------------

        public void Show()
        {
            _canvas.SetActive(true);
            // Not in Build: 70-odd cards would make starting the game slower.
            if (!_filled) Fill();
            RefreshArts();
        }

        public void Hide()
        {
            _detail.Close();
            CloseReading();
            _canvas.SetActive(false);
        }

        void CloseReading()
        {
            _preview.Hide();
            _preview.Unpin();
        }

        void Fill()
        {
            _filled = true;
            var cards = _db.All.Where(CollectionFilter.IsListed)
                .OrderBy(def => def.EnergyCost)
                .ThenBy(def => def.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var def in cards) _cells.Add(MakeCell(def));
            FillFilterOptions(cards);
            Apply();
        }

        /// <summary>Only what some card here really has: a choice that can't find
        /// anything is just a dead end.</summary>
        void FillFilterOptions(List<CardDefinition> cards)
        {
            UiDropdown.Option Any(string label, string value = "") => new UiDropdown.Option(value, label);

            _hero.SetOptions(new[] { Any("Any hero") }.Concat(HeroRuntime.Database.All
                .Where(hero => cards.Any(def => CollectionFilter.CanBeOffered(def, hero.HeroId)))
                .Select(hero => new UiDropdown.Option(hero.HeroId, hero.DisplayName))));

            _class.SetOptions(cards.SelectMany(CollectionFilter.ClassesOf).Distinct()
                .OrderBy(c => c == Archetype.Colorless ? int.MaxValue : (int)c)
                .Select(c => new UiDropdown.Option(c.ToString(), c == Archetype.Colorless ? "No class" : c.ToString())));

            var kinds = new List<UiDropdown.Option> { Any("Any type", CardKind.Any.ToString()) };
            if (cards.Any(def => def is GuyCardDefinition)) kinds.Add(new UiDropdown.Option(CardKind.Guy.ToString(), "Guys"));
            if (cards.Any(def => def is SpellCardDefinition)) kinds.Add(new UiDropdown.Option(CardKind.Spell.ToString(), "Spells"));
            _kind.SetOptions(kinds);

            _cost.SetOptions(cards.Select(def => CollectionFilter.CostBucket(def.EnergyCost)).Distinct().OrderBy(c => c)
                .Select(c => new UiDropdown.Option(c.ToString(), c == CollectionFilter.TopCost ? $"{c}+" : c.ToString())));

            _rarity.SetOptions(cards.Select(def => def.Rarity).Distinct().OrderBy(r => r)
                .Select(r => new UiDropdown.Option(r.ToString(), r.ToString())));

            _ability.SetOptions(cards.SelectMany(CollectionFilter.AbilitiesOf).Distinct()
                .Select(id => new UiDropdown.Option(id, CollectionFilter.AbilityName(id)))
                .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase));

            _tag.SetOptions(cards.SelectMany(CollectionFilter.TagsOf).Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct()
                .Select(tag => new UiDropdown.Option(tag, CardArtPanel.Pretty(tag)))
                .OrderBy(o => o.Label, StringComparer.OrdinalIgnoreCase));
        }

        void ClearFilters()
        {
            _filter.Clear();
            _search.SetTextWithoutNotify("");
            foreach (var dropdown in new[] { _hero, _class, _kind, _cost, _rarity, _ability, _tag }) dropdown.SetSelected(null);
            Apply();
        }

        /// <summary>Shows the cards the filters let through, from the top.</summary>
        void Apply()
        {
            int shown = 0;
            foreach (var cell in _cells)
            {
                bool on = _filter.Matches(cell.Def, cell.SkinNames);
                cell.Root.SetActive(on);
                if (on) shown++;
            }
            _count.text = _filter.IsEmpty ? $"{_cells.Count} cards" : $"{shown} of {_cells.Count} cards";
            _nothing.gameObject.SetActive(shown == 0);
            RefreshArts();

            CloseReading();
            _scroll.StopMovement();
            _grid.anchoredPosition = new Vector2(_grid.anchoredPosition.x, 0f);
        }

        /// <summary>Redraws the cards whose art changed: something was equipped, or
        /// another hero is being filtered by. Hidden ones wait until they're shown.</summary>
        void RefreshArts()
        {
            foreach (var cell in _cells)
            {
                if (!cell.Root.activeSelf) continue;
                var art = _controller.Loadout.ArtFor(cell.Def.CardId, _filter.HeroId, _skins);
                string artId = art != null ? art.ArtId : null;
                if (cell.View != null && cell.ArtId == artId) continue;
                if (cell.View != null)
                {
                    cell.View.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(cell.View.gameObject);
                }

                var card = CardFactory.Preview(cell.Def, artId);
                cell.ArtId = artId;
                cell.View = CardArtPanel.SpawnCard(card, cell.Root.transform, _db, _skins, CardScale, CellPad);
                // The card is big enough to read here, so only the text opens beside it.
                _preview.Attach(cell.Root, card, pinOnClick: false, textOnly: true);
            }
        }

        // ------------------------------------------------------------------
        // One cell
        // ------------------------------------------------------------------

        Cell MakeCell(CardDefinition def)
        {
            var rect = BoardView.AddRect(_grid, def.CardId, new Vector2(0f, 1f), new Vector2(0f, 1f));
            var catcher = rect.gameObject.AddComponent<Image>();
            catcher.color = Color.clear;            // the whole cell takes the click

            var glowRect = UiKit.Fill(rect, "Glow");
            glowRect.offsetMin = new Vector2(0f, TagStripH);
            var glow = UiKit.Rounded(glowRect, HoverColor, 10f);

            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = glow;
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            var colors = button.colors;
            colors.normalColor = colors.selectedColor = new Color(1f, 1f, 1f, 0f);
            colors.highlightedColor = Color.white;
            colors.pressedColor = new Color(0.8f, 0.8f, 0.8f, 1f);
            colors.fadeDuration = 0.08f;
            button.colors = colors;
            // Left opens it, right explains it: Button and CardHoverTarget each
            // ignore the other's button, and neither fires at the end of a drag.
            button.onClick.AddListener(() =>
            {
                CloseReading();
                _detail.Open(def, _filter.HeroId);
            });

            if (def.IsToken)
            {
                var chip = UiKit.Rect(rect, "Token", new Vector2(0.5f, 0f), new Vector2(0f, 1f), new Vector2(76f, TagStripH - 3f));
                UiKit.Rounded(chip, TokenColor, 8f);
                UiKit.Label(chip, "TOKEN", 13, UiKit.Warn, TextAnchor.MiddleCenter, FontStyle.Bold);
            }

            return new Cell
            {
                Def = def,
                Root = rect.gameObject,
                SkinNames = _skins.ArtsFor(def.CardId)
                    .Where(art => art != null && !string.IsNullOrWhiteSpace(art.DisplayName))
                    .Select(art => art.DisplayName).ToList(),
            };
        }
    }
}
