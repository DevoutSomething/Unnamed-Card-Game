using System.Collections.Generic;
using Game.Core.Abilities;
using Game.Core.Events;
using Game.Core.State;

namespace Game.Core.Server
{
    public static class CombatResolver
    {
        public static void Resolve(GameState state, List<GameEvent> events)
        {
            for (int laneIndex = 0; laneIndex < state.Lanes.Length; laneIndex++)
            {
                Lane lane = state.Lanes[laneIndex];

                // What the lanes before this one changed (a Guildmaster died, a hero
                // lost health) counts from here on.
                ContinuousStats.Sync(state, events);

                // Start-of-combat abilities (growth, heals, guy/hero damage)
                // fire before anyone swings, then their casualties are cleared.
                StartOfCombatPhase(state, lane, events);
                ProcessDeaths(state, lane, events);
                if (CheckGameEnd(state, events)) return;
                ContinuousStats.Sync(state, events);

                // The whole lane fights at once: every guy swings, THEN the dead
                // are cleared — nobody is gone before everyone has hit.
                ResolveLaneFight(state, lane, events);
                ProcessDeaths(state, lane, events);
                if (CheckGameEnd(state, events)) return;
            }

            ContinuousStats.EndCombat(state, events);   // "until the next combat is over"
        }

        // ------------------------------------------------------------------
        // Start-of-combat abilities
        // ------------------------------------------------------------------

        /// <summary>
        /// Fires StartOfCombat abilities for every living card in the lane, in
        /// deterministic order (P1 side then P2 side, front to back) and in three
        /// waves: permanent buffs, then heals, then damage — so a lane's healer
        /// always patches allies before enemy mages burn them down.
        /// </summary>
        private static void StartOfCombatPhase(GameState state, Lane lane, List<GameEvent> events)
        {
            foreach (var card in LivingLaneCards(lane))
            {
                int growth = AbilityRuntime.Sum(
                    card, AbilityTrigger.StartOfCombat, AbilityEffect.BuffStats, AbilityTarget.Self);
                MutationHelper.BuffStats(card, growth, events);
            }

            foreach (var card in LivingLaneCards(lane))
            {
                int heal = AbilityRuntime.Sum(
                    card, AbilityTrigger.StartOfCombat, AbilityEffect.Heal, AbilityTarget.AlliesInLane);
                if (heal <= 0) continue;

                foreach (var ally in lane.SublaneOf(card.OwnerId).Cards)
                {
                    if (ally.CurrentHealth > 0)
                        MutationHelper.HealCard(ally, heal, events);
                }
            }

            foreach (var card in LivingLaneCards(lane))
            {
                if (card.CurrentHealth <= 0) continue;   // may have died to an earlier caster

                // Guy damage: hits a random living enemy guy anywhere on the board.
                // Dealt as direct (spell-like) damage: no thorns, no kill gold.
                int guyDamage = AbilityRuntime.Sum(
                    card, AbilityTrigger.StartOfCombat, AbilityEffect.DealDamage, AbilityTarget.RandomEnemy);
                if (guyDamage > 0)
                {
                    var target = PickRandomLivingEnemy(state, card.OwnerId);
                    if (target != null)
                        MutationHelper.DealDirectDamage(target, guyDamage, card.InstanceId, events);
                }

                int heroDamage = AbilityRuntime.Sum(
                    card, AbilityTrigger.StartOfCombat, AbilityEffect.DealDamage, AbilityTarget.EnemyPlayer);
                if (heroDamage > 0)
                {
                    var victim = state.Players[1 - card.OwnerId];
                    int before = victim.Health;
                    MutationHelper.DealCombatDamageToPlayer(victim, heroDamage, events);
                    if (victim.Health < before)
                    {
                        MutationHelper.QueueHandChoices(state, card, AbilityTrigger.OnDamageHero, events);
                        CommandResolver.ApplyOwnerHeroHitEffects(state, card, events);
                    }
                }
            }
        }

        private static IEnumerable<CardInstance> LivingLaneCards(Lane lane)
        {
            foreach (var card in lane.P1.Slots)
                if (card != null && card.CurrentHealth > 0) yield return card;
            foreach (var card in lane.P2.Slots)
                if (card != null && card.CurrentHealth > 0) yield return card;
        }

