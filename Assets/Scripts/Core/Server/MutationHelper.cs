using System;
using System.Collections.Generic;
using Game.Core.Abilities;
using Game.Core.Events;
using Game.Core.State;

namespace Game.Core.Server
{
    public static class MutationHelper
    {
        // ------------------------------------------------- easily changeable
        /// <summary>What one point of the dodge keyword's X is worth, as a percentage.
        /// X is in TENS OF PERCENT so it stays in the 1-10 band the costing model is
        /// tuned for — at a raw percent the cost curve's quadratic ramp is unusable
        /// (dodge:100 would price in the thousands). So dodge:3 = 30%, dodge:10 = 100%.</summary>
        public const int DodgePercentPerX = 10;

        /// <summary>
        /// What's left of some damage once the guy's armour (the defend keyword,
        /// which stacks by X) has eaten its share; never below 0. Every point of
        /// damage a guy can take goes through here, whether an attack, a spell, a
        /// lane hazard or thorns deals it, so armour can't miss a source.
        /// </summary>
        private static int AfterArmour(CardInstance card, int damage) =>
            Math.Max(0, damage - AbilityRuntime.Sum(
                card, AbilityTrigger.OnDamaged, AbilityEffect.ReduceDamage, AbilityTarget.Self));

        /// <summary>
        /// An attacker hits a card. Applies defend/armor reduction and thorns
        /// retaliation. Returns the overkill overflow — damage beyond what the
        /// target's remaining health absorbed (0 unless the hit was lethal);
        /// the caller decides what to do with it.
        /// <paramref name="deferredThorns"/>: when given, thorns is queued there
        /// instead of dealt now — combat collects a round's reflections and deals
        /// them after every swing has landed, so the order swings are applied in
        /// never matters. Enrage is left to that caller too, for the same reason.
        /// <paramref name="amount"/>: the damage before armour; null = the
        /// attacker's attack. Overkill passes the excess it carries onto the next
        /// guy — still the attacker's combat hit (armour, dodge, thorns, kill gold).
        /// </summary>
        public static int DealCombatDamage(
            CardInstance damagedCard,
            CardInstance attackingCard,
            Game.Core.Util.GameRng rng,
            List<GameEvent> events,
            List<(CardInstance target, int amount, int sourceId)> deferredThorns = null,
            int? amount = null)
        {
            int incomingDamage = AfterArmour(damagedCard, amount ?? attackingCard.CurrentAttack);

            if (incomingDamage == 0)
            {
                return 0;
            }

            // Dodge: a chance to avoid the hit outright. Rolled only once the hit
            // would actually land, so a 0-attack swing or one armour already ate
            // doesn't burn a roll (or pop "DODGED" over a hit that couldn't hurt).
            //
            // Rolling BEFORE the damage lands means a dodged attack also reflects no
            // thorns and carries no overkill — you weren't hit, so nothing that keys
            // off being hit happens. Same shape as the full-armour path above.
            int dodge = AbilityRuntime.Sum(
                damagedCard, AbilityTrigger.OnDamaged, AbilityEffect.DodgeDamage, AbilityTarget.Self);
            if (dodge > 0 && rng != null)
            {
                // Stacks additively and clamps: dodge:10 is flat immunity to guys.
                double chance = Math.Min(1.0, dodge * DodgePercentPerX / 100.0);
                if (rng.Chance(chance))
                {
                    events.Add(new CardDodgedEvent(
                        damagedCard.InstanceId, attackingCard.InstanceId, incomingDamage));
                    return 0;
                }
            }

            int healthBefore = damagedCard.CurrentHealth;
            int healthAfter = Math.Max(0, healthBefore - incomingDamage);

            // Instakill: any nonzero combat damage from this attacker is lethal,
            // regardless of how much health the target had left.
            bool instakill = AbilityRuntime.Sum(
                attackingCard, AbilityTrigger.OnAttack, AbilityEffect.Instakill, AbilityTarget.EnemiesInLane) > 0;
            if (instakill)
            {
                healthAfter = 0;
            }

            damagedCard.CurrentHealth = healthAfter;
            damagedCard.LastDamageWasCombatDamage = true;
            damagedCard.LastDamagerCardId = attackingCard.InstanceId;

            events.Add(new CardDamagedEvent(
                damagedCard.InstanceId,
                healthBefore - healthAfter,
                damagedCard.CurrentHealth));

            if (deferredThorns == null) ApplyEnrage(damagedCard, 1, events);

            // Thorns: reflect damage at the attacker. Dealt as direct (non-combat)
            // damage so it can't trigger thorns back and loop forever, and so a
            // thorns kill grants no kill-reward gold (gold is for combat kills).
            int thorns = AbilityRuntime.Sum(
                damagedCard, AbilityTrigger.OnDamaged, AbilityEffect.DealDamage, AbilityTarget.Attacker);
            if (thorns > 0)
            {
                if (deferredThorns != null) deferredThorns.Add((attackingCard, thorns, damagedCard.InstanceId));
                else DealDirectDamage(attackingCard, thorns, damagedCard.InstanceId, events);
            }

            return Math.Max(0, incomingDamage - healthBefore);
        }

