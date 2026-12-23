using System.Collections.Generic;
using Game.Core.Abilities;

namespace Game.Core.State {
    public class CardInstance {

        // Identifiers of the card instance
        public int InstanceId;
        public string DefinitionId;
        public int OwnerId;

        // Which art skin this copy uses (CardArt.ArtId). Null/empty = default art.
        // Kept as a string so this layer stays free of UnityEngine types.
        public string ArtId;
        //current card stats
        public int KillRewardGold;

        public int CurrentAttack;

        public int CurrentHealth;

        // Healing cap. Seeded from BaseHealth by CardFactory; permanent buffs
        // (growth/mending) raise it alongside CurrentHealth.
        public int MaxHealth;

        public int CurrentCost;

        // The +X/+X a StatsPerEnemyDeckCard ability (bulk) is currently giving this
        // copy, so it can be adjusted up or down as the enemy deck changes size.
        public int DeckSizeBonus;
        // Same idea for AttackPerEnemyHandCard (spite): the attack it's giving now,
        // tracked so it follows the enemy's hand size up and down.
        public int HandSizeBonus;
        // The attack this guy is getting right now from its owner's OTHER guys with
        // inspire (Guildmaster). Kept in step by ContinuousStats.
        public int InspireBonus;
        // What StatsMinusOwnHealth (lifebound, Looming Death) is really taking off
        // this copy right now, after the floor at 0 — so its stats without the
        // penalty are always Current/Max + these. Kept in step by ContinuousStats.
        public int LifePenaltyAttack;
        public int LifePenaltyHealth;
        // FrenzyUntilCombatEnd (Vengeful Revenant): the attack it has gained since the
        // last combat ended — above 0 it also has overkill — and the value of its
        // owner's HealthLosses it has already counted (-1 = hasn't looked yet).
        // Both kept by ContinuousStats.
        public int FrenzyBonus;
        public int HealthLossesSeen = -1;
        // Cost taken off by a ReduceCost ability (spellcheapen) while this sat in
        // its owner's hand — tracked so it can be handed back, exactly, if the
        // card returns to the deck: the discount only lives in the hand.
        public int HandDiscount;
        // How much the board's spell-cost auras are moving this SPELL's cost right
        // now: + for enemy spelltax (Silence Imp), - for your spellfocus (Arcane
        // Familiar), already clamped by the 0 floor. Kept in step as those guys come
        // and go (CommandResolver.SyncSpellAura); can be negative.
        public int SpellAuraApplied;
        public bool LastDamageWasCombatDamage;

        public int LastDamagerCardId = -1; // instance ID of the card that last damaged this card, or -1 if it was damaged by a non-card source (e.g. burn damage)

        // Permanent abilities, seeded from the definition by CardFactory (own copy,
        // so buffs can add/upgrade abilities per instance without touching the asset).
        public List<AbilityRef> Abilities = new();

        // Temporary/status markers applied during play (e.g. "Stunned"). For
        // permanent keyword abilities use Abilities above.
        public List<string> StatusEffects  = new();
    }
}
