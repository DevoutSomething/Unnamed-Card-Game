using UnityEngine;

namespace Game.Cards {

    /// <summary>What the caster must pick before a spell resolves.</summary>
    public enum SpellTarget {
        None,           // resolves immediately, nothing to pick
        AnyGuy,         // any living guy in a lane, either side
        FriendlyGuy,    // one of the caster's own guys
        AnyCharacter,   // any living guy, OR either player's hero
    }

    /// <summary>
    /// A one-shot spell: it resolves and is consumed, never occupying a lane
    /// slot the way a guy does, and it's only castable on a spell turn (a
    /// player's non-main action slot — see Rotation.IsMainActionSlot).
    ///
    /// Effects are additive fields rather than a scripting layer: every spell
    /// so far is some combination of "draw N / deal D / heal H / buff +A/+B",
    /// and all non-zero fields apply, so one card can do several things.
    /// File name must match the class name — Unity binds .asset files by it.
    /// </summary>
    [CreateAssetMenu(menuName = "Cards/Spell Card")]
    public class SpellCardDefinition : CardDefinition {

        [Header("Targeting")]
        public SpellTarget Target = SpellTarget.None;

        [Header("Effects — every non-zero field applies, in this order")]
        public int DamageAmount;
        public int HealAmount;
        public int BuffAttack;
        public int BuffHealth;
        public int DrawCount;

        [Header("Tutor — search your deck")]
        [Tooltip("Cards the caster picks from their own deck into their hand (the deck is shuffled after). 0 = none.")]
        public int TutorCount;

        [Header("Life cost — paid on cast, on top of the energy")]
        [Tooltip("Health the caster loses when casting (a payment, not damage — like Blood Price).")]
        public int LifeCost;

        [Header("Enemy deck — shuffle cards into the opponent's deck (Overfill)")]
        [Tooltip("Card id shuffled into the enemy's deck (e.g. 'clutter_01'). Blank = none.")]
        public string EnemyDeckCardId;
        [Tooltip("How many copies of EnemyDeckCardId are shuffled in. 0 = none.")]
        public int EnemyDeckCardCount;

        [Header("Grant — gives the target guy a keyword ability")]
        [Tooltip("Ability id to grant to the target guy (e.g. 'lifesteal', 'overkill'). " +
                 "Blank = grant nothing. The target must be a guy, not a hero.")]
        public string GrantAbilityId;
        [Tooltip("Magnitude X of the granted ability (e.g. lifesteal 1).")]
        public int GrantAbilityX = 1;

        public bool NeedsTarget => Target != SpellTarget.None;

        /// <summary>True if this spell grants a keyword to its target.</summary>
        public bool GrantsAbility => !string.IsNullOrWhiteSpace(GrantAbilityId);

        /// <summary>True if this spell shuffles cards into the enemy's deck —
        /// the spell-side twin of the guys' Clutter ability.</summary>
        public bool AddsToEnemyDeck => EnemyDeckCardCount > 0 && !string.IsNullOrWhiteSpace(EnemyDeckCardId);
    }
}