        private static CardInstance PickRandomLivingEnemy(GameState state, int casterOwnerId)
        {
            var candidates = new List<CardInstance>();
            foreach (var lane in state.Lanes)
            {
                var enemySide = lane.OpposingSide(casterOwnerId);
                foreach (var card in enemySide.Slots)
                    if (card != null && card.CurrentHealth > 0)
                        candidates.Add(card);
            }
            return candidates.Count == 0 ? null : state.Rng.Pick(candidates);
        }

        // ------------------------------------------------------------------
        // Attack phases
        // ------------------------------------------------------------------

        /// <summary>
        /// One lane's fight, SIMULTANEOUS for the whole lane: front and back guys on
        /// both sides all swing before anyone is removed, so no seat and no row ever
        /// hits first. It runs in rounds (round 0 = everyone's first swing, round 1 =
        /// double tap's second...). Each round:
        ///   1. everyone still owed a swing picks their target from the lane as it
        ///      stands at the START of the round (front-most living enemy, the whole
        ///      lane for pierce, the hero if nothing's in the way / precision);
        ///   2. every swing lands (a guy already dropped to 0 this round still takes
        ///      the hit — it was standing when the round began);
        ///   3. thorns bounce back, all at once, after every swing has landed;
        ///   4. attack gained from the round (enrage, bloodlust) is added.
        /// A guy killed in round 0 still gets its round-0 swing; extra swings need it
        /// alive. Lifesteal pays out once at the end; the caller then clears the dead.
        /// </summary>
        private static void ResolveLaneFight(GameState state, Lane lane, List<GameEvent> events)
        {
            var attacks = new List<Attack>();
            foreach (var card in lane.P1.Slots)
                if (card != null && card.CurrentHealth > 0) attacks.Add(new Attack(state, lane.Position, card, lane.P2, events));
            foreach (var card in lane.P2.Slots)
                if (card != null && card.CurrentHealth > 0) attacks.Add(new Attack(state, lane.Position, card, lane.P1, events));

            int rounds = 0;
            foreach (var attack in attacks) rounds = System.Math.Max(rounds, attack.Swings);

            var thorns = new List<(CardInstance target, int amount, int sourceId)>();
            for (int round = 0; round < rounds; round++)
            {
                var swinging = new List<Attack>();
                var targets = new List<List<CardInstance>>();
                foreach (var attack in attacks)
                {
                    if (!attack.CanSwing(round)) continue;
                    swinging.Add(attack);
                    targets.Add(attack.PickTargets());   // all picked before any swing lands
                }

                int swingsFrom = events.Count;
                for (int i = 0; i < swinging.Count; i++)
                    swinging[i].Swing(targets[i], round, thorns);
                int swingsTo = events.Count;

                foreach (var (target, amount, sourceId) in thorns)
                    MutationHelper.DealDirectDamage(target, amount, sourceId, events);
                thorns.Clear();

                // Attack gained from this round lands after all of it, so a guy that
                // grows from a hit can't hit harder in the same round it grew in.
                foreach (var card in LivingLaneCards(lane))
                    MutationHelper.ApplyEnrage(card, CountHits(card, events, swingsFrom, swingsTo), events);
                foreach (var attack in swinging) attack.EndRound();
            }

            foreach (var attack in attacks) attack.Finish();
        }

        /// <summary>How many of a round's swings hurt this card, read off the events
        /// they emitted (a dodge or full armour emits no CardDamagedEvent).</summary>
        private static int CountHits(CardInstance card, List<GameEvent> events, int from, int to)
        {
            int hits = 0;
            for (int i = from; i < to; i++)
                if (events[i] is CardDamagedEvent hit && hit.CardInstanceId == card.InstanceId) hits++;
            return hits;
        }

