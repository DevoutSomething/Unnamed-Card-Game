using Game.Cards;
using Game.Core.State;
using UnityEngine;
using UnityEngine.UI;

namespace Game.Client.View
{
    /// <summary>
    /// The visual for one card. Lives on a card layout prefab (the GameObject a
    /// CardLayout.Template points to) with its part references wired up there.
    /// Bind() is the only entry point: give it the data and it fills the visuals.
    /// Spawn these via CardViewFactory, not by hand.
    /// </summary>
    public class CardView : MonoBehaviour
    {
        [Header("Wired by the layout prefab")]
        public Image ArtImage;
        public Image BorderImage;
        public Text NameText;
        public Text CostText;
        public Text DescriptionText;
        public Text AttackText;
        public Text HealthText;
        public Text KillGoldText;

        /// <summary>Spells get a violet body and a "SPELL" plate in the bottom
        /// strip a guy uses for attack/health, so the two never read alike.</summary>
        static readonly Color SpellBodyColor = new Color(0.25f, 0.12f, 0.38f);
        static readonly Color SpellLabelColor = new Color(0.85f, 0.70f, 1f);

        Text _spellLabel;
        Image _body;
        Color _guyBodyColor;

        /// <summary>
        /// Fill the visuals. def may be null (unknown id — shows the raw id),
        /// inst may be null (previewing a definition outside a match), and any
        /// skin part may be null (that part just stays hidden).
        /// </summary>
        public void Bind(CardDefinition def, CardInstance inst, CardSkin skin)
        {
            string title = def != null ? def.DisplayName : (inst?.DefinitionId ?? "???");
            SetText(NameText, title);
            SetText(CostText, (inst?.CurrentCost ?? def?.EnergyCost ?? 0).ToString());
            SetText(DescriptionText, def?.Description ?? "");

            var guy = def as GuyCardDefinition;
            bool isGuy = guy != null;
            SetText(AttackText, isGuy ? (inst?.CurrentAttack ?? guy.BaseAttack).ToString() : null);
            SetText(HealthText, isGuy ? (inst?.CurrentHealth ?? guy.BaseHealth).ToString() : null);
            HealthText.color = Color.white;
            if(isGuy && inst?.CurrentHealth < guy.BaseHealth)
                HealthText.color = Color.red;

            int bounty = isGuy ? (inst?.KillRewardGold ?? guy.KillRewardGold) : 0;
            SetText(EnsureKillGoldText(), bounty > 0 ? $"BOUNTY {bounty}" : null);

            bool isSpell = def is SpellCardDefinition;
            SetText(EnsureSpellLabel(), isSpell ? "SPELL" : null);
            if (_body == null)
            {
                _body = GetComponent<Image>();
                if (_body != null) _guyBodyColor = _body.color;
            }
            if (_body != null) _body.color = isSpell ? SpellBodyColor : _guyBodyColor;

            SetSprite(ArtImage, skin?.Art != null ? skin.Art.Image : null);
            SetSprite(BorderImage, skin?.Border != null ? skin.Border.Frame : null);
        }

        /// <summary>
        /// The card prefab is generated (CardViewPrefabBuilder), so a prefab
        /// saved before KillGoldText existed has it unwired — and the stat
        /// would silently never render until someone re-ran the builder menu.
        /// Build the label on demand instead; a rebuilt prefab supplies its own
        /// and this never runs.
        /// </summary>
        Text EnsureKillGoldText()
        {
            if (KillGoldText != null) return KillGoldText;

            var go = new GameObject("KillGold", typeof(RectTransform), typeof(Text));
            var rect = (RectTransform)go.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = new Vector2(0.22f, 0.00f);
            rect.anchorMax = new Vector2(0.78f, 0.11f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 13;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = new Color(1f, 0.85f, 0.30f);
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;

            KillGoldText = text;
            return text;
        }

        /// <summary>The "SPELL" plate, built on demand like the bounty label so
        /// the generated prefab doesn't need rebuilding. Sits in the bottom
        /// strip, which a spell never uses (no attack, health or bounty).</summary>
        Text EnsureSpellLabel()
        {
            if (_spellLabel != null) return _spellLabel;

            var go = new GameObject("SpellLabel", typeof(RectTransform), typeof(Text));
            var rect = (RectTransform)go.transform;
            rect.SetParent(transform, false);
            rect.anchorMin = new Vector2(0.10f, 0.01f);
            rect.anchorMax = new Vector2(0.90f, 0.11f);
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;

            var text = go.GetComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            text.fontSize = 18;
            text.fontStyle = FontStyle.Bold;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = SpellLabelColor;
            text.horizontalOverflow = HorizontalWrapMode.Overflow;
            text.verticalOverflow = VerticalWrapMode.Overflow;
            text.raycastTarget = false;

            // Under the border frame (the prefab's last child), like the other text.
            if (BorderImage != null) go.transform.SetSiblingIndex(BorderImage.transform.GetSiblingIndex());

            _spellLabel = text;
            return text;
        }

        static void SetText(Text target, string value)
        {
            if (target == null) return;
            target.gameObject.SetActive(value != null);
            target.text = value ?? "";
        }

        static void SetSprite(Image target, Sprite sprite)
        {
            if (target == null) return;
            target.enabled = sprite != null;   // a sprite-less Image renders a white box
            target.sprite = sprite;
        }
    }
}
