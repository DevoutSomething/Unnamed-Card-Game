using System.Collections.Generic;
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
    ///
    /// Any part may be missing — a layout decides which parts exist and where they
    /// go, and an art can ask for some not to be printed. A label sitting on a
    /// backing plate (full arts) is that plate's CHILD, so the pair shows and hides
    /// together; see Show().
    /// </summary>
    public class CardView : MonoBehaviour
    {
        [Header("Wired by the layout prefab (CardViewPrefabBuilder)")]
        public Image ArtImage;
        public Image BorderImage;
        public Text NameText;
        [Tooltip("The card's real name, under a skin's own name.")]
        public Text OriginalNameText;
        public Text CostText;
        public Text DescriptionText;
        public Text AttackText;
        public Text HealthText;
        public Text KillGoldText;
        [Tooltip("The SPELL plate, in the strip a guy uses for attack and health.")]
        public Text SpellText;

        /// <summary>Spells get a violet body, so the two never read alike.</summary>
        static readonly Color SpellBodyColor = new Color(0.25f, 0.12f, 0.38f);
        static readonly Color HurtColor = Color.red;

        Image _body;
        Color _guyBodyColor;

        /// <summary>
        /// Fill the visuals. def may be null (unknown id — shows the raw id),
        /// inst may be null (previewing a definition outside a match), and any
        /// skin part may be null (that part just stays hidden).
        ///
        /// An art can hide parts, but never the truth: attack and health always
        /// show on the board, and a hidden number appears as soon as it differs
        /// from the card's normal one, because whatever is painted into the
        /// picture has just become wrong.
        /// </summary>
        public void Bind(CardDefinition def, CardInstance inst, CardSkin skin, bool inPlay = false)
        {
            skin ??= new CardSkin();
            var guy = def as GuyCardDefinition;
            bool isGuy = guy != null;

            Show(NameText, skin.Hides(CardPart.Name) ? null
                           : skin.NameFor(def) ?? inst?.DefinitionId ?? "???");
            Show(OriginalNameText, skin.Renames(def) && !skin.Hides(CardPart.Name) ? def.DisplayName : null);
            Show(DescriptionText, skin.Hides(CardPart.Rules) ? null : CardText.Face(def, inst, skin));

            int normalCost = def != null ? def.EnergyCost : 0;
            int cost = inst?.CurrentCost ?? normalCost;
            Show(CostText, !skin.Hides(CardPart.Cost) || cost != normalCost ? cost.ToString() : null);

            int attack = isGuy ? inst?.CurrentAttack ?? guy.BaseAttack : 0;
            int health = isGuy ? inst?.CurrentHealth ?? guy.BaseHealth : 0;
            bool strip = !skin.Hides(CardPart.Stats);
            bool stats = isGuy && (strip || inPlay || attack != guy.BaseAttack || health != guy.BaseHealth);
            Show(AttackText, stats ? attack.ToString() : null);
            Show(HealthText, stats ? health.ToString() : null);
            if (HealthText != null) HealthText.color = isGuy && health < guy.BaseHealth ? HurtColor : Color.white;

            int bounty = isGuy ? inst?.KillRewardGold ?? guy.KillRewardGold : 0;
            Show(KillGoldText, strip && bounty > 0 ? $"BOUNTY {bounty}" : null);
            bool isSpell = def is SpellCardDefinition;
            Show(SpellText, strip && isSpell ? "SPELL" : null);

            if (_body == null)
            {
                _body = GetComponent<Image>();
                if (_body != null) _guyBodyColor = _body.color;
            }
            if (_body != null) _body.color = isSpell ? SpellBodyColor : _guyBodyColor;

            if (ArtImage != null)
            {
                Rect window = ArtImage.rectTransform.rect;
                SetSprite(ArtImage, window.width > 0f && window.height > 0f
                    ? UiSprites.Crop(skin.Image, window.width / window.height, skin.Focus)
                    : skin.Image);
            }
            SetSprite(BorderImage, skin.Border != null && !skin.Hides(CardPart.Frame) ? skin.Border.Frame : null);
        }

        /// <summary>A card's real classes, in order. Colorless means "no class".</summary>
        public static List<Archetype> ClassesOf(CardDefinition def)
        {
            var classes = new List<Archetype>();
            if (def?.Archetypes == null) return classes;
            foreach (var a in def.Archetypes)
                if (a != Archetype.Colorless && !classes.Contains(a)) classes.Add(a);
            return classes;
        }

        /// <summary>Prints a label, or hides it (null). A label whose parent isn't
        /// the card itself sits on a plate, which goes with it.</summary>
        void Show(Text label, string value)
        {
            if (label == null) return;
            var parent = label.transform.parent;
            var shown = parent != null && parent != transform ? parent.gameObject : label.gameObject;
            shown.SetActive(value != null);
            label.text = value ?? "";
        }

        static void SetSprite(Image target, Sprite sprite)
        {
            if (target == null) return;
            target.enabled = sprite != null;   // a sprite-less Image renders a white box
            target.sprite = sprite;
        }
    }
}