        /// <summary>
        /// One card's attack: 1 + ExtraAttack swings. Precision swings go straight
        /// at the enemy player; pierce swings hit every living enemy guy in the lane;
        /// otherwise the front-most guy takes it, with overkill overflow spilling into
        /// the guys behind it and then the player. Rob steals gold scaled by any damage this attack deals to the
        /// player. Lifesteal heals the attacker for X per point of combat damage it
        /// dealt (guys + player), applied once in Finish so a surviving attacker is
        /// topped up but a corpse is not resurrected.
        /// </summary>
        private sealed class Attack
        {
            readonly GameState _state;
            readonly int _laneIndex;
            readonly CardInstance _attacker;
            readonly Sublane _foes;
            readonly List<GameEvent> _events;
            readonly Player _foe;
            readonly Player _owner;
            readonly bool _targetsPlayer;
            readonly bool _hitsWholeLane;
            readonly bool _overkill;
            readonly int _robPerDamage;
            readonly int _lifestealPerX;
            readonly int _bloodlustPerHit;

            // Combat damage this attack actually put on health pools (guys + player),
            // summed across every swing — the base lifesteal heals from.
            int _lifestealDamage;

            // _lifestealDamage as it stood when this round's swing began, so EndRound
            // can tell whether the swing hurt anything (a dodge or full armour doesn't).
            int _damageAtSwingStart;

            // This round's swing took health off the enemy hero.
            bool _hurtHero;

            public readonly int Swings;

            public Attack(GameState state, int laneIndex, CardInstance attacker, Sublane foes, List<GameEvent> events)
            {
                _state = state;
                _laneIndex = laneIndex;
                _attacker = attacker;
                _foes = foes;
                _events = events;
                _foe = state.Players[foes.PlayerId];
                _owner = state.Players[attacker.OwnerId];

                Swings = 1 + AbilityRuntime.Sum(
                    attacker, AbilityTrigger.Passive, AbilityEffect.ExtraAttack, AbilityTarget.Self);
                _targetsPlayer = AbilityRuntime.Sum(
                    attacker, AbilityTrigger.Passive, AbilityEffect.TargetPlayer, AbilityTarget.Self) > 0;
                _hitsWholeLane = AbilityRuntime.Sum(
                    attacker, AbilityTrigger.OnAttack, AbilityEffect.HitAllInLane, AbilityTarget.EnemiesInLane) > 0;
                _robPerDamage = AbilityRuntime.Sum(
                    attacker, AbilityTrigger.OnAttack, AbilityEffect.StealGold, AbilityTarget.Owner);
                // A frenzied guy has overkill for as long as the frenzy lasts.
                _overkill = attacker.FrenzyBonus > 0 || AbilityRuntime.Sum(
                    attacker, AbilityTrigger.OnAttack, AbilityEffect.Overkill, AbilityTarget.EnemyPlayer) > 0;
                _lifestealPerX = AbilityRuntime.Sum(
                    attacker, AbilityTrigger.OnAttack, AbilityEffect.LifeSteal, AbilityTarget.Self);
                _bloodlustPerHit = AbilityRuntime.Sum(
                    attacker, AbilityTrigger.OnAttack, AbilityEffect.BuffAttack, AbilityTarget.Self);
            }

            /// <summary>First swing always (even from a guy dropped this round); later swings only while alive.</summary>
            public bool CanSwing(int round) => round < Swings && (round == 0 || _attacker.CurrentHealth > 0);

            /// <summary>Who this swing hits, from the lane as it stands at the start of
            /// the round. Empty = the enemy hero (precision, or nothing in the way).</summary>
            public List<CardInstance> PickTargets()
            {
                var targets = new List<CardInstance>();
                if (_targetsPlayer) return targets;
                if (_hitsWholeLane)
                {
                    foreach (var card in _foes.Slots)
                        if (card != null && card.CurrentHealth > 0) targets.Add(card);
                    if (targets.Count > 0) return targets;
                    // empty lane: the normal face hit
                }
                var front = FindFrontMostCard(_foes);
                if (front != null) targets.Add(front);
                return targets;
            }

