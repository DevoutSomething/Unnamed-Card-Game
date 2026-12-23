using System.Collections.Generic;
using UnityEngine;

namespace Game.Cards {

    /// <summary>
    /// The parts of a card an art can ask the game NOT to print, because they are
    /// painted into the picture or simply unwanted. A request, not a guarantee:
    /// CardView still prints attack and health in play, and any number that has
    /// moved away from the card's normal one (see CardView.Bind).
    /// </summary>
    [System.Flags]
    public enum CardPart {
        None = 0,
        Name = 1,
        Cost = 2,
        Rules = 4,
        Stats = 8,    // the whole bottom strip: attack, health, bounty, the SPELL plate
        Frame = 16,
    }

    /// <summary>
    /// A single artwork option for a specific card. A card can have many arts
    /// (base art, alternate arts, full-art versions, a hero's own version, ...).
    /// Tags let borders and layouts declare which arts they may combine with.
    ///
    /// Baked by CardPipeline from {cardId}__{artId}.png plus the optional matching
    /// entry in Assets/GameData/skins.json, which supplies everything below Unlock.
    /// An art only changes how a card LOOKS and what it is called; its rules always
    /// come from the CardDefinition.
    /// File name must match the class name — Unity binds .asset files by it.
    /// </summary>
    [CreateAssetMenu(menuName = "Cards/Skins/Art")]
    public class CardArt : ScriptableObject {

        /// <summary>The ArtId of a card's normal art.</summary>
        public const string BaseId = "base";

        public string ArtId;
        public string CardId;                 // the card this art belongs to
        public Sprite Image;                  // null = not drawn yet; the base art stands in
        public UnlockSource Unlock = UnlockSource.Default;

        [Tooltip("Free-form tags (e.g. 'holo', 'fullart'). Borders/layouts can require these.")]
        public List<string> Tags = new();

        [Tooltip("Set = this hero's version of the card, used automatically when they own it.")]
        public string HeroId;

        [Tooltip("What this version is called. Empty = the card's own name.")]
        public string DisplayName;

        [Tooltip("Flavor text, in italics under the card's rules.")]
        public string FlavorText;

        [Tooltip("Which CardLayout this art is drawn in. Empty = the default one.")]
        public string LayoutId;

        [Tooltip("What the game should not print on top of this art.")]
        public CardPart Hide;

        [Tooltip("The point kept in view when the picture is cropped to the layout's window. " +
                 "0,0 = top left, 1,1 = bottom right.")]
        public Vector2 Focus = new Vector2(0.5f, 0.5f);

        public bool HasTag(string tag) => Tags != null && Tags.Contains(tag);
    }
}
