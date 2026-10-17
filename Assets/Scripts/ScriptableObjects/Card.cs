using System.Collections.Generic;
using UnityEngine;

namespace Game.Cards {

    /// <summary>
    /// Base data shared by every card, authored as a ScriptableObject asset.
    /// This type is abstract: you never create a plain "card", only a concrete
    /// card type (Guy, Spell, ...). Add new card types by extending this class.
    ///
    /// NOTE: every concrete ScriptableObject class must live in a .cs file named
    /// exactly after the class (GuyCardDefinition.cs, ...). Unity binds saved
    /// .asset files to scripts by file name — a class hiding in a shared file
    /// deserializes as "Missing (Mono Script)" in the next session.
    /// </summary>
    public abstract class CardDefinition : ScriptableObject {

        [Header("Identity")]
        public string CardId;
        public string DisplayName;

        [Header("Costs")]
        public int EnergyCost;   // cost to play the card during a match
        public int GoldCost;     // cost to buy the card in the shop

        [Header("Info")]
        [TextArea] public string Description;
        public Rarity Rarity;

        [Header("Identity — who this card belongs to")]
        [Tooltip("Class identity. Which heroes this reaches depends on ArchetypeMatch below. " +
                 "Colorless counts as 'no class' — a purely-Colorless card (or one with no " +
                 "archetypes at all) is neutral and offered to every hero.")]
        public List<Archetype> Archetypes = new();

        [Tooltip("How the Archetypes above are read when deciding whose pool this card is in. " +
                 "All (the default) = the hero must have EVERY archetype listed, so a two-class " +
                 "card belongs to the one hero with that exact pair. Any = the hero needs just " +
                 "ONE of them, so a two-class card is shared by both classes. With a single " +
                 "archetype the two modes mean the same thing. Ignored entirely when Heroes is " +
                 "set (signing wins) or when the card is neutral.")]
        public ArchetypeMatch ArchetypeMatch = ArchetypeMatch.All;

        [Tooltip("Hero ids this card is signed to (e.g. 'oceanlord'). Signing is EXCLUSIVE and " +
                 "it WINS: only these heroes can ever be offered the card, and the Archetypes " +
                 "above are not consulted at all when deciding that. List several ids to share " +
                 "one card between specific heroes without going through a class — a card with " +
                 "no archetypes and heroes ['thief','berserker'] belongs to exactly those two. " +
                 "The archetypes still describe what the card IS, so conjure and pack filters " +
                 "keep reading them. Empty = not tied to any hero; the archetypes decide.")]
        public List<string> Heroes = new();

        [Tooltip("Creature/faction tribe(s), e.g. 'aquatic', 'dragon'. The tribe filter for " +
                 "conjures and future rules reads these.")]
        public List<string> Tribes = new();

        [Header("Meta")]
        [Tooltip("Free-form meta tags that aren't a class, hero, or tribe (e.g. 'classless', " +
                 "'starter'). Cosmetic parts and future rules can require these.")]
        public List<string> Tags = new();

        [Header("Conjure")]
        [Tooltip("Fires when this card is played (a guy entering a lane) or cast (a spell " +
                 "resolving). Count 0 = this card doesn't conjure.")]
        public ConjureSpec Conjure = new();

        /// <summary>True if playing/casting this card spawns cards in hand.</summary>
        public bool Conjures => Conjure != null && Conjure.Conjures;

        /// <summary>Tag for cards that only exist when something creates them
        /// (e.g. Clutter): never offered, dealt, or rolled at random.</summary>
        public const string TokenTag = "token";
        public bool IsToken => HasTag(TokenTag);

        /// <summary>
        /// Which sharing shape this card is, in the order eligibility is
        /// actually decided (see CardPoolRoller.ClassifyForPlayer): signing
        /// wins outright, then a card with no real class is universal, then
        /// the class count and the match mode settle it.
        /// </summary>
        public CardSharing Sharing {
            get {
                if (Heroes != null && Heroes.Count > 0) return CardSharing.Signed;
                int classes = 0;
                if (Archetypes != null) {
                    var seen = new List<Archetype>();
                    foreach (var a in Archetypes)
                        if (a != Archetype.Colorless && !seen.Contains(a)) seen.Add(a);
                    classes = seen.Count;
                }
                if (classes == 0) return CardSharing.Universal;
                if (classes == 1) return CardSharing.OneClass;
                return ArchetypeMatch == ArchetypeMatch.Any
                    ? CardSharing.CrossClass : CardSharing.HeroDefining;
            }
        }

        public bool HasTag(string tag) => Tags != null && Tags.Contains(tag);
        public bool HasTribe(string tribe) => Tribes != null && Tribes.Contains(tribe);
        public bool HasHero(string heroId) => Heroes != null && Heroes.Contains(heroId);
    }

    public enum Rarity {
        Common,
        Rare,
        Epic,
        Mythic,      // between Epic and Legendary; order matters (rarity filters compare it)
        Legendary,
    }

    public enum Archetype {
        Colorless,
        Tank,
        Bruiser,
        Assassin,
        Mage,
        Healer,
    }

    /// <summary>
    /// WHO a card is shared with, as one of five shapes. Every card is exactly
    /// one of these — signing is checked first, then whether it has a class at
    /// all, then how many and how they are read — so a filter can ask for any
    /// SET of shapes and they union, which "is archetypeMatch == Any?" could
    /// not do.
    ///
    /// Derived, never authored: it falls out of Heroes + Archetypes +
    /// ArchetypeMatch, which is why there is nothing here to keep in sync.
    /// </summary>
    public enum CardSharing {
        /// <summary>No real class: every hero can be offered it.</summary>
        Universal,
        /// <summary>One class: every hero with that class.</summary>
        OneClass,
        /// <summary>Two or more classes, read as Any: every hero with one of them.</summary>
        CrossClass,
        /// <summary>Two or more classes, read as All: only the hero holding the lot.</summary>
        HeroDefining,
        /// <summary>Signed to named heroes, which overrides its classes entirely.</summary>
        Signed,
    }

    /// <summary>
    /// How a card's archetype list is read when deciding which heroes may be
    /// offered it. All is the zero value, so every card baked before this
    /// existed keeps the behaviour it already had.
    ///
    /// Heroes have exactly two archetypes, so the two modes only differ on a
    /// card listing two or more: All makes it hero-defining (only the hero with
    /// that exact pair), Any makes it shared by every hero of either class.
    /// </summary>
    public enum ArchetypeMatch {
        /// <summary>The hero must have every archetype the card lists.</summary>
        All,
        /// <summary>The hero needs at least one of them.</summary>
        Any,
    }
}