            public void Swing(List<CardInstance> targets, int round,
                              List<(CardInstance target, int amount, int sourceId)> thorns)
            {
                _damageAtSwingStart = _lifestealDamage;
                _hurtHero = false;
                if (targets.Count == 0)
                {
                    Announce(-1, _foe.Id, round);
                    HitPlayer(_attacker.CurrentAttack);
                    return;
                }

                Announce(_hitsWholeLane ? -1 : targets[0].InstanceId, -1, round);
                foreach (var target in targets)
                {
                    int healthBefore = target.CurrentHealth;
                    int overflow = MutationHelper.DealCombatDamage(target, _attacker, _state.Rng, _events, thorns);
                    _lifestealDamage += healthBefore - target.CurrentHealth;
                    if (_overkill && !_hitsWholeLane && overflow > 0)
                        CarryOverkill(target, overflow, thorns);
                }
            }

            /// <summary>
            /// Overkill: the excess goes on through the lane — into each living guy
            /// behind the one just killed, front to back, and whatever is still left
            /// after the last of them hits the enemy hero. Each guy it reaches takes
            /// it as this attacker's combat hit (its own armour, dodge and thorns
            /// apply, and a kill pays gold), so a dodge or armour can stop the chain.
            /// A guy already dropped earlier this round is skipped: it's dead, and the
            /// excess carries straight past it.
            /// </summary>
            void CarryOverkill(CardInstance through, int overflow,
                               List<(CardInstance target, int amount, int sourceId)> thorns)
            {
                int index = System.Array.IndexOf(_foes.Slots, through);
                for (int i = index + 1; index >= 0 && i < _foes.Slots.Length && overflow > 0; i++)
                {
                    var next = _foes.Slots[i];
                    if (next == null || next.CurrentHealth <= 0) continue;

                    _events.Add(new OverkillSpilledEvent(_attacker.InstanceId, through.InstanceId, next.InstanceId, -1, overflow));
                    int healthBefore = next.CurrentHealth;
                    overflow = MutationHelper.DealCombatDamage(next, _attacker, _state.Rng, _events, thorns, overflow);
                    _lifestealDamage += healthBefore - next.CurrentHealth;
                    through = next;
                }

                if (overflow <= 0) return;
                _events.Add(new OverkillSpilledEvent(_attacker.InstanceId, through.InstanceId, -1, _foe.Id, overflow));
                HitPlayer(overflow);   // HitPlayer also folds the overflow into lifesteal
            }

            /// <summary>
            /// What this round's swing earned, once the whole round has landed.
            /// Bloodlust: +X attack, permanently, for each swing that put damage on a
            /// guy or the hero — once per swing however many guys a pierce or an
            /// overkill chain reached, so a double tap can grow twice. Never onto a
            /// corpse (thorns this round may have killed it).
            /// Hero hits: recoil and spoils, once per swing that hurt the hero, even
            /// if the guy died swinging — it did deal the damage.
            /// </summary>
            public void EndRound()
            {
                if (_bloodlustPerHit > 0 && _lifestealDamage > _damageAtSwingStart && _attacker.CurrentHealth > 0)
                    MutationHelper.ApplyStatModifier(_attacker, _bloodlustPerHit, 0, _events);
                if (_hurtHero)
                    CommandResolver.ApplyOwnerHeroHitEffects(_state, _attacker, _events);
            }

            /// <summary>Lifesteal, once, after every round — and never onto a corpse.</summary>
            public void Finish()
            {
                if (_lifestealPerX > 0 && _lifestealDamage > 0 && _attacker.CurrentHealth > 0)
                    MutationHelper.HealCard(_attacker, _lifestealDamage * _lifestealPerX, _events);
            }

            // The swing itself, for the client's lunge (Wave = round: a round's swings
            // land together). A 0-attack guy doesn't visibly swing (and emits nothing).
            void Announce(int targetCardId, int targetPlayerId, int round)
            {
                if (_attacker.CurrentAttack > 0)
                    _events.Add(new CardAttackedEvent(_attacker.InstanceId, _laneIndex, targetCardId, targetPlayerId, round));
            }

