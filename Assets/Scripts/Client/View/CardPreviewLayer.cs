using System.Collections.Generic;
using System.Linq;
using System.Text;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// A floating, enlarged copy of whatever card the pointer is over
    /// (Marvel Snap / PvZ Heroes style).
    ///
    /// Build() it near-last under a screen's canvas so it draws above that
    /// screen's content, then Attach() it to each card cell. Shared by
    /// ShopView and BoardView so hovering reads identically in the shop, in
    /// hand, and on the board.
    ///
    /// The preview is spawned through the normal CardViewFactory, so it always
    /// shows exactly what the small cell shows — bounty included — just big
    /// enough to actually read.
    /// </summary>
    public class CardPreviewLayer
    {
        const float CardW = 240f, CardH = 336f;

        static readonly Color ReticleColor = new Color(1f, 0.85f, 0.4f, 0.95f);

        RectTransform _canvasRect;
        RectTransform _root;
        CardDatabase _db;
        CardSkinLibrary _skins;
        float _scale;
        bool _suppressed;

        // The reticle frames the small card you're actually pointing at, while
        // the enlarged copy floats above it — together they answer "which one
        // am I on" and "what does it say" at the same time.
        GameObject _reticle;
        RectTransform _reticleRect;

        // Click-to-inspect: a dimmed full-screen layer with the card blown up
        // and its full rules text (abilities spelled out) beside it. Any click
        // closes it. Survives redraws on purpose, so an opponent's action
        // online doesn't yank it away mid-read.
        const float InspectScale = 1.9f;
        RectTransform _inspectRoot;
        RectTransform _inspectCardHolder;
        RectTransform _inspectLines;   // header text + one hoverable row per effect

        // Hovering an effect row opens this beside the text panel: what the
        // effect does in plain words, plus a picture of the card it creates.
        RectTransform _detailPanel;
        Text _detailText;
        RectTransform _detailCardHolder;

        static readonly Color RowHoverColor = new Color(1f, 1f, 1f, 0.08f);
        const string DimHex = "A0A8B8";
        const string KeywordHex = "F2C14E";

        /// <summary>One hoverable effect line: what the row says, and what its
        /// detail panel explains (plus, optionally, the card it creates).</summary>
        class EffectRow
        {
            public string Label;
            public string Detail;
            public CardDefinition CreatesCard;
        }

        public void Build(Transform canvas, CardDatabase db, CardSkinLibrary skins, float scale = 1.3f)
        {
            _canvasRect = (RectTransform)canvas;
            _db = db;
            _skins = skins;
            _scale = scale;

            BuildReticle(canvas);

            var go = new GameObject("HoverPreview", typeof(RectTransform));
            _root = (RectTransform)go.transform;
            _root.SetParent(canvas, false);
            _root.anchorMin = Vector2.zero;
            _root.anchorMax = Vector2.one;
            _root.offsetMin = Vector2.zero;
            _root.offsetMax = Vector2.zero;
            go.SetActive(false);

            BuildInspect(canvas);   // after the hover preview, so it draws on top
        }

        void BuildInspect(Transform canvas)
        {
            var go = new GameObject("CardInspect", typeof(RectTransform), typeof(Image), typeof(Button));
            _inspectRoot = (RectTransform)go.transform;
            _inspectRoot.SetParent(canvas, false);
            _inspectRoot.anchorMin = Vector2.zero;
            _inspectRoot.anchorMax = Vector2.one;
            _inspectRoot.offsetMin = Vector2.zero;
            _inspectRoot.offsetMax = Vector2.zero;
            go.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.78f);   // also blocks the board underneath
            go.GetComponent<Button>().onClick.AddListener(CloseInspect);

            var holder = new GameObject("Card", typeof(RectTransform));
            _inspectCardHolder = (RectTransform)holder.transform;
            _inspectCardHolder.SetParent(_inspectRoot, false);
            _inspectCardHolder.anchorMin = _inspectCardHolder.anchorMax = new Vector2(0.5f, 0.5f);
            _inspectCardHolder.anchoredPosition = new Vector2(-270f, 0f);
            _inspectCardHolder.sizeDelta = Vector2.zero;

            var panel = new GameObject("TextPanel", typeof(RectTransform), typeof(Image));
            var panelRect = (RectTransform)panel.transform;
            panelRect.SetParent(_inspectRoot, false);
            panelRect.anchorMin = panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.anchoredPosition = new Vector2(300f, 0f);
            panelRect.sizeDelta = new Vector2(560f, 600f);
            var panelImage = panel.GetComponent<Image>();
            panelImage.color = new Color(0.07f, 0.08f, 0.12f, 0.97f);
            panelImage.raycastTarget = false;

            var lines = new GameObject("Lines", typeof(RectTransform), typeof(VerticalLayoutGroup));
            _inspectLines = (RectTransform)lines.transform;
            _inspectLines.SetParent(panelRect, false);
            _inspectLines.anchorMin = Vector2.zero;
            _inspectLines.anchorMax = Vector2.one;
            _inspectLines.offsetMin = new Vector2(28f, 24f);
            _inspectLines.offsetMax = new Vector2(-28f, -24f);
            var layout = lines.GetComponent<VerticalLayoutGroup>();
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.spacing = 6f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            BuildDetailPanel(_inspectRoot);
            go.SetActive(false);
        }

        void BuildDetailPanel(Transform parent)
        {
            var go = new GameObject("EffectDetail", typeof(RectTransform), typeof(Image));
            _detailPanel = (RectTransform)go.transform;
            _detailPanel.SetParent(parent, false);
            _detailPanel.anchorMin = _detailPanel.anchorMax = new Vector2(0.5f, 0.5f);
            _detailPanel.pivot = new Vector2(0f, 0.5f);
            _detailPanel.anchoredPosition = new Vector2(596f, 0f);   // just right of the text panel
            _detailPanel.sizeDelta = new Vector2(330f, 560f);
            var image = go.GetComponent<Image>();
            image.color = new Color(0.10f, 0.11f, 0.17f, 0.98f);
            image.raycastTarget = false;

            _detailText = NewText(_detailPanel, "Text", 19);
            var textRect = _detailText.rectTransform;
            textRect.anchorMin = new Vector2(0f, 1f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.pivot = new Vector2(0.5f, 1f);
            textRect.offsetMin = new Vector2(18f, -190f);
            textRect.offsetMax = new Vector2(-18f, -16f);

            var holder = new GameObject("CreatedCard", typeof(RectTransform));
            _detailCardHolder = (RectTransform)holder.transform;
            _detailCardHolder.SetParent(_detailPanel, false);
            _detailCardHolder.anchorMin = _detailCardHolder.anchorMax = new Vector2(0.5f, 0f);
            _detailCardHolder.anchoredPosition = new Vector2(0f, 185f);
            _detailCardHolder.sizeDelta = Vector2.zero;

            go.SetActive(false);
        }

        static Text NewText(Transform parent, string name, int size)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Text));
            ((RectTransform)go.transform).SetParent(parent, false);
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

        /// <summary>Opens the inspect view for <paramref name="card"/>: the card
        /// itself, big, with every line of its rules text readable beside it.</summary>
        public void Inspect(CardInstance card)
        {
            if (_inspectRoot == null || card == null) return;

            Hide();
            ClearChildren(_inspectCardHolder);

            var view = CardViewFactory.Spawn(card, _inspectCardHolder, _db, _skins);
            if (view != null)
            {
                var rect = (RectTransform)view.transform;
                rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                rect.pivot = new Vector2(0.5f, 0.5f);
                rect.anchoredPosition = Vector2.zero;
                rect.sizeDelta = new Vector2(CardW, CardH);
                rect.localScale = new Vector3(InspectScale, InspectScale, 1f);
                foreach (var graphic in view.GetComponentsInChildren<Graphic>(true))
                    graphic.raycastTarget = false;   // a click on the card closes too
            }

            var def = _db?.Get(card.DefinitionId);
            ClearChildren(_inspectLines);
            HideEffectDetail();

            NewText(_inspectLines, "Header", 24).text = DescribeHeader(card, def);

            var rows = EffectRows(card, def);
            if (rows.Count > 0)
            {
                NewText(_inspectLines, "EffectsHint", 15).text =
                    $"<color=#{DimHex}>Hover an effect for details</color>";
                foreach (var row in rows) AddEffectRow(row);
            }

            if (!(def is SpellCardDefinition) && card.KillRewardGold > 0)
                NewText(_inspectLines, "Bounty", 20).text =
                    $"<color=#{DimHex}>Bounty: {card.KillRewardGold} gold</color>";

            NewText(_inspectLines, "CloseHint", 16).text = "<color=#707888>Click anywhere to close</color>";

            _inspectRoot.gameObject.SetActive(true);
            _inspectRoot.SetAsLastSibling();
        }

        public void CloseInspect()
        {
            if (_inspectRoot == null) return;
            HideEffectDetail();
            ClearChildren(_inspectCardHolder);
            ClearChildren(_inspectLines);
            _inspectRoot.gameObject.SetActive(false);
        }

        /// <summary>Name, type line, live stats and rules text.</summary>
        static string DescribeHeader(CardInstance card, CardDefinition def)
        {
            var sb = new StringBuilder();
            sb.Append("<size=38><b>").Append(def?.DisplayName ?? card.DefinitionId).Append("</b></size>\n");

            bool isSpell = def is SpellCardDefinition;
            string archetypes = def?.Archetypes == null ? "" : string.Join(" / ",
                def.Archetypes.Where(a => a != Archetype.Colorless).Distinct());
            sb.Append("<color=#").Append(DimHex).Append('>').Append(isSpell ? "Spell" : "Guy");
            if (def != null) sb.Append("  ·  ").Append(def.Rarity);
            if (archetypes.Length > 0) sb.Append("  ·  ").Append(archetypes);
            sb.Append("</color>\n\n");

            sb.Append("<b>Cost</b> ").Append(card.CurrentCost);
            if (!isSpell)
                sb.Append("     <b>Attack</b> ").Append(card.CurrentAttack)
                  .Append("     <b>Health</b> ").Append(card.CurrentHealth).Append('/').Append(card.MaxHealth);

            if (!string.IsNullOrWhiteSpace(def?.Description))
                sb.Append("\n\n").Append(def.Description);
            return sb.ToString();
        }

        // ------------------------------------------------------------------
        // Effect rows + their hover detail
        // ------------------------------------------------------------------

        /// <summary>Everything the card does that deserves an explanation: each
        /// ability keyword, a conjure, and an ability a spell grants.</summary>
        List<EffectRow> EffectRows(CardInstance card, CardDefinition def)
        {
            var rows = new List<EffectRow>();

            foreach (var ability in card.Abilities)
                if (ability != null) rows.Add(AbilityRow(ability.Id, ability.X, granted: false));

            if (def is SpellCardDefinition spell && spell.GrantsAbility)
                rows.Add(AbilityRow(spell.GrantAbilityId, spell.GrantAbilityX, granted: true));

            if (def is SpellCardDefinition summonSpell && !string.IsNullOrWhiteSpace(summonSpell.SummonEachLaneCardId))
                rows.Add(SummonEachLaneRow(summonSpell));

            if (def is SpellCardDefinition junkSpell && junkSpell.AddsToEnemyDeck)
                rows.Add(EnemyDeckRow(junkSpell));

            if (def != null && def.Conjures)
                rows.Add(ConjureRow(def.Conjure));

            return rows;
        }

        EffectRow AbilityRow(string abilityId, int x, bool granted)
        {
            if (!AbilityRuntime.Database.TryGet(abilityId, out var ability))
                return new EffectRow { Label = $"<b>{abilityId}</b> {x}", Detail = "Unknown ability." };

            string prefix = granted ? "Grants " : "";
            var row = new EffectRow
            {
                Label = $"{prefix}<b><color=#{KeywordHex}>{ability.DisplayName}</color></b> — {ability.Describe(x)}",
            };

            var sb = new StringBuilder();
            sb.Append("<size=24><b><color=#").Append(KeywordHex).Append('>').Append(ability.DisplayName)
              .Append("</color></b></size>\n");
            if (granted) sb.Append("<color=#").Append(DimHex).Append(">Given to the targeted guy.</color>\n");
            sb.Append(ability.Describe(x)).Append("\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">When: </color>").Append(TriggerText(ability.Trigger));

            if (ability.Effect == AbilityEffect.AddCardToDeck)
            {
                var created = _db?.Get(ability.CardId);
                row.CreatesCard = created;
                string where = ability.Target == AbilityTarget.EnemyPlayer ? "the enemy's deck" : "your deck";
                sb.Append("\n<color=#").Append(DimHex).Append(">Creates: </color>")
                  .Append(x).Append("× ").Append(created != null ? Summarize(created) : ability.CardId)
                  .Append(", shuffled into ").Append(where).Append('.');
            }
            else if (ability.Effect == AbilityEffect.PlaceCardOnEnemyBoard)
            {
                var created = _db?.Get(ability.CardId);
                row.CreatesCard = created;
                sb.Append("\n<color=#").Append(DimHex).Append(">Creates: </color>")
                  .Append(x).Append("× ").Append(created != null ? Summarize(created) : ability.CardId)
                  .Append(", put into an empty slot of your choice on the enemy's side. It fights for them.");
            }

            row.Detail = sb.ToString();
            return row;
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
            sb.Append("Puts one ").Append(name).Append(" into each of your lanes. A lane with no empty slot gets nothing.\n\n");
            sb.Append("<color=#").Append(DimHex).Append(">Creates: </color>")
              .Append(created != null ? Summarize(created) : spell.SummonEachLaneCardId)
              .Append(", one per lane.");

            return new EffectRow
            {
                Label = $"<b><color=#{KeywordHex}>{name}</color></b> — put one into each of your lanes",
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
                Label = $"<b><color=#{KeywordHex}>{name}</color></b> — shuffle {x} into the enemy's deck",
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
                Label = $"<b><color=#{KeywordHex}>Conjure</color></b> — {spec.Count} random {what}{plural} to your hand",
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
            AbilityTrigger.OnDamaged => "when this takes damage",   // combat-only keywords (Defend, Thorns, Dodge) say so themselves
            AbilityTrigger.OnAttack => "when this deals combat damage",
            AbilityTrigger.OnKill => "when this kills a guy",
            AbilityTrigger.OnDeath => "when this dies",
            AbilityTrigger.OnHealed => "when this is healed",
            AbilityTrigger.StartOfCombat => "at the start of each combat",
            AbilityTrigger.StartOfTurn => "at the start of your turn",
            AbilityTrigger.DrawStep => "when you draw in the draw step",
            AbilityTrigger.EndOfTurn => "at the end of your turn",
            AbilityTrigger.OnDamageHero => "whenever this deals damage to the enemy hero",
            AbilityTrigger.OnSpellCastInHand => "whenever you cast a spell while this is in your hand",
            AbilityTrigger.OnEnemyGuyPlayed => "whenever your opponent plays a guy",
            AbilityTrigger.OnOwnerLoseHealth => "whenever you lose health",
            _ => trigger.ToString(),
        };

        void AddEffectRow(EffectRow row)
        {
            var go = new GameObject("Effect", typeof(RectTransform), typeof(Image), typeof(VerticalLayoutGroup));
            ((RectTransform)go.transform).SetParent(_inspectLines, false);
            var bg = go.GetComponent<Image>();
            bg.color = Color.clear;
            bg.raycastTarget = true;   // the hover area

            var layout = go.GetComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(8, 8, 4, 4);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            NewText(go.transform, "Label", 21).text = row.Label + $"  <color=#{DimHex}>(?)</color>";

            var relay = go.AddComponent<PointerHoverRelay>();
            relay.Enter = () => { bg.color = RowHoverColor; ShowEffectDetail(row); };
            relay.Exit = () => { bg.color = Color.clear; HideEffectDetail(); };
        }

        void ShowEffectDetail(EffectRow row)
        {
            if (_detailPanel == null) return;
            ClearChildren(_detailCardHolder);
            _detailText.text = row.Detail;

            float height = 230f;
            if (row.CreatesCard != null)
            {
                var view = CardViewFactory.Spawn(PreviewInstance(row.CreatesCard), _detailCardHolder, _db, _skins);
                if (view != null)
                {
                    var rect = (RectTransform)view.transform;
                    rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
                    rect.pivot = new Vector2(0.5f, 0.5f);
                    rect.anchoredPosition = Vector2.zero;
                    rect.sizeDelta = new Vector2(CardW, CardH);
                    rect.localScale = Vector3.one;
                    foreach (var graphic in view.GetComponentsInChildren<Graphic>(true))
                        graphic.raycastTarget = false;
                    height = 590f;
                }
            }

            _detailPanel.sizeDelta = new Vector2(_detailPanel.sizeDelta.x, height);
            _detailPanel.gameObject.SetActive(true);
        }

        void HideEffectDetail()
        {
            if (_detailPanel == null) return;
            ClearChildren(_detailCardHolder);
            _detailPanel.gameObject.SetActive(false);
        }

        /// <summary>A display-only instance of a card definition (no match, no
        /// instance id) — enough for CardViewFactory to draw it.</summary>
        static CardInstance PreviewInstance(CardDefinition def)
        {
            var guy = def as GuyCardDefinition;
            var inst = new CardInstance
            {
                InstanceId = -1,
                DefinitionId = def.CardId,
                OwnerId = -1,
                CurrentCost = def.EnergyCost,
                CurrentAttack = guy?.BaseAttack ?? 0,
                CurrentHealth = guy?.BaseHealth ?? 0,
                MaxHealth = guy?.BaseHealth ?? 0,
                KillRewardGold = guy?.KillRewardGold ?? 0,
            };
            if (guy?.Abilities != null)
                foreach (var ability in guy.Abilities)
                    if (ability != null) inst.Abilities.Add(ability.Clone());
            return inst;
        }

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
        void PlaceReticle(RectTransform sourceCell)
        {
            if (_reticle == null) return;
            if (sourceCell == null)
            {
                _reticle.SetActive(false);
                return;
            }

            Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(null, sourceCell.position);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                _canvasRect, screenPoint, null, out Vector2 local);

            _reticleRect.anchoredPosition = local;
            _reticleRect.sizeDelta = sourceCell.rect.size + new Vector2(10f, 10f);
            _reticle.SetActive(true);
        }

        /// <summary>
        /// Makes hovering this cell preview <paramref name="card"/>. Reuses an
        /// existing hover component, so calling it every redraw just refreshes
        /// which card a persistent cell (a board slot) points at. Pass a null
        /// card for an empty cell — hovering it then previews nothing.
        /// <paramref name="inspectOnClick"/> also opens the full inspect view on
        /// a click; leave it off for cells whose click already means something
        /// (a shop cell buys).
        /// </summary>
        public void Attach(GameObject cell, CardInstance card, bool inspectOnClick = false)
        {
            if (cell == null || _root == null) return;

            var hover = cell.GetComponent<CardHoverTarget>();
            if (hover == null) hover = cell.AddComponent<CardHoverTarget>();

            hover.Card = card;
            hover.HoverEnter = Show;
            hover.HoverExit = Hide;
            hover.Click = inspectOnClick ? Inspect : null;
        }

        /// <summary>Turns previewing off entirely — used while a hand card is
        /// mid-drag, where a giant card pinned under the cursor is only ever in
        /// the way.</summary>
        public void SetSuppressed(bool suppressed)
        {
            _suppressed = suppressed;
            if (suppressed) Hide();
        }

        public void Show(CardInstance card, RectTransform sourceCell)
        {
            if (_root == null || _suppressed) return;

            ClearChildren(_root);
            if (card == null)
            {
                _root.gameObject.SetActive(false);
                if (_reticle != null) _reticle.SetActive(false);
                return;
            }

            PlaceReticle(sourceCell);

            var view = CardViewFactory.Spawn(card, _root, _db, _skins);
            if (view == null) return;

            var rect = (RectTransform)view.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = new Vector2(CardW, CardH);
            rect.localScale = new Vector3(_scale, _scale, 1f);
            rect.anchoredPosition = PositionFor(sourceCell);

            // The preview must never eat the pointer: hovering it would fire
            // OnPointerExit on the cell keeping it open, and flicker forever.
            foreach (var graphic in _root.GetComponentsInChildren<Graphic>(true))
                graphic.raycastTarget = false;

            _root.gameObject.SetActive(true);
        }

        public void Hide()
        {
            if (_reticle != null) _reticle.SetActive(false);
            if (_root == null) return;
            ClearChildren(_root);
            _root.gameObject.SetActive(false);
        }

        /// <summary>Centres the preview on the hovered cell, nudged up clear of
        /// the cursor, then clamped so a card hovered at the very edge of the
        /// screen still shows in full.</summary>
        Vector2 PositionFor(RectTransform sourceCell)
        {
            float w = CardW * _scale;
            float h = CardH * _scale;

            Vector2 local = Vector2.zero;
            if (sourceCell != null)
            {
                Vector2 screenPoint = RectTransformUtility.WorldToScreenPoint(null, sourceCell.position);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    _canvasRect, screenPoint, null, out local);
            }

            local.y += h * 0.30f;

            Vector2 canvasSize = _canvasRect.rect.size;
            float maxX = Mathf.Max(0f, (canvasSize.x - w) * 0.5f);
            float maxY = Mathf.Max(0f, (canvasSize.y - h) * 0.5f);
            local.x = Mathf.Clamp(local.x, -maxX, maxX);
            local.y = Mathf.Clamp(local.y, -maxY, maxY);
            return local;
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
