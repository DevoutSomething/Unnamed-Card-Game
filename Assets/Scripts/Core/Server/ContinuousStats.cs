using System;
using System.Collections.Generic;
using Game.Core.Abilities;
using Game.Core.Events;
using Game.Core.State;

namespace Game.Core.Server
{
    /// <summary>
    /// "Always true" stat rules that have to follow the board as it changes:
    ///   - inspire (Passive BuffAttack OwnedGuys, Guildmaster): your OTHER guys on
    ///     the board get +X attack while this lives; every copy counts;
    ///   - lifebound (Passive StatsMinusOwnHealth Self, Looming Death): -X/-X for
    ///     each health its owner has right now;
    ///   - frenzy (OnOwnerLoseHealth FrenzyUntilCombatEnd Self, Vengeful Revenant):
    ///     +X attack for each separate time its owner lost health, and overkill,
    ///     until the next combat is over.
    ///
    /// Runs after every command (CommandResolver.ApplyContinuousEffects) and before
    /// each lane of a combat (CombatResolver.Resolve), so a hero hit in lane 1
    /// already counts in lane 2. Never in the middle of a lane's fight: that is
    /// simultaneous, and a stat moving between two swings would favour a seat.
    /// </summary>
    public static class ContinuousStats
    {
        public static void Sync(GameState state, List<GameEvent> events)
        {
            foreach (var player in state.Players)
            {
                int inspireTotal = 0;
                foreach (var lane in state.Lanes)
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                        if (card.CurrentHealth > 0) inspireTotal += InspireOf(card);

                foreach (var lane in state.Lanes)
                {
                    bool someoneDied = false;
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                    {
                        // "Other" guys: a guy never counts its own inspire.
                        if (card.CurrentHealth > 0)
                        {
                            SyncInspire(card, inspireTotal - InspireOf(card), events);
                            SyncFrenzy(card, player.HealthLosses, events);
                        }
                        someoneDied |= SyncLifebound(card, player.Health, onBoard: true, events);
                    }
                    // No fight killed it, so no kill gold (ClearDeadInLane's contract).
                    if (someoneDied) CombatResolver.ClearDeadInLane(lane, events);
                }

                foreach (var card in player.cardsInHand)
                {
                    // In hand it only shows what the card would be; 0 health is fine there.
                    SyncLifebound(card, player.Health, onBoard: false, events);
                    // Frenzy counts from the moment it's played, its own Blood Price included.
                    card.HealthLossesSeen = player.HealthLosses;
                }
            }
        }

        /// <summary>A whole combat is over: frenzy wears off, including anything
        /// lost in the last lanes that it never got to use.</summary>
        public static void EndCombat(GameState state, List<GameEvent> events)
        {
            foreach (var player in state.Players)
                foreach (var lane in state.Lanes)
                    foreach (var card in lane.SublaneOf(player.Id).Cards)
                    {
                        card.HealthLossesSeen = player.HealthLosses;
                        if (card.FrenzyBonus <= 0) continue;
                        MutationHelper.RemoveStatModifier(card, card.FrenzyBonus, 0, events);
                        card.FrenzyBonus = 0;
                    }
        }

        private static void SyncFrenzy(CardInstance card, int healthLosses, List<GameEvent> events)
        {
            // Never in a hand (summoned, or placed by the enemy): starts counting now.
            int fresh = card.HealthLossesSeen < 0 ? 0 : healthLosses - card.HealthLossesSeen;
            card.HealthLossesSeen = healthLosses;
            if (fresh <= 0) return;

            int gain = fresh * AbilityRuntime.Sum(
                card, AbilityTrigger.OnOwnerLoseHealth, AbilityEffect.FrenzyUntilCombatEnd, AbilityTarget.Self);
            if (gain <= 0) return;
            MutationHelper.ApplyStatModifier(card, gain, 0, events);
            card.FrenzyBonus += gain;
        }

        private static int InspireOf(CardInstance card) => AbilityRuntime.Sum(
            card, AbilityTrigger.Passive, AbilityEffect.BuffAttack, AbilityTarget.OwnedGuys);

        private static void SyncInspire(CardInstance card, int want, List<GameEvent> events)
        {
            int delta = want - card.InspireBonus;
            if (delta > 0) MutationHelper.ApplyStatModifier(card, delta, 0, events);
            else if (delta < 0) MutationHelper.RemoveStatModifier(card, -delta, 0, events);
            card.InspireBonus = want;
        }

        /// <summary>
        /// Puts a card at (its stats without the penalty) - X per point of
        /// <paramref name="ownerHealth"/>. Recomputed from scratch, NOT by adding
        /// deltas, because the floor at 0 makes deltas lossy: a 20/20 at 30 health
        /// sits at 0, and at 12 health it must be exactly 8. LifePenaltyAttack/Health
        /// record what was really taken off. Damage already on the guy stays on it.
        /// Returns true if it's on the board with no health left, so the caller sweeps it.
        /// </summary>
        private static bool SyncLifebound(CardInstance card, int ownerHealth, bool onBoard, List<GameEvent> events)
        {
            int per = AbilityRuntime.Sum(
                card, AbilityTrigger.Passive, AbilityEffect.StatsMinusOwnHealth, AbilityTarget.Self);
            if (per <= 0) return false;
            // Already dead: its owner losing health must never bring it back.
            if (onBoard && card.CurrentHealth <= 0) return true;

            int penalty = per * Math.Max(0, ownerHealth);
            int attackBefore = card.CurrentAttack;
            int healthBefore = card.CurrentHealth;
            int attackWithout = card.CurrentAttack + card.LifePenaltyAttack;
            int maxWithout = card.MaxHealth + card.LifePenaltyHealth;
            int damage = card.MaxHealth - card.CurrentHealth;

            card.CurrentAttack = Math.Max(0, attackWithout - penalty);
            card.MaxHealth = Math.Max(0, maxWithout - penalty);
            card.CurrentHealth = Math.Max(0, card.MaxHealth - damage);
            card.LifePenaltyAttack = attackWithout - card.CurrentAttack;
            card.LifePenaltyHealth = maxWithout - card.MaxHealth;

            if (card.CurrentAttack != attackBefore || card.CurrentHealth != healthBefore)
                events.Add(new CardBuffedEvent(
                    card.InstanceId, card.CurrentAttack - attackBefore, card.CurrentHealth - healthBefore));

            if (!onBoard || card.CurrentHealth > 0) return false;
            card.LastDamageWasCombatDamage = false;
            card.LastDamagerCardId = -1;
            return true;
        }
    }
}