        /// <summary>
        /// Enrage (Slumbering Giant): +X attack, permanently, for each hit that got
        /// through — combat or not. Never onto a corpse. A combat round calls this
        /// once its swings have all landed (CombatResolver.ResolveLaneFight), so a
        /// guy can't hit harder in the same round it was hurt in.
        /// </summary>
        public static void ApplyEnrage(CardInstance card, int hits, List<GameEvent> events)
        {
            if (card == null || hits <= 0 || card.CurrentHealth <= 0) return;

            int enrage = AbilityRuntime.Sum(
                card, AbilityTrigger.OnDamaged, AbilityEffect.BuffAttack, AbilityTarget.Self);
            if (enrage > 0) ApplyStatModifier(card, enrage * hits, 0, events);
        }

        /// <summary>
        /// Destroys a guy outright (a destroy spell): health straight to 0, no
        /// damage dealt — so no armour, no dodge, no damage event, no "when
        /// damaged" reaction. The caller's dead-sweep removes it and emits the
        /// CardDiedEvent. Counts as non-combat, so it pays no kill gold.
        /// </summary>
        public static void DestroyCard(CardInstance target, int sourceInstanceId)
        {
            if (target == null || target.CurrentHealth <= 0) return;
            target.CurrentHealth = 0;
            target.LastDamageWasCombatDamage = false;
            target.LastDamagerCardId = sourceInstanceId;
        }

        /// <summary>
        /// Non-combat damage (thorns, spells, lane hazards). Armour takes its share
        /// here exactly as it does in a fight, and a hit it eats whole never
        /// happened: no event, no enrage. It does not count as combat damage, so it
        /// never awards kill gold, can't be dodged and sets off no thorns.
        /// </summary>
        public static void DealDirectDamage(
            CardInstance target,
            int amount,
            int sourceInstanceId,
            List<GameEvent> events)
        {
            // A corpse's death attribution is frozen: a card killed in the
            // simultaneous swing still counterattacks, and the thorns it takes
            // back must not overwrite who combat-killed it (kill gold + bounty).
            if (target.CurrentHealth <= 0) return;

            amount = AfterArmour(target, amount);
            if (amount <= 0) return;

            target.CurrentHealth = Math.Max(0, target.CurrentHealth - amount);
            target.LastDamageWasCombatDamage = false;
            target.LastDamagerCardId = sourceInstanceId;

            events.Add(new CardDamagedEvent(target.InstanceId, amount, target.CurrentHealth));

            ApplyEnrage(target, 1, events);
        }

        /// <summary>
        /// Restore health, capped at MaxHealth. Emits CardHealedEvent only when
        /// health actually changes, then fires the card's OnHealed abilities
        /// (mending). Returns the amount actually healed.
        /// </summary>
        public static int HealCard(CardInstance card, int amount, List<GameEvent> events)
        {
            if (card == null || amount <= 0) return 0;

            int healed = Math.Min(amount, card.MaxHealth - card.CurrentHealth);
            if (healed <= 0) return 0;

            card.CurrentHealth += healed;
            events.Add(new CardHealedEvent(card.InstanceId, healed, card.CurrentHealth));

            int mend = AbilityRuntime.Sum(
                card, AbilityTrigger.OnHealed, AbilityEffect.BuffStats, AbilityTarget.Self);
            if (mend > 0)
            {
                BuffStats(card, mend, events);
            }

            return healed;
        }

        /// <summary>
        /// Permanent +X/+X. Raises MaxHealth alongside CurrentHealth so the buff
        /// also grows the healable room.
        /// </summary>
        public static void BuffStats(CardInstance card, int amount, List<GameEvent> events)
        {
            if (card == null || amount <= 0) return;

            card.CurrentAttack += amount;
            card.MaxHealth += amount;
            card.CurrentHealth += amount;

            events.Add(new CardBuffedEvent(card.InstanceId, amount, amount));
        }

