using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// Reading a card. HOVER any card and an enlarged copy floats over it with its
    /// stats, text and keywords beside it — so a card whose art leaves the text off
    /// can still be read. CLICK it and the same picture stays put: each keyword
    /// becomes a button, and what the keyword does is written out only once it's
    /// pressed. (An ability that isn't a keyword is already a sentence in the text.)
    /// The board underneath stays visible and usable. Clicking the card again, or
    /// anywhere else, closes it.
    ///
    /// Build() it near-last under a screen's canvas so it draws above that
    /// screen's content, then Attach() it to each card cell. Shared by the board,
    /// the hand, the shop and the draft, so reading works identically everywhere.
    ///
    /// The enlarged card is spawned through the normal CardViewFactory, so it
    /// always shows exactly what the small cell shows, just bigger.
    /// </summary>
    public class CardPreviewLayer
    {
        const float CardW = 240f, CardH = 336f;

        // ------------------------------------------------------ easily changeable
        // Copy + text + explanation, side by side, have to fit in HALF the screen
        // from a card in the middle: 156 + 340 + 310 + the gaps = 830 of 960.
        const float TextW = 340f;
        const float DetailW = 310f;
        const float Gap = 12f;
        const float Margin = 12f;            // never closer than this to the screen's edge
        const float CreatedCardScale = 0.9f; // the card an ability creates, in its explanation

        static readonly Color ReticleColor = new Color(1f, 0.85f, 0.4f, 0.95f);
        // Solid: colours blend in linear space here, so even 3% see-through lets a
        // white card behind the panel show up as grey smudges under small text.
        static readonly Color PanelColor = new Color(0.07f, 0.08f, 0.12f, 1f);
        static readonly Color DetailColor = new Color(0.10f, 0.11f, 0.17f, 1f);
        static readonly Color RowColor = new Color(1f, 1f, 1f, 0.07f);
        static readonly Color RowOpenColor = new Color(0.95f, 0.76f, 0.31f, 0.22f);
        const string DimHex = "A0A8B8";
        const string KeywordHex = CardText.KeywordHex;

        RectTransform _canvasRect;
        CardDatabase _db;
        CardSkinLibrary _skins;
        float _scale;
        bool _suppressed;

        // The reticle frames the small card you're actually pointing at, while
        // the enlarged copy floats above it — together they answer "which one
        // am I on" and "what does it say" at the same time.
        GameObject _reticle;
        RectTransform _reticleRect;

        RectTransform _hoverLayer;
        /// <summary>The layer a pinned card sits in, by name under its canvas; empty when nothing is pinned.</summary>
        public const string PinLayerName = "PinnedCard";
        RectTransform _pinLayer;      // under the hover layer: other cards stay readable while one is pinned
        Pin _pin;                     // null = nothing pinned

        /// <summary>The card being read. Survives redraws on purpose, so an
        /// opponent's move doesn't yank it away mid-sentence; Attach() hands it the
        /// card's current numbers as the board is rebuilt.</summary>
        class Pin
        {
            public CardInstance Card;
            public Rect Cell;         // where the small card was, on the canvas
            public bool InPlay;
            public bool TextOnly;
            public int OpenRow = -1;  // which ability is explained (-1 = none)
        }

        /// <summary>One thing the card does: its name, which is all the row says, and
        /// the explanation a click opens (plus, optionally, the card it creates).</summary>
        class EffectRow
        {
            public string Label;
            public string Detail;
            public CardDefinition CreatesCard;
        }

        // ------------------------------------------------------------------
        // Build and attach
        // ------------------------------------------------------------------

        public void Build(Transform canvas, CardDatabase db, CardSkinLibrary skins, float scale = 1.3f)
        {
            _canvasRect = (RectTransform)canvas;
            _db = db;
            _skins = skins;
            _scale = scale;

            BuildReticle(canvas);
            _pinLayer = BuildLayer(canvas, PinLayerName);
            _pinLayer.gameObject.AddComponent<PointerPressRelay>().Pressed = OnPressed;
            _hoverLayer = BuildLayer(canvas, "HoverPreview");
        }

        static RectTransform BuildLayer(Transform canvas, string name)
        {
            var rect = (RectTransform)new GameObject(name, typeof(RectTransform)).transform;
            rect.SetParent(canvas, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            rect.gameObject.SetActive(false);
            return rect;
        }

        /// <summary>
        /// Makes hovering this cell preview <paramref name="card"/>. Reuses an
        /// existing hover component, so calling it every redraw just refreshes
        /// which card a persistent cell (a board slot) points at. Pass a null
        /// card for an empty cell — hovering it then previews nothing.
        /// </summary>
        /// <param name="pinOnClick">A click pins the card. Leave it off for cells
        /// whose click already means something (choosing a pack card): there, a
        /// RIGHT click pins it instead, so abilities can be looked up everywhere.</param>
        /// <param name="inPlay">The card is on the board (see CardViewFactory).</param>
        /// <param name="textOnly">The cell is already big enough to read, so show
        /// only the text beside it, not another copy of the card.</param>
        public void Attach(GameObject cell, CardInstance card, bool pinOnClick = false,
                           bool inPlay = false, bool textOnly = false)
        {
            if (cell == null || _hoverLayer == null) return;

            var hover = cell.GetComponent<CardHoverTarget>();
            if (hover == null) hover = cell.AddComponent<CardHoverTarget>();

            hover.Card = card;
            hover.HoverEnter = (c, rect) => Show(c, rect, pinOnClick, inPlay, textOnly);
            hover.HoverExit = Hide;
            hover.Click = (c, rect) => TogglePin(c, rect, inPlay, textOnly);
            hover.LeftClickTaken = !pinOnClick;

            // The pinned card is still around: keep what's on screen true to it.
            // (Matched by id: online, the whole state is replaced every update.)
            if (_pin != null && card != null && card.InstanceId == _pin.Card.InstanceId)
            {
                _pin.Card = card;
                _pin.InPlay = inPlay;
                DrawPin();
            }
        }

        /// <summary>Turns previewing off entirely — used while a card is mid-drag,
        /// where a giant card under the cursor is only ever in the way.</summary>
        public void SetSuppressed(bool suppressed)
        {
            _suppressed = suppressed;
            if (!suppressed) return;
            Hide();
            Unpin();
        }

        // ------------------------------------------------------------------
        // Hover
        // ------------------------------------------------------------------

        void Show(CardInstance card, RectTransform cell, bool pinOnClick, bool inPlay, bool textOnly)
        {
            if (_hoverLayer == null || _suppressed) return;
            Hide();
            if (card == null) return;
            if (_pin != null && _pin.Card.InstanceId == card.InstanceId) return;   // already on screen

            Rect at = CellRect(cell);
            if (!textOnly) PlaceReticle(at);
            Draw(_hoverLayer, card, at, inPlay, textOnly, null, pinOnClick ? "Click" : "Right-click");

            // The preview must never eat the pointer: hovering it would fire
            // OnPointerExit on the cell keeping it open, and flicker forever.
            foreach (var graphic in _hoverLayer.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;
        }

        public void Hide()
        {
            if (_reticle != null) _reticle.SetActive(false);
            CloseLayer(_hoverLayer);
        }

        // ------------------------------------------------------------------
        // Pin
        // ------------------------------------------------------------------

        void TogglePin(CardInstance card, RectTransform cell, bool inPlay, bool textOnly)
        {
            if (card == null || _suppressed) return;
            bool same = _pin != null && _pin.Card.InstanceId == card.InstanceId;
            Hide();
            Unpin();
            if (same) return;
            _pin = new Pin { Card = card, Cell = CellRect(cell), InPlay = inPlay, TextOnly = textOnly };
            DrawPin();
        }

        public void Unpin()
        {
            _pin = null;
            CloseLayer(_pinLayer);
        }

        void DrawPin()
        {
            Draw(_pinLayer, _pin.Card, _pin.Cell, _pin.InPlay, _pin.TextOnly, _pin, null);
        }

        /// <summary>
        /// The pointer went down somewhere while a card is pinned. Nothing blocks
        /// the board, so the press also does whatever it would have done anyway;
        /// this only decides whether the player is finished reading.
        /// </summary>
        void OnPressed(Vector2 screenPoint)
        {
            if (_pin == null) return;
            var events = EventSystem.current;
            var hits = new List<RaycastResult>();
            if (events != null)
                events.RaycastAll(new PointerEventData(events) { position = screenPoint }, hits);

            if (hits.Count > 0)
            {
                var top = hits[0].gameObject.transform;
                if (top.IsChildOf(_pinLayer)) return;   // using the panel itself
                // Another card: its own click pins that one instead (or, on the same
                // card, closes this), and a drag closes it through SetSuppressed.
                var target = top.GetComponentInParent<CardHoverTarget>();
                if (target != null && target.Card != null && !target.LeftClickTaken) return;
            }
            else if (OverPin(screenPoint)) return;      // the board is ignoring clicks (an animation is playing)
            Unpin();
        }

        bool OverPin(Vector2 screenPoint)
        {
            foreach (Transform child in _pinLayer)
                if (child.gameObject.activeSelf
                    && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)child, screenPoint))
                    return true;
            return false;
        }

        // ------------------------------------------------------------------
        // Drawing the card, its text, and one open explanation
        // ------------------------------------------------------------------

        /// <param name="pin">Set when drawing the pinned card: its abilities are
        /// buttons and one of them may be open. Null for a hover.</param>
        /// <param name="pinWith">On a hover: what pins this card, "Click" or "Right-click".</param>
        void Draw(RectTransform layer, CardInstance card, Rect cell, bool inPlay, bool textOnly, Pin pin, string pinWith)
        {
            ClearChildren(layer);
            layer.gameObject.SetActive(true);   // before the text goes in: only active layouts can be measured

            Rect shown = cell;
            if (!textOnly)
            {
                shown = CopyRect(cell);
                AddCard(layer, card, shown.center, _scale, inPlay);
            }

            // Text goes toward the middle of the screen, where there is always room
            // for the explanation after it.
            int side = cell.center.x <= 0f ? 1 : -1;

            var def = _db?.Get(card.DefinitionId);
            var skin = _skins != null ? _skins.Resolve(def, card) : new CardSkin();
            var rows = EffectRows(card, def);

            var panel = AddPanel(layer, "Text", TextW, PanelColor);
            NewText(panel, "Header", 17).text = DescribeHeader(card, def, skin);
            for (int i = 0; i < rows.Count; i++) AddEffectRow(panel, rows[i], i, pin);
            if (!string.IsNullOrWhiteSpace(skin.Flavor))
                NewText(panel, "Flavor", 15).text = $"<i><color=#{DimHex}>{skin.Flavor}</color></i>";
            if (!(def is SpellCardDefinition) && card.KillRewardGold > 0)
                NewText(panel, "Bounty", 15).text = $"<color=#{DimHex}>Bounty: {card.KillRewardGold} gold</color>";

            string hint = pin != null
                ? (rows.Count > 0 ? "Click an ability to see what it does. " : "") + "Click anywhere else to close."
                : $"{pinWith} the card to keep this open" + (rows.Count > 0 ? " and look up its abilities." : ".");
            NewText(panel, "Hint", 13).text = $"<color=#707888>{hint}</color>";
            float edge = side > 0 ? shown.xMax + Gap : shown.xMin - Gap;
            Place(panel, edge, shown.yMax, side);

            if (pin == null || pin.OpenRow < 0 || pin.OpenRow >= rows.Count) return;
            var open = rows[pin.OpenRow];
            var detail = AddPanel(layer, "Explanation", DetailW, DetailColor);
            NewText(detail, "Detail", 17).text = open.Detail;
            if (open.CreatesCard != null)
            {
                var holder = new GameObject("CreatedCard", typeof(RectTransform), typeof(LayoutElement));
                holder.transform.SetParent(detail, false);
                holder.GetComponent<LayoutElement>().preferredHeight = CardH * CreatedCardScale;
                AddCard((RectTransform)holder.transform, CardFactory.Preview(open.CreatesCard),
                        Vector2.zero, CreatedCardScale, inPlay: false);
            }
            Place(detail, edge + side * (TextW + Gap), panel.anchoredPosition.y, side);
        }

        void AddCard(RectTransform parent, CardInstance card, Vector2 centre, float scale, bool inPlay)
        {
            var view = CardViewFactory.Spawn(card, parent, _db, _skins, inPlay);
            if (view == null) return;
            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = centre;
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(scale, scale, 1f);
            // Never in the pointer's way: the card itself is still underneath, and
            // clicking or dragging it has to keep working.
            foreach (var graphic in view.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;
        }

        /// <summary>A column of text of a fixed width, as tall as what's in it.</summary>
        static RectTransform AddPanel(RectTransform layer, string name, float width, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image),
                                    typeof(VerticalLayoutGroup), typeof(ContentSizeFitter));
            var rect = (RectTransform)go.transform;
            rect.SetParent(layer, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(width, 0f);
            UiSprites.MakeRounded(go.GetComponent<Image>(), color, 1.4f);

            var column = go.GetComponent<VerticalLayoutGroup>();
            column.padding = new RectOffset(18, 18, 16, 16);
            column.spacing = 8f;
            column.childControlWidth = column.childControlHeight = true;
            column.childForceExpandWidth = true;
            column.childForceExpandHeight = false;
            go.GetComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            return rect;
        }

        /// <summary>Puts a filled panel beside something: its near edge at
        /// <paramref name="x"/>, its top at <paramref name="top"/>, moved up or
        /// down as needed to stay on screen.</summary>
        void Place(RectTransform panel, float x, float top, int side)
        {
            LayoutRebuilder.ForceRebuildLayoutImmediate(panel);   // its height is only known now
            float half = _canvasRect.rect.height * 0.5f - Margin;
            top = Mathf.Min(Mathf.Max(top, panel.rect.height - half), half);
            panel.pivot = new Vector2(side > 0 ? 0f : 1f, 1f);
            panel.anchoredPosition = new Vector2(x, top);
        }

        static Text NewText(Transform parent, string name, int size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            go.transform.SetParent(parent, false);
            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = size;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.supportRichText = true;
            text.raycastTarget = false;
            return text;
        }

        /// <summary>Name (and the card's real one, if a skin renames it), type
        /// line, live stats and rules text: the sentence of every ability that isn't
        /// a keyword, then the card's own description.</summary>
        static string DescribeHeader(CardInstance card, CardDefinition def, CardSkin skin)
        {
            var sb = new StringBuilder();
            sb.Append("<size=26><b>").Append(skin.NameFor(def) ?? card.DefinitionId).Append("</b></size>\n");
            if (skin.Renames(def))
                sb.Append("<color=#").Append(DimHex).Append(">Original card: ").Append(def.DisplayName).Append("</color>\n");

            bool isSpell = def is SpellCardDefinition;
            sb.Append("<color=#").Append(DimHex).Append('>').Append(isSpell ? "Spell" : "Guy").Append("</color>");
            if (def != null)
                sb.Append("  ·  <color=#").Append(CardPalette.RarityHex(def.Rarity)).Append('>').Append(def.Rarity).Append("</color>");
            string classes = string.Join(" / ", CardView.ClassesOf(def));
            if (classes.Length > 0)
                sb.Append("  ·  <color=#").Append(DimHex).Append('>').Append(classes).Append("</color>");
            sb.Append("\n\n");

            sb.Append("<b>Cost</b> ").Append(card.CurrentCost);
            if (!isSpell)
                sb.Append("    <b>Attack</b> ").Append(card.CurrentAttack)
                  .Append("    <b>Health</b> ").Append(card.CurrentHealth).Append('/').Append(card.MaxHealth);

            var rules = card.Abilities.Where(a => a != null && !IsRow(a.Id))
                                      .Select(a => CardText.AbilityLine(a.Id, a.X)).ToList();
            if (def is SpellCardDefinition spell && spell.GrantsAbility && !IsRow(spell.GrantAbilityId))
                rules.Add("Grants: " + CardText.AbilityLine(spell.GrantAbilityId, spell.GrantAbilityX));
            string description = skin.RulesFor(def);
            if (!string.IsNullOrWhiteSpace(description)) rules.Add(description);
            if (rules.Count > 0) sb.Append("\n\n").Append(string.Join("\n", rules));
            return sb.ToString();
        }

        /// <summary>A line of the panel. On the pinned card it's a button that opens
        /// its explanation, and closes it again.</summary>
        void AddEffectRow(RectTransform panel, EffectRow row, int index, Pin pin)
        {
            var go = new GameObject("Effect", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            go.transform.SetParent(panel, false);
            UiSprites.MakeRounded(go.GetComponent<Image>(), pin != null && pin.OpenRow == index ? RowOpenColor : RowColor, 2f);

            var layout = go.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(10, 10, 6, 6);
            layout.childControlWidth = layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            NewText(go.transform, "Label", 16).text = row.Label + (pin != null ? $"  <color=#{DimHex}>(?)</color>" : "");
            if (pin == null) return;

            var button = go.AddComponent<Button>();
            // Not selectable: Space is End Phase, and on a selected button it would
            // press the button as well.
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            button.onClick.AddListener(() =>
            {
                pin.OpenRow = pin.OpenRow == index ? -1 : index;
                DrawPin();
            });
        }

        // ------------------------------------------------------------------
        // What each effect says
        // ------------------------------------------------------------------

        /// <summary>Is there anything on this card to look up?</summary>
        public bool HasAbilities(CardInstance card, CardDefinition def) => EffectRows(card, def).Count > 0;

        /// <summary>Whether an ability is a clickable row of its own rather than a
        /// sentence in the text: the keywords, and an id nobody can put into words.</summary>
        static bool IsRow(string abilityId) =>
            CardText.IsKeyword(abilityId) || !AbilityRuntime.Database.TryGet(abilityId, out _);

        /// <summary>Everything the card does that deserves an explanation: each
        /// keyword (its own or one a spell grants), a conjure, and every card it
        /// creates.</summary>
        List<EffectRow> EffectRows(CardInstance card, CardDefinition def)
        {
            var rows = new List<EffectRow>();

            foreach (var ability in card.Abilities)
            {
                if (ability == null) continue;
                if (IsRow(ability.Id)) rows.Add(KeywordRow(ability.Id, ability.X, granted: false));
                else if (CreatedCardRow(ability.Id, ability.X) is EffectRow created) rows.Add(created);
            }

            if (def is SpellCardDefinition spell && spell.GrantsAbility && IsRow(spell.GrantAbilityId))
                rows.Add(KeywordRow(spell.GrantAbilityId, spell.GrantAbilityX, granted: true));

            if (def is SpellCardDefinition summonSpell && !string.IsNullOrWhiteSpace(summonSpell.SummonEachLaneCardId))
                rows.Add(SummonEachLaneRow(summonSpell));

            if (def is SpellCardDefinition junkSpell && junkSpell.AddsToEnemyDeck)
                rows.Add(EnemyDeckRow(junkSpell));

            if (def != null && def.Conjures)
                rows.Add(ConjureRow(def.Conjure));

            return rows;
        }

        static EffectRow KeywordRow(string abilityId, int x, bool granted)
        {
            if (!AbilityRuntime.Database.TryGet(abilityId, out var ability))
                return new EffectRow { Label = CardText.Keyword(abilityId, x), Detail = "Unknown ability." };

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append('>').Append(ability.DisplayName)
              .Append("</color></b></size>\n");
            if (granted) sb.Append("<color=#").Append(DimHex).Append(">Given to the targeted guy.</color>\n");
            sb.Append(ability.Describe(x)).Append("\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">When: </color>").Append(TriggerText(ability.Trigger));

            return new EffectRow
            {
                Label = (granted ? "Grants " : "") + CardText.Keyword(abilityId, x),
                Detail = sb.ToString(),
            };
        }

        /// <summary>The card an ability creates (Clutterer, Rubble Master), named
        /// after that card and showing its picture. What the ability does is already
        /// a sentence in the text. Null for an ability that creates nothing.</summary>
        EffectRow CreatedCardRow(string abilityId, int x)
        {
            if (!AbilityRuntime.Database.TryGet(abilityId, out var ability)) return null;

            string where;
            if (ability.Effect == AbilityEffect.AddCardToDeck)
                where = ability.Target == AbilityTarget.EnemyPlayer
                    ? "shuffled into the enemy's deck." : "shuffled into your deck.";
            else if (ability.Effect == AbilityEffect.PlaceCardOnEnemyBoard)
                where = "put into an empty slot of your choice on the enemy's side. It fights for them.";
            else return null;

            var created = _db?.Get(ability.CardId);
            string name = created != null ? created.DisplayName : ability.CardId;

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append('>').Append(name)
              .Append("</color></b></size>\n");
            sb.Append(ability.Describe(x)).Append("\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">Creates: </color>")
              .Append(x).Append("× ").Append(created != null ? Summarize(created) : name)
              .Append(", ").Append(where);

            return new EffectRow
            {
                Label = CardText.Highlight(name),
                Detail = sb.ToString(),
                CreatesCard = created,
            };
        }

        /// <summary>A spell that puts a guy into each of your lanes: same
        /// picture-the-created-card treatment as the enemy-deck row below.</summary>
        EffectRow SummonEachLaneRow(SpellCardDefinition spell)
        {
            var created = _db?.Get(spell.SummonEachLaneCardId);
            string name = created != null ? created.DisplayName : spell.SummonEachLaneCardId;

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append('>').Append(name)
              .Append("</color></b></size>\n");
            sb.Append("Puts one ").Append(name).Append(" into each of your lanes: the front slot if it's empty, ")
              .Append("otherwise the back one. A full lane gets nothing.\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">Creates: </color>")
              .Append(created != null ? Summarize(created) : spell.SummonEachLaneCardId)
              .Append(", one per lane.");

            return new EffectRow
            {
                Label = CardText.Highlight(name),
                Detail = sb.ToString(),
                CreatesCard = created,
            };
        }

        /// <summary>A spell that shuffles cards into the enemy's deck (Overfill):
        /// same picture-the-created-card treatment as the Clutter ability row.</summary>
        EffectRow EnemyDeckRow(SpellCardDefinition spell)
        {
            var created = _db?.Get(spell.EnemyDeckCardId);
            string name = created != null ? created.DisplayName : spell.EnemyDeckCardId;
            int x = spell.EnemyDeckCardCount;

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append('>').Append(name)
              .Append("</color></b></size>\n");
            sb.Append("Shuffles ").Append(x).Append(' ').Append(name).Append(" into the enemy's deck.\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">Creates: </color>")
              .Append(x).Append("× ").Append(created != null ? Summarize(created) : spell.EnemyDeckCardId)
              .Append(", shuffled into the enemy's deck.");

            return new EffectRow
            {
                Label = CardText.Highlight($"{name} {x}"),
                Detail = sb.ToString(),
                CreatesCard = created,
            };
        }

        static EffectRow ConjureRow(ConjureSpec spec)
        {
            string what = spec.Kind == ConjureKind.Guy ? "guy" : spec.Kind == ConjureKind.Spell ? "spell" : "card";
            string plural = spec.Count == 1 ? "" : "s";

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append(">Conjure</color></b></size>\n");
            sb.Append("Adds ").Append(spec.Count).Append(" random ").Append(what).Append(plural)
              .Append(" from all cards straight into your hand (not from your deck).\n");

            var rules = new List<string>();
            if (spec.RarityFilter == ConjureRarityFilter.Exactly) rules.Add($"{spec.Rarity} only");
            if (spec.RarityFilter == ConjureRarityFilter.AtLeast) rules.Add($"{spec.Rarity} or better");
            if (spec.RarityFilter == ConjureRarityFilter.AtMost) rules.Add($"{spec.Rarity} or worse");
            if (spec.Archetypes != null && spec.Archetypes.Count > 0) rules.Add(string.Join(" or ", spec.Archetypes));
            if (spec.RequiredTags != null && spec.RequiredTags.Count > 0) rules.Add("must be " + string.Join(" + ", spec.RequiredTags));
            if (spec.FilterByEnergyCost) rules.Add($"costs {spec.MinEnergyCost}–{spec.MaxEnergyCost}");
            if (spec.CostReduction > 0) rules.Add($"costs {spec.CostReduction} less");
            if (spec.AttackBonus > 0 || spec.HealthBonus > 0) rules.Add($"+{spec.AttackBonus}/+{spec.HealthBonus}");
            if (rules.Count > 0)
                sb.Append("\n<color=#").Append(DimHex).Append(">Rules: </color>").Append(string.Join(", ", rules)).Append('.');

            sb.Append("\n<color=#").Append(DimHex).Append(">When: </color>when this is played");

            return new EffectRow
            {
                Label = CardText.Highlight($"Conjure {spec.Count}"),
                Detail = sb.ToString(),
            };
        }

        static string Summarize(CardDefinition def) =>
            def is GuyCardDefinition guy
                ? $"{def.DisplayName} ({def.EnergyCost}-cost {guy.BaseAttack}/{guy.BaseHealth})"
                : $"{def.DisplayName} ({def.EnergyCost}-cost spell)";

        static string TriggerText(AbilityTrigger trigger) => trigger switch
        {
            AbilityTrigger.Passive => "always active",
            AbilityTrigger.OnPlay => "when this is played",
            AbilityTrigger.OnDamaged => "when this takes damage",   // combat-only keywords (Thorns, Dodge) say so themselves
            AbilityTrigger.OnAttack => "when this deals combat damage",
            AbilityTrigger.OnKill => "when this kills a guy",
            AbilityTrigger.OnDeath => "when this dies",
            AbilityTrigger.OnHealed => "when this is healed",
            AbilityTrigger.StartOfCombat => "at the start of each combat",
            AbilityTrigger.AfterCombat => "after each combat",
            AbilityTrigger.DrawStep => "when you draw in the draw step",
            AbilityTrigger.EndOfTurn => "at the end of your turn",
            AbilityTrigger.OnDamageHero => "whenever this deals damage to the enemy hero",
            AbilityTrigger.OnSpellCastInHand => "whenever you cast a spell while this is in your hand",
            AbilityTrigger.OnEnemyGuyPlayed => "whenever your opponent plays a guy",
            AbilityTrigger.OnOwnerLoseHealth => "whenever you lose health",
            _ => trigger.ToString(),
        };

        /// <summary>Four corner brackets rather than a full box: they read as a
        /// targeting reticle and leave the card's own border visible.</summary>
        void BuildReticle(Transform canvas)
        {
            _reticle = new GameObject("HoverReticle", typeof(RectTransform));
            _reticleRect = (RectTransform)_reticle.transform;
            _reticleRect.SetParent(canvas, false);
            _reticleRect.anchorMin = _reticleRect.anchorMax = new Vector2(0.5f, 0.5f);
            _reticleRect.pivot = new Vector2(0.5f, 0.5f);

            const float arm = 20f, thick = 3f;
            for (int cx = 0; cx <= 1; cx++)
            {
                for (int cy = 0; cy <= 1; cy++)
                {
                    var corner = new Vector2(cx, cy);
                    float dx = cx == 0 ? 1f : -1f;
                    float dy = cy == 0 ? 1f : -1f;

                    AddBar(_reticleRect, corner, new Vector2(arm, thick),
                           new Vector2(dx * arm * 0.5f, dy * thick * 0.5f));
                    AddBar(_reticleRect, corner, new Vector2(thick, arm),
                           new Vector2(dx * thick * 0.5f, dy * arm * 0.5f));
                }
            }

            _reticle.SetActive(false);
        }

        static void AddBar(Transform parent, Vector2 corner, Vector2 size, Vector2 offset)
        {
            var go = new GameObject("Bar", typeof(RectTransform), typeof(Image));
            var rect = (RectTransform)go.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = corner;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = offset;
            var image = go.GetComponent<Image>();
            image.color = ReticleColor;
            image.raycastTarget = false;
        }

        /// <summary>Frames the hovered cell, matching its size.</summary>
        void PlaceReticle(Rect cell)
        {
            if (_reticle == null) return;
            _reticleRect.anchoredPosition = cell.center;
            _reticleRect.sizeDelta = cell.size + new Vector2(10f, 10f);
            _reticle.SetActive(true);
        }

        /// <summary>Where a cell is on this canvas, measured from its centre.</summary>
        Rect CellRect(RectTransform cell)
        {
            if (cell == null) return new Rect(0f, 0f, 0f, 0f);
            var corners = new Vector3[4];
            cell.GetWorldCorners(corners);
            Vector2 min = _canvasRect.InverseTransformPoint(corners[0]), max = min;
            foreach (var corner in corners)
            {
                Vector2 p = _canvasRect.InverseTransformPoint(corner);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }

        /// <summary>Where the enlarged copy goes: centred on the hovered cell, nudged
        /// up clear of the cursor, then clamped so a card hovered at the very edge of
        /// the screen still shows in full.</summary>
        Rect CopyRect(Rect cell)
        {
            var size = new Vector2(CardW, CardH) * _scale;
            Vector2 room = Vector2.Max(Vector2.zero, (_canvasRect.rect.size - size) * 0.5f);
            Vector2 centre = cell.center + new Vector2(0f, size.y * 0.30f);
            centre.x = Mathf.Clamp(centre.x, -room.x, room.x);
            centre.y = Mathf.Clamp(centre.y, -room.y, room.y);
            return new Rect(centre - size * 0.5f, size);
        }

        static void CloseLayer(RectTransform layer)
        {
            if (layer == null) return;
            ClearChildren(layer);
            layer.gameObject.SetActive(false);
        }

        static void ClearChildren(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                var child = parent.GetChild(i).gameObject;
                child.SetActive(false);        // hide now; Destroy is end-of-frame
                Object.Destroy(child);
            }
        }
    }
}