            // Every point of combat damage this attack puts on the player also
            // triggers rob: steal damage * X gold (capped by the victim's purse).
            void HitPlayer(int damage)
            {
                int healthBefore = _foe.Health;
                MutationHelper.DealCombatDamageToPlayer(_foe, damage, _events);
                _lifestealDamage += healthBefore - _foe.Health;
                // "Whenever this deals damage to a hero" (the Trasher) — only on a real hit.
                if (_foe.Health < healthBefore)
                {
                    _hurtHero = true;
                    MutationHelper.QueueHandChoices(_state, _attacker, AbilityTrigger.OnDamageHero, _events);
                }
                if (_robPerDamage > 0 && damage > 0)
                    MutationHelper.StealGold(_owner, _foe, damage * _robPerDamage, _events);
            }
        }

        private static CardInstance FindFrontMostCard(Sublane sublane)
        {
            for (int i = 0; i < sublane.Slots.Length; i++)
            {
                var card = sublane.Slots[i];
                if (card != null && card.CurrentHealth > 0) return card;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // Deaths & game end
        // ------------------------------------------------------------------

        /// <summary>
        /// Sweeps one lane for guys sitting at 0 health from something that
        /// happened OUTSIDE combat — a lane's on-entry debuff, or its
        /// end-of-block hazard. Deliberately skips AwardDeathRewards: kill gold
        /// is for a guy killing a guy in combat, and a lane is neither.
        /// </summary>
        public static void ClearDeadInLane(Lane lane, List<GameEvent> events)
        {
            RemoveDeadCards(lane, lane.P1, events);
            RemoveDeadCards(lane, lane.P2, events);
        }

        private static void ProcessDeaths(GameState state, Lane lane, List<GameEvent> events)
        {
            // Rewards first for every death on both sides, while all dead cards
            // are still in their slots — in a mutual kill each killer must still
            // be findable for its bounty, no matter which sublane is swept first.
            AwardDeathRewards(state, lane.P1, events);
            AwardDeathRewards(state, lane.P2, events);
            RemoveDeadCards(lane, lane.P1, events);
            RemoveDeadCards(lane, lane.P2, events);
        }

        private static void AwardDeathRewards(GameState state, Sublane sublane, List<GameEvent> events)
        {
            foreach (CardInstance card in sublane.Slots)
            {
                if (card == null) continue;
                if (card.CurrentHealth > 0) continue;
                if (!card.LastDamageWasCombatDamage) continue;

                int opposingPlayerId = 1 - card.OwnerId;
                MutationHelper.GiveGold(state.Players[opposingPlayerId], card.KillRewardGold, events);

                // Bounty: the killer's own "gain gold on kill" ability.
                var killer = state.FindCardInLanes(card.LastDamagerCardId);
                if (killer != null)
                {
                    int bounty = AbilityRuntime.Sum(
                        killer,
                        AbilityTrigger.OnKill,
                        AbilityEffect.GainGold,
                        AbilityTarget.Owner);
                    MutationHelper.GiveGold(state.Players[killer.OwnerId], bounty, events);
                }
            }
        }

        private static void RemoveDeadCards(Lane lane, Sublane sublane, List<GameEvent> events)
        {
            for (int i = 0; i < sublane.Slots.Length; i++)
            {
                CardInstance card = sublane.Slots[i];
                if (card == null) continue;
                if (card.CurrentHealth > 0) continue;

                events.Add(new CardDiedEvent(
                    CardInstanceId: card.InstanceId,
                    LaneIndex: lane.Position,
                    SlotIndex: i,
                    KillerId: card.LastDamagerCardId));

                sublane.Slots[i] = null;
            }
        }

        /// <summary>
        /// Returns true if either player is at 0 health. Emits GameEndedEvent (once) with the winner.
        /// Simultaneous 0-0 reports winner -1 (a draw), though lane-by-lane resolution
        /// means lane order usually decides first.
        /// </summary>
        public static bool CheckGameEnd(GameState state, List<GameEvent> events)
        {
            bool p0Dead = state.Players[0].Health <= 0;
            bool p1Dead = state.Players[1].Health <= 0;

            if (!p0Dead && !p1Dead) return false;

            int winnerId = (p0Dead && p1Dead) ? -1 : (p0Dead ? 1 : 0);
            events.Add(new GameEndedEvent(winnerId));
            return true;
        }
    }
}