        /// <summary>
        /// Grants a keyword ability to a single guy instance (e.g. a spell that
        /// gives its target lifesteal). Merges into an existing copy by taking the
        /// larger X, so a guy never carries the same ability twice; a grant that
        /// wouldn't make the guy any stronger is a no-op. The instance carries its
        /// own ability list (CardFactory copies it from the definition), so this
        /// only affects this one guy, never the card asset.
        /// </summary>
        public static void GrantAbility(CardInstance card, string abilityId, int x, List<GameEvent> events)
        {
            if (card == null || string.IsNullOrWhiteSpace(abilityId)) return;
            if (x < 1) x = 1;

            var existing = card.Abilities.Find(a => a != null && a.Id == abilityId);
            if (existing != null)
            {
                if (x <= existing.X) return;   // already at least this strong
                existing.X = x;
            }
            else
            {
                card.Abilities.Add(new AbilityRef { Id = abilityId, X = x });
            }

            events.Add(new CardGainedAbilityEvent(card.InstanceId, abilityId, x));
        }

        /// <summary>
        /// A permanent, asymmetric, possibly-NEGATIVE stat change — what lane
        /// modifiers apply on entry. Differs from BuffStats in three ways that
        /// matter: attack and health move independently (+0/+2), negatives are
        /// allowed, and MaxHealth moves with CurrentHealth so a debuff can't
        /// simply be healed off.
        ///
        /// A guy reduced to 0 health is LEFT at 0 for the caller to sweep (see
        /// CombatResolver.ClearDeadInLane) rather than dying here: nothing
        /// killed it in combat, so it must not pay out kill gold.
        /// </summary>
        public static void ApplyStatModifier(
            CardInstance card, int attackDelta, int healthDelta, List<GameEvent> events)
        {
            if (card == null || (attackDelta == 0 && healthDelta == 0)) return;

            int attackBefore = card.CurrentAttack;
            int healthBefore = card.CurrentHealth;

            card.CurrentAttack = Math.Max(0, card.CurrentAttack + attackDelta);
            card.MaxHealth = Math.Max(1, card.MaxHealth + healthDelta);
            card.CurrentHealth = Math.Max(0, card.CurrentHealth + healthDelta);

            events.Add(new CardBuffedEvent(
                card.InstanceId,
                card.CurrentAttack - attackBefore,
                card.CurrentHealth - healthBefore));
        }

        /// <summary>
        /// Takes a modifier ApplyStatModifier granted back off — a lane losing its
        /// effect. Attack simply reverses. Health follows the usual aura rule
        /// instead: MaxHealth drops by the bonus and current health is only
        /// trimmed down to fit, so losing a bonus never deals damage and can't
        /// kill a hurt guy. A lifted DEBUFF (negative healthDelta) hands back the
        /// health it took.
        /// </summary>
        public static void RemoveStatModifier(
            CardInstance card, int attackDelta, int healthDelta, List<GameEvent> events)
        {
            if (card == null || (attackDelta == 0 && healthDelta == 0)) return;

            int attackBefore = card.CurrentAttack;
            int healthBefore = card.CurrentHealth;

            card.CurrentAttack = Math.Max(0, card.CurrentAttack - attackDelta);
            card.MaxHealth = Math.Max(1, card.MaxHealth - healthDelta);
            if (healthDelta < 0) card.CurrentHealth -= healthDelta;   // the debuff's lost health comes back
            card.CurrentHealth = Math.Min(card.CurrentHealth, card.MaxHealth);

            events.Add(new CardBuffedEvent(
                card.InstanceId,
                card.CurrentAttack - attackBefore,
                card.CurrentHealth - healthBefore));
        }

