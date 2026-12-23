using System;
using System.Collections.Generic;
using System.Linq;
using Game.Cards;
using Game.Core.Heroes;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// One card up close, over the Collection: a large copy as you'd see it in a
    /// match, what it does, and every art it has. Clicking an art equips it at once,
    /// for all heroes or for the one chosen under "Set for".
    ///
    /// A hero's own version of a card (Rend for the Berserker) is what that hero
    /// shows while nothing is picked, so its tile takes the pick away instead of
    /// making one. CosmeticLoadout explains the whole order.
    /// </summary>
    public class CardArtPanel
    {
        // ------------------------------------------------------ easily changeable
        const float CardW = 240f, CardH = 336f;     // a card's own size (CardViewPrefabBuilder)
        const float PanelW = 1560f, PanelH = 840f;
        const float Pad = 56f;
        const float BigScale = 1.75f;               // 420 x 588
        const float ColumnGap = 48f;
        const float ColumnW = PanelW - 2f * Pad - CardW * BigScale - ColumnGap;   // 980
        const float CloseW = 120f;
        const float TileScale = 0.6f;               // 144 x 202
        const float TileW = 180f, TileH = 262f, TileGap = 16f;   // 5 to a row = 964
        const float MinArtsH = 280f;                // long rules shrink the arts to this, never overlap them
        static readonly Color Backdrop = new Color(0.03f, 0.035f, 0.05f, 0.94f);
        static readonly Color PanelColor = new Color(0.07f, 0.08f, 0.115f, 1f);   // solid: small text over other cards
        static readonly Color TileColor = new Color(0.13f, 0.145f, 0.19f, 1f);
        static readonly Color TileOnColor = new Color(0.16f, 0.30f, 0.52f, 1f);

        GameController _controller;
        CardDatabase _db;
        CardSkinLibrary _skins;
        CardPreviewLayer _preview;
        Action _onEquipped;

        Transform _canvas;
        RectTransform _root, _big, _tiles, _setForRow;
        Text _name, _type, _rules, _note, _hint;
        UiDropdown _setFor;
        ScrollRect _scroll;

        CardDefinition _def;
        string _heroId;             // who the picks are for; null = all heroes
        bool _pressClosedSomething; // the press under way only closed a list or a pinned card

        // ------------------------------------------------------------------
        // Building
        // ------------------------------------------------------------------

        public void Build(Transform canvas, GameController controller, CardDatabase db, CardSkinLibrary skins,
                          CardPreviewLayer preview, Action onEquipped)
        {
            _canvas = canvas;
            _controller = controller;
            _db = db;
            _skins = skins;
            _preview = preview;
            _onEquipped = onEquipped;

            _root = UiKit.Fill(canvas, "CardDetail");
            var backdrop = _root.gameObject.AddComponent<Image>();
            backdrop.color = Backdrop;
            var outside = _root.gameObject.AddComponent<Button>();
            outside.transition = Selectable.Transition.None;
            outside.navigation = new Navigation { mode = Navigation.Mode.None };
            outside.onClick.AddListener(() => { if (!_pressClosedSomething) Close(); });
            _root.gameObject.AddComponent<PointerPressRelay>().Pressed = OnPressed;

            var panel = UiKit.Rect(_root, "Panel", new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(PanelW, PanelH));
            UiKit.Rounded(panel, PanelColor, 20f, raycast: true);
            // A click on the panel would otherwise climb up to the backdrop's button.
            var inside = panel.gameObject.AddComponent<Button>();
            inside.transition = Selectable.Transition.None;
            inside.navigation = new Navigation { mode = Navigation.Mode.None };

            _big = UiKit.Rect(panel, "BigCard", new Vector2(0f, 1f), new Vector2(Pad, -Pad),
                              new Vector2(CardW, CardH) * BigScale);
            _big.gameObject.AddComponent<Image>().color = Color.clear;   // takes the click for the whole card
            _hint = UiKit.Label(panel, "Hint", "Click the card to look up its abilities.", 15, UiKit.InkDim, new Vector2(0f, 1f),
                        new Vector2(Pad, -(Pad + CardH * BigScale + 14f)), new Vector2(CardW * BigScale, 24f),
                        TextAnchor.MiddleCenter);

            var column = UiKit.Rect(panel, "Column", new Vector2(1f, 1f), new Vector2(-Pad, -Pad),
                                    new Vector2(ColumnW, PanelH - 2f * Pad));
            var layout = column.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.spacing = 12f;
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            _name = UiKit.Label(UiKit.FlowRow(column, "Name", 46f), "", 34, UiKit.Ink, TextAnchor.MiddleLeft, FontStyle.Bold);
            _name.supportRichText = false;
            _type = UiKit.FlowLabel(column, "Type", "", 18, UiKit.InkDim);
            _rules = UiKit.FlowLabel(column, "Rules", "", 18, UiKit.Ink);

            _setForRow = UiKit.FlowRow(column, "SetFor", 46f);
            UiKit.Label(_setForRow, "Label", "Set for:", 20, UiKit.Ink, new Vector2(0f, 0.5f), Vector2.zero,
                        new Vector2(84f, 46f), TextAnchor.MiddleLeft, FontStyle.Bold);
            _setFor = UiDropdown.Create(_setForRow, "Hero", "All heroes", new Vector2(0f, 0.5f), new Vector2(92f, 0f),
                                        new Vector2(320f, 46f), value => SetFor(string.IsNullOrEmpty(value) ? null : value));
            _note = UiKit.FlowLabel(column, "Note", "", 17, UiKit.InkDim);

            var arts = UiKit.FlowRow(column, "Arts", MinArtsH);
            arts.GetComponent<LayoutElement>().flexibleHeight = 1f;
            _scroll = UiKit.Scroll(arts, "Tiles", out _tiles, TileGap, new Vector2(TileW, TileH));
            _tiles.GetComponent<GridLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
            _scroll.onValueChanged.AddListener(_ => CloseReading());

            UiKit.Button(panel, "Close", "Close", UiKit.Quiet, new Vector2(1f, 1f), new Vector2(-Pad, -Pad),
                         new Vector2(CloseW, 46f), Close, 18);

            _root.gameObject.SetActive(false);
        }

        // ------------------------------------------------------------------
        // Opening and closing
        // ------------------------------------------------------------------

        /// <param name="heroId">Who "Set for" starts on (null = all heroes).</param>
        public void Open(CardDefinition def, string heroId)
        {
            _def = def;
            _pressClosedSomething = false;
            _root.gameObject.SetActive(true);

            var options = new List<UiDropdown.Option> { new UiDropdown.Option("", "All heroes") };
            foreach (var hero in HeroRuntime.Database.All)
            {
                bool own = OwnVersion(hero.HeroId) != null;
                if (own || CollectionFilter.CanBeOffered(def, hero.HeroId))
                    options.Add(new UiDropdown.Option(hero.HeroId, hero.DisplayName, own ? "own version" : null));
            }
            _setFor.SetOptions(options);
            _heroId = options.Any(o => o.Value == heroId) ? heroId : null;
            _setFor.SetSelected(_heroId ?? "");

            Redraw();
            _tiles.anchoredPosition = new Vector2(_tiles.anchoredPosition.x, 0f);
        }

        public void Close()
        {
            CloseReading();
            _root.gameObject.SetActive(false);
        }

        void CloseReading()
        {
            _preview.Hide();
            _preview.Unpin();
        }

        /// <summary>
        /// Notes what a press is about to do, before its click arrives: closing an
        /// open list or a pinned card shouldn't take the whole detail with it. Those
        /// may have closed already this frame, but what they drew is only really gone
        /// at the end of it, so this holds whichever of us runs first.
        /// </summary>
        void OnPressed(Vector2 screenPoint)
        {
            var pinned = _canvas.Find(CardPreviewLayer.PinLayerName);
            _pressClosedSomething = _canvas.Find(UiDropdown.ListName) != null || (pinned != null && pinned.childCount > 0);
        }

        // ------------------------------------------------------------------
        // Equipping
        // ------------------------------------------------------------------

        void SetFor(string heroId)
        {
            _heroId = heroId;
            Redraw();
        }

        /// <summary>Equips an art for whoever "Set for" says; null takes the pick away.</summary>
        void Equip(string artId)
        {
            _controller.Loadout.PickArt(_def.CardId, _heroId, artId);
            _controller.Loadout.Save();
            Redraw();
            _onEquipped?.Invoke();
        }

        CardArt OwnVersion(string heroId) =>
            string.IsNullOrEmpty(heroId) ? null
            : _skins.ArtsFor(_def.CardId).FirstOrDefault(art => art != null && art.HeroId == heroId);

        static string HeroName(string heroId) =>
            HeroRuntime.Database.TryGet(heroId, out var hero) ? hero.DisplayName : Pretty(heroId);

        // ------------------------------------------------------------------
        // Drawing
        // ------------------------------------------------------------------

        void Redraw()
        {
            CloseReading();
            var worn = _controller.Loadout.ArtFor(_def.CardId, _heroId, _skins);
            DrawCard(worn);
            DrawArts(worn);
        }

        void DrawCard(CardArt worn)
        {
            var card = CardFactory.Preview(_def, worn != null ? worn.ArtId : null);
            UiKit.Clear(_big);
            SpawnCard(card, _big, _db, _skins, BigScale);
            _preview.Attach(_big.gameObject, card, pinOnClick: true, textOnly: true);
            // Its text is already written beside it. Opening the same panel on hover
            // would only cover the arts, so here it takes a click.
            _big.GetComponent<CardHoverTarget>().HoverEnter = null;
            _hint.gameObject.SetActive(_preview.HasAbilities(card, _def));

            var skin = _skins.Resolve(_def, card);
            UiKit.SetFitted(_name, skin.NameFor(_def), ColumnW - CloseW - 20f);

            var classes = CardView.ClassesOf(_def);
            string type = $"<color=#{CardPalette.RarityHex(_def.Rarity)}>{_def.Rarity}</color>"
                          + (_def is SpellCardDefinition ? "  ·  Spell" : "  ·  Guy")
                          + "  ·  " + (classes.Count > 0 ? string.Join(" / ", classes) : "No class");
            if (_def.IsToken) type += "  ·  Token (only made by other cards)";
            if (skin.Renames(_def)) type += $"  ·  Original card: {_def.DisplayName}";
            _type.text = type;

            string rules = CardText.Face(_def, card, skin);
            _rules.gameObject.SetActive(rules != null);
            _rules.text = rules ?? "";
        }

        void DrawArts(CardArt worn)
        {
            UiKit.Clear(_tiles);
            // The normal art first, heroes' own versions last.
            var arts = _skins.ArtsFor(_def.CardId).Where(art => art != null)
                .OrderBy(art => art.ArtId == CardArt.BaseId ? 0 : string.IsNullOrEmpty(art.HeroId) ? 1 : 2)
                .ThenBy(art => ArtName(art), StringComparer.OrdinalIgnoreCase).ToList();

            // Nothing to choose between, so don't ask who it's for.
            bool choice = arts.Count > 1 || arts.Any(art => !string.IsNullOrEmpty(art.HeroId));
            _setForRow.gameObject.SetActive(choice);

            var own = OwnVersion(_heroId);
            var picked = arts.FirstOrDefault(art => _heroId != null && CardSkinLibrary.CanWear(art, _heroId)
                                                    && art.ArtId == _controller.Loadout.PickedArt(_def.CardId, _heroId));
            _note.text = !choice ? (arts.Count == 1 ? "This card has only one art." : "This card has no art yet.")
                : _heroId == null ? "Used by every hero, unless you pick another art for one of them."
                : own != null && worn == own
                    ? $"{HeroName(_heroId)} has their own version of this card, and uses it until you pick another art."
                : picked != null ? $"Picked for {HeroName(_heroId)} only."
                : $"Same as all heroes. Pick an art to change it for {HeroName(_heroId)} only.";

            // With an own version, no pick means that version and not the art for all
            // heroes, so this tile would be a lie there: the version's own tile resets.
            if (picked != null && own == null)
            {
                var forAll = _controller.Loadout.ArtFor(_def.CardId, null, _skins);
                AddTile(forAll, "Same as all heroes", "", false, () => Equip(null));
            }

            foreach (var art in arts)
            {
                if (_heroId != null && !CardSkinLibrary.CanWear(art, _heroId)) continue;
                bool others = _heroId == null && !string.IsNullOrEmpty(art.HeroId);
                bool on = art == worn;
                string status = on ? "EQUIPPED" : others ? $"{HeroName(art.HeroId)} only" : art == own ? "Own version" : "";
                Action click;
                if (others) click = () => { _setFor.SetSelected(art.HeroId); SetFor(art.HeroId); };
                else if (art == own) click = () => Equip(null);
                else click = () => Equip(art.ArtId);
                AddTile(art, ArtName(art), status, on, click);
            }
        }

        void AddTile(CardArt art, string name, string status, bool on, Action onClick)
        {
            var button = UiKit.Button(_tiles, "Art", "", on ? TileOnColor : TileColor, new Vector2(0f, 1f), Vector2.zero,
                                      new Vector2(TileW, TileH), onClick, 16, 12f);
            button.navigation = new Navigation { mode = Navigation.Mode.None };

            var card = CardFactory.Preview(_def, art != null ? art.ArtId : null);
            SpawnCard(card, button.transform, _db, _skins, TileScale, 10f);

            // Card 10..212, then two lines: 214..236 and 236..258 of the tile's 262.
            var label = UiKit.Label(button.transform, "Name", "", 16, UiKit.Ink, new Vector2(0.5f, 1f), new Vector2(0f, -214f),
                                    new Vector2(TileW - 12f, 22f), TextAnchor.MiddleCenter, FontStyle.Bold);
            UiKit.SetFitted(label, name, TileW - 12f);
            var state = UiKit.Label(button.transform, "Status", "", 14, on ? UiKit.Good : UiKit.InkDim, new Vector2(0.5f, 1f),
                                    new Vector2(0f, -236f), new Vector2(TileW - 12f, 22f), TextAnchor.MiddleCenter,
                                    on ? FontStyle.Bold : FontStyle.Normal);
            UiKit.SetFitted(state, status, TileW - 12f);

            _preview.Attach(button.gameObject, card);   // hover shows it large; a right click pins it
        }

        static string ArtName(CardArt art) =>
            !string.IsNullOrWhiteSpace(art.DisplayName) ? art.DisplayName
            : art.ArtId == CardArt.BaseId ? "Normal"
            : !string.IsNullOrEmpty(art.HeroId) ? HeroName(art.HeroId)
            : Pretty(art.ArtId);

        /// <summary>An id as a player would write it: "blue_moon" -> "Blue moon".</summary>
        public static string Pretty(string id)
        {
            string words = (id ?? "").Replace('_', ' ').Trim();
            return words.Length == 0 ? words : char.ToUpperInvariant(words[0]) + words.Substring(1);
        }

        /// <summary>Draws a card at its own size and scales the whole of it, centred
        /// at the top of its parent. It never takes the pointer: what it sits in does.</summary>
        public static CardView SpawnCard(CardInstance card, Transform parent, CardDatabase db, CardSkinLibrary skins,
                                         float scale, float top = 0f)
        {
            var view = CardViewFactory.Spawn(card, parent, db, skins);
            if (view == null) return null;
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = new Vector2(0f, -top);
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);
            foreach (var graphic in view.GetComponentsInChildren<Graphic>(true)) graphic.raycastTarget = false;
            return view;
        }
    }
}
