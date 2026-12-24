using System;

namespace Game.Core.Abilities
{
    /// <summary>When an ability fires.</summary>
    public enum AbilityTrigger
    {
        Passive,        // always on (checked when relevant, e.g. damage reduction)
        OnPlay,         // when the card enters a lane
        OnDamaged,      // when this card takes damage. Defend and enrage: ANY damage; thorns and dodge: combat hits only
        OnAttack,       // when this card deals combat damage
        OnKill,         // when this card kills another card
        OnDeath,        // when this card dies
        OnHealed,       // when this card actually recovers health
        StartOfCombat,  // when combat phase beings, prior to attacks
        AfterCombat,    // right after each combat, for BOTH players at once (CommandResolver.ApplyAfterCombatEffects): gold, growth, regen, bleed...
        EndOfTurn, // when the owner's action slot ends
        OnDamageHero,   // whenever this card deals damage to the enemy hero (attacks or abilities)
        DrawStep,       // the regular draw in the draw step at the top of each stretch (CommandResolver.DrawStep) — e.g. Study Habit's extra card
        OnSpellCastInHand, // the owner casts a spell while this card sits in their HAND (Spellbound Colossus)
        OnEnemyGuyPlayed, // the opponent played a guy from hand while this is on the board (Skittish Cutthroat)
        OnOwnerLoseHealth, // each separate time the owner loses health, damage or payment, while this is on the board (Vengeful Revenant)
    }

    /// <summary>What an ability does. Magnitude comes from AbilityRef.X.</summary>
    public enum AbilityEffect
    {
        ReduceDamage,   // take X less damage, whatever deals it (defend)
        DealDamage,     // deal X damage to the target
        Heal,          // restore X health to the target
        LifeSteal,      // the attacker's OWNER heals for X per point of combat damage it deals (lifesteal)
        LoseHealth,    // lose X player health (blood price)
        BuffAttack,    //increase targets attack by X
        BuffHealth,    //increase targets health by X
        BuffStats,      // +X attack AND +X health (growth)
        GainGold,       // gain X gold
        StealGold,      // steal gold from the enemy player, scaled by damage dealt to them (rob)
        DrawCard,      // draw x cards from owners deck to hand
        HitAllInLane,   // this card's attacks hit every enemy guy in the lane (pierce)
        Overkill,       // excess attack damage carries on to the guy behind, then the enemy player
        ExtraAttack,    // this card attacks X extra times (double tap)
        TargetPlayer,   // this card attacks the enemy player directly, ignoring blockers (precision)
        ApplyStatus,    // add StatusId to the target's StatusEffects
        Instakill,      // any nonzero combat damage this card deals is lethal (instakill)
        GainEnergy,     // raise the owner's energy-per-turn cap by X (augments)
        AddCardToDeck,  // shuffle X fresh copies of CardId into the target player's deck (clutter)
        ForceTopDeck,   // the target player must choose X cards from hand to put on top of their deck (trash_top)
        ForceBottomDeck, // the target player must choose X cards from hand to put on the bottom of their deck (trash_bottom)
        ForceDiscard,   // the target player must choose X cards from hand to discard (discard)
        StatsPerEnemyDeckCard, // +X/+X for every card in the enemy's deck, kept in step as it changes (bulk)
        PlaceCardOnEnemyBoard, // the owner puts X fresh copies of CardId into empty slots of their choice on the enemy's side (rubble)
        AttackPerEnemyHandCard, // +X attack for every card in the enemy's hand, kept in step as it changes (spite)
        DodgeDamage,    // X in TENS OF PERCENT: chance to avoid an incoming combat hit entirely (dodge)
        ReduceCost,     // this card costs X less, floor 0; a hand-only discount, undone if it goes back to the deck (spellcheapen)
        IncreaseEnemySpellCost, // while this guy is on the board, the enemy's spells cost X more; stacks, kept in step (spelltax)
        ReduceFriendlySpellCost, // while this guy is on the board, its owner's spells cost X less, floor 0; stacks (spellfocus)
        MoveToRandomSlot, // jump to a random other empty slot on its own side; X is unused (restless)
        DrawCardPayLife, // draw X cards, losing life equal to each one's cost (darkpact)
        StatsMinusOwnHealth, // -X/-X for each health its owner has, kept in step as it changes; 0 health = dead (lifebound)
        FrenzyUntilCombatEnd, // +X attack and overkill until the next combat is over; stacks (frenzy)
        BoostPackOdds,  // the owner's packs: every rarity above a slot's lowest is X% more likely, paid for by the lowest (packluck, augments)
    }

    /// <summary>Who an ability affects.</summary>
    public enum AbilityTarget
    {
        Self,
        Attacker,       // the card that damaged this one
        Killer,
        Owner,          // this card's player
        EnemyPlayer,
        AlliesInLane,
        EnemiesInLane,
        RandomEnemy,
        OwnedGuys,      // every guy the owner controls, anywhere on the board —
                        // including ones played later (augments). On a guy
                        // (inspire) it means the OTHER ones, while it lives.
        BothPlayers,    // the owner AND the enemy, each on their own (Stone Warden's entomb)
    }

    /// <summary>
    /// The rules for one ability keyword (e.g. "armored"). Authored in
    /// Assets/GameData/abilities.json — a plain class (no UnityEngine) so the
    /// server can load the same JSON without Unity. Cards attach abilities via
    /// AbilityRef, which adds the magnitude X.
    /// </summary>
    public class AbilityDefinition
    {
        public string AbilityId;
        public string DisplayName;
        public string DescriptionTemplate;   // "{X}" is replaced with the magnitude
        public AbilityTrigger Trigger;
        public AbilityEffect Effect;
        public AbilityTarget Target;
        public string StatusId;              // only for Effect == ApplyStatus
        public string CardId;                // only for Effect == AddCardToDeck / PlaceCardOnEnemyBoard

        /// <summary>What it does at this size: {X} is the number, and "card(s)"
        /// becomes "card" or "cards" to match it.</summary>
        public string Describe(int x) =>
            string.IsNullOrEmpty(DescriptionTemplate) ? DisplayName
                : DescriptionTemplate.Replace("{X}", x.ToString()).Replace("(s)", x == 1 ? "" : "s");
    }

    /// <summary>
    /// One ability attached to a card: which keyword + how big. Serializable so
    /// it appears in the Unity Inspector and in card JSON as {"id": "...", "x": n}.
    /// </summary>
    [Serializable]
    public class AbilityRef
    {
        public string Id;
        public int X = 1;

        public AbilityRef Clone() => new AbilityRef { Id = Id, X = X };
    }
}