        /// <summary>
        /// Queues the hand choices a card's <paramref name="trigger"/> abilities
        /// force: ForceDiscard / ForceTopDeck / ForceBottomDeck aimed at the
        /// EnemyPlayer (the source's opponent), the Owner (a self-cost) or
        /// BothPlayers (each owes it — Stone Warden). The player then has to
        /// pick the cards themselves (ChooseHandCardCommand). Shared by every
        /// trigger — OnPlay (Discard), OnDamageHero (the Trasher's trash) — so a
        /// new card only needs a new abilities.json entry.
        /// </summary>
        public static void QueueHandChoices(GameState state, CardInstance source, AbilityTrigger trigger,
                                            List<GameEvent> events)
        {
            if (source == null) return;
            foreach (var target in new[] { AbilityTarget.EnemyPlayer, AbilityTarget.Owner })
            {
                // "Both players" lands on each side as if it were aimed at them alone.
                int discards = AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceDiscard, target)
                             + AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceDiscard, AbilityTarget.BothPlayers);
                int topDecks = AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceTopDeck, target)
                             + AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceTopDeck, AbilityTarget.BothPlayers);
                int bottomDecks = AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceBottomDeck, target)
                                + AbilityRuntime.Sum(source, trigger, AbilityEffect.ForceBottomDeck, AbilityTarget.BothPlayers);
                if (discards <= 0 && topDecks <= 0 && bottomDecks <= 0) continue;

                var player = state.Players[target == AbilityTarget.Owner ? source.OwnerId : 1 - source.OwnerId];
                if (player.cardsInHand.Count == 0) continue;   // nothing to choose from
                // The clock starts when choices first become owed (more piling on
                // doesn't extend it).
                if (!player.HasPendingHandChoice)
                    player.HandChoiceDeadlineUtc = DateTime.UtcNow.AddSeconds(CommandResolver.HandChoiceTimeLimitSeconds);
                player.PendingDiscards += discards;
                player.PendingTopDecks += topDecks;
                player.PendingBottomDecks += bottomDecks;
                TrimHandChoices(player);
                events.Add(new HandChoiceRequiredEvent(
                    player.Id, player.PendingDiscards, player.PendingTopDecks, player.PendingBottomDecks));
            }
        }

        /// <summary>Owed hand choices can never exceed the cards in hand — trimmed
        /// in resolution order (discards, then top, then bottom), so an emptying
        /// hand never leaves the player stuck owing a choice they can't make.</summary>
        public static void TrimHandChoices(Player player)
        {
            int room = player.cardsInHand.Count;
            player.PendingDiscards = Math.Min(player.PendingDiscards, room);
            room -= player.PendingDiscards;
            player.PendingTopDecks = Math.Min(player.PendingTopDecks, room);
            room -= player.PendingTopDecks;
            player.PendingBottomDecks = Math.Min(player.PendingBottomDecks, room);
            if (!player.HasPendingHandChoice) player.HandChoiceDeadlineUtc = null;
        }

        /// <summary>Move gold from victim to thief, capped by what the victim has.</summary>
        public static void StealGold(Player thief, Player victim, int amount, List<GameEvent> events,
                                     int sourceCardId = -1)
        {
            if (amount <= 0) return;

            int stolen = Math.Min(amount, victim.Gold);
            if (stolen <= 0) return;

            victim.Gold -= stolen;
            thief.Gold += stolen;

            events.Add(new GoldLostEvent(victim.Id, stolen));
            events.Add(new GoldGainedEvent(thief.Id, stolen, sourceCardId));
        }

        /// <summary>Restore player health, capped at MaxHealth. Emits only on change.</summary>
        public static void HealPlayer(Player target, int amount, List<GameEvent> events)
        {
            if (amount <= 0) return;

            int healed = Math.Min(amount, target.MaxHealth - target.Health);
            if (healed <= 0) return;

            target.Health += healed;
            events.Add(new PlayerHealedEvent(target.Id, healed, target.Health));
        }

        public static void DealCombatDamageToPlayer(
            Player target,
            int amount,
            List<GameEvent> events)
        {
            if (amount <= 0) return;

            target.HealthLosses++;
            target.Health -= amount;
            if (target.Health < 0)
            {
                target.Health = 0;
            }

            events.Add(new PlayerDamagedEvent(target.Id, amount, target.Health));
        }

        /// <summary>
        /// Drains player health as a cost (e.g. Blood Price), clamped at 0.
        /// Deliberately NOT routed through DealCombatDamageToPlayer: this is a
        /// life PAYMENT, not damage, so it emits PlayerLostHealthEvent and must
        /// never trip a "when the player takes damage" reaction (frenzy is "loses
        /// health", so it counts both). A lethal cost is
        /// allowed — Health can reach 0, which ends the game like any other.
        /// </summary>
        public static void LosePlayerHealth(Player target, int amount, List<GameEvent> events)
        {
            if (amount <= 0) return;

            target.HealthLosses++;
            target.Health -= amount;
            if (target.Health < 0)
            {
                target.Health = 0;
            }

            events.Add(new PlayerLostHealthEvent(target.Id, amount, target.Health));
        }

        /// <param name="sourceCardId">The guy whose ability paid this (for the client's
        /// coin animation), or -1 for anything else.</param>
        public static void GiveGold(Player player, int amount, List<GameEvent> events, int sourceCardId = -1)
        {
            if (amount <= 0) return;

            player.Gold += amount;

            events.Add(new GoldGainedEvent(player.Id, amount, sourceCardId));
        }

        /// <summary>
        /// Deduct gold to pay for a shop action. Returns false (no mutation, no
        /// event) if the player can't afford it — callers reject the command
        /// instead of partially charging.
        /// </summary>
        public static bool TrySpendGold(Player player, int amount, List<GameEvent> events)
        {
            if (amount < 0) return false;
            if (player.Gold < amount) return false;
            if (amount == 0) return true;

            player.Gold -= amount;
            events.Add(new GoldLostEvent(player.Id, amount));
            return true;
        }
    }
}
