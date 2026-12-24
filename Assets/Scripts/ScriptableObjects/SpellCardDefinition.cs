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
        [Tooltip("The target guy also moves: the caster picks an empty slot on their own side. Needs the " +
                 "FriendlyGuy target. In the JSON both together are spellTarget \"MoveFriendlyGuy\".")]
        public bool MoveTarget;

        [Header("Effects — every non-zero field applies, in this order")]
        public int DamageAmount;
        public int HealAmount;
        public int BuffAttack;
        public int BuffHealth;
        public int DrawCount;

        [Header("Tutor — search your deck")]
        [Tooltip("Cards the caster picks from their own deck into their hand (the deck is shuffled after). 0 = none.")]
        public int TutorCount;

        [Header("Destroy — kill the target guy outright")]
        [Tooltip("Destroys the target guy: no damage, so armour, dodge and health don't matter. " +
                 "Needs a guy target (AnyGuy / FriendlyGuy).")]
        public bool Destroy;
        [Tooltip("0 = any guy. N = only a guy whose CURRENT attack + health is below N " +
                 "(so 3 = a 1/1 or a 2/0); anything bigger can't be targeted.")]
        public int DestroyStatLimit;

        [Header("Life cost — paid on cast, on top of the energy")]
        [Tooltip("Health the caster loses when casting (a payment, not damage — like Blood Price).")]
        public int LifeCost;

        [Header("Sacrifice — paid on cast, on top of the energy")]
        [Tooltip("The caster also picks one of their own guys on the board, which dies before the spell " +
                 "does anything. It can't be the spell's own target. No guy = can't be cast.")]
        public bool SacrificeGuy;

        [Header("Summon — one guy in each of your lanes")]
        [Tooltip("Card id of the guy put into the first empty slot of each of the caster's lanes " +
                 "(e.g. 'hired_blade_01'); a full lane gets nothing. Blank = none.")]
        public string SummonEachLaneCardId;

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

        /// <summary>True if this spell moves its target to a slot the caster picks (Shadow
        /// Step). Only ever your own guy: the slots on offer are the caster's.</summary>
        public bool MovesTarget => MoveTarget && Target == SpellTarget.FriendlyGuy;

        /// <summary>Whether this spell may be aimed at a guy of this owner.</summary>
        public bool CanTargetGuyOf(int ownerId, int casterId) =>
            Target != SpellTarget.FriendlyGuy || ownerId == casterId;

        /// <summary>Can this spell's destroy be aimed at this guy? Always, unless a
        /// stat limit rules it out (current attack + health must be below it).
        /// Shared by the resolver (which refuses the cast) and the board (which
        /// only highlights guys it can hit), so the two never disagree.</summary>
        public bool CanDestroy(Game.Core.State.CardInstance guy) =>
            guy != null && (DestroyStatLimit <= 0 || guy.CurrentAttack + guy.CurrentHealth < DestroyStatLimit);

        /// <summary>True if this spell grants a keyword to its target.</summary>
        public bool GrantsAbility => !string.IsNullOrWhiteSpace(GrantAbilityId);

        /// <summary>True if this spell shuffles cards into the enemy's deck —
        /// the spell-side twin of the guys' Clutter ability.</summary>
        public bool AddsToEnemyDeck => EnemyDeckCardCount > 0 && !string.IsNullOrWhiteSpace(EnemyDeckCardId);
    }
}
