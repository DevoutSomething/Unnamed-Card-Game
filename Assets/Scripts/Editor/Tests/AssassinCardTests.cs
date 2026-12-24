using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Core.Tests
{
    /// <summary>
    /// The Assassin set's abilities (spoils + recoil, restless, inspire, darkpact,
    /// lifebound), lethal life payments, and Slumbering Giant's enrage. Plain
    /// CardInstances + hand-registered abilities, so no card assets are needed.
    /// </summary>
    public class AssassinCardTests
    {
        [TearDown]
        public void Reset() => AbilityRuntime.Configure(null);

        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            void Add(string id, AbilityTrigger trigger, AbilityEffect effect, AbilityTarget target) =>
                db.Register(new AbilityDefinition { AbilityId = id, Trigger = trigger, Effect = effect, Target = target });

            Add("enrage", AbilityTrigger.OnDamaged, AbilityEffect.BuffAttack, AbilityTarget.Self);
            Add("spoils", AbilityTrigger.OnDamageHero, AbilityEffect.DrawCard, AbilityTarget.Owner);
            Add("recoil", AbilityTrigger.OnDamageHero, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            Add("restless", AbilityTrigger.OnEnemyGuyPlayed, AbilityEffect.MoveToRandomSlot, AbilityTarget.Self);
            Add("inspire", AbilityTrigger.Passive, AbilityEffect.BuffAttack, AbilityTarget.OwnedGuys);
            Add("darkpact", AbilityTrigger.AfterCombat, AbilityEffect.DrawCardPayLife, AbilityTarget.Owner);
            Add("lifebound", AbilityTrigger.Passive, AbilityEffect.StatsMinusOwnHealth, AbilityTarget.Self);
            Add("bloodprice", AbilityTrigger.OnPlay, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            Add("doubletap", AbilityTrigger.Passive, AbilityEffect.ExtraAttack, AbilityTarget.Self);
            Add("defend", AbilityTrigger.OnDamaged, AbilityEffect.ReduceDamage, AbilityTarget.Self);
            Add("thorns", AbilityTrigger.OnDamaged, AbilityEffect.DealDamage, AbilityTarget.Attacker);
            AbilityRuntime.Configure(db);
        }

        /// <summary>A bare board, for driving CombatResolver directly.</summary>
        private static GameState NewState()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        /// <summary>A started match on player 0's guy slot, plain lanes, energy to spare.</summary>
        private static GameState NewMatch()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            CommandResolver.Resolve(state, new StartGameCommand(7));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            foreach (var player in state.Players) player.CurrentEnergy = 20;
            return state;
        }

        private static CardInstance Make(GameState state, int owner, int attack, int health,
                                         params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health, CurrentCost = 0,
            };
            foreach (var (id, x) in abilities) card.Abilities.Add(new AbilityRef { Id = id, X = x });
            return card;
        }

        private static CardInstance Place(GameState state, int owner, int lane, int slot, int attack, int health,
                                          params (string id, int x)[] abilities)
        {
            var card = Make(state, owner, attack, health, abilities);
            state.Lanes[lane].SublaneOf(owner).Place(card, slot);
            return card;
        }

        private static CardInstance GiveHand(GameState state, int owner, int attack, int health,
                                             params (string id, int x)[] abilities)
        {
            var card = Make(state, owner, attack, health, abilities);
            state.Players[owner].cardsInHand.Add(card);
            return card;
        }

        private static List<GameEvent> Fight(GameState state)
        {
            var events = new List<GameEvent>();
            CombatResolver.Resolve(state, events);
            return events;
        }

        private static List<GameEvent> Play(GameState state, CardInstance card, int lane, int slot = -1)
        {
            var events = CommandResolver.Resolve(
                state, new PlayCardCommand(card.OwnerId, card.InstanceId, LaneIndex: lane, SlotIndex: slot));
            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any(), "the play was accepted");
            return events;
        }

        private static bool OnBoard(GameState state, CardInstance card) =>
            state.FindCardInLanes(card.InstanceId) != null;

        // ------------------------------------------------ Slumbering Giant (enrage)

        [Test]
        public void Enrage_CombatHit_GainsAttackAfterTheRound([Values(0, 1)] int seat)
        {
            var state = NewState();
            var giant = Place(state, seat, 0, 0, 1, 14, ("enrage", 5));
            var foe = Place(state, 1 - seat, 0, 0, 2, 20);

            Fight(state);

            Assert.AreEqual(19, foe.CurrentHealth, "it hit back with the attack it had when the round began");
            Assert.AreEqual(6, giant.CurrentAttack);
        }

        [Test]
        public void Enrage_CountsEachHit()
        {
            var state = NewState();
            var giant = Place(state, 0, 0, 0, 1, 14, ("enrage", 5));
            Place(state, 1, 0, 0, 2, 20);
            Place(state, 1, 0, 1, 2, 20);

            Fight(state);

            Assert.AreEqual(11, giant.CurrentAttack);
        }

        [Test]
        public void Enrage_DealingDamageOrAbsorbingIt_GainsNothing()
        {
            var state = NewState();
            var giant = Place(state, 0, 0, 0, 1, 14, ("enrage", 5), ("defend", 2));
            Place(state, 1, 0, 0, 2, 20);

            Fight(state);
            Assert.AreEqual(1, giant.CurrentAttack);

            MutationHelper.DealDirectDamage(giant, 2, -1, new List<GameEvent>());
            Assert.AreEqual(1, giant.CurrentAttack, "armour absorbs a spell the same way");
            Assert.AreEqual(14, giant.CurrentHealth);
        }

        [Test]
        public void Enrage_ThornsAndDirectDamageCount_ButNeverOnACorpse()
        {
            var state = NewState();
            var giant = Place(state, 0, 0, 0, 1, 14, ("enrage", 5));
            Place(state, 1, 0, 0, 0, 20, ("thorns", 1));
            Fight(state);
            Assert.AreEqual(6, giant.CurrentAttack, "thorns");

            var events = new List<GameEvent>();
            MutationHelper.DealDirectDamage(giant, 3, -1, events);
            Assert.AreEqual(11, giant.CurrentAttack, "a spell or a lane");

            MutationHelper.DealDirectDamage(giant, 99, -1, events);
            Assert.AreEqual(11, giant.CurrentAttack, "the killing blow gives nothing");
        }

        // ------------------------------------------------ Crimson Informant (spoils + recoil)

        [Test]
        public void Informant_HittingTheHero_LosesTwoAndDraws([Values(0, 1)] int seat)
        {
            var state = NewState();
            var owner = state.Players[seat];
            owner.Deck.Add(Make(state, seat, 1, 1));
            Place(state, seat, 0, 0, 2, 1, ("spoils", 1), ("recoil", 2));

            Fight(state);

            Assert.AreEqual(28, state.Players[1 - seat].Health);
            Assert.AreEqual(28, owner.Health);
            Assert.AreEqual(1, owner.cardsInHand.Count);
        }

        [Test]
        public void Informant_Blocked_DoesNothing()
        {
            var state = NewState();
            state.Players[0].Deck.Add(Make(state, 0, 1, 1));
            Place(state, 0, 0, 0, 2, 1, ("spoils", 1), ("recoil", 2));
            Place(state, 1, 0, 0, 0, 5);

            Fight(state);

            Assert.AreEqual(30, state.Players[0].Health);
            Assert.AreEqual(0, state.Players[0].cardsInHand.Count);
        }

        [Test]
        public void Informant_DoubleTap_TriggersOncePerSwing()
        {
            var state = NewState();
            for (int i = 0; i < 3; i++) state.Players[0].Deck.Add(Make(state, 0, 1, 1));
            Place(state, 0, 0, 0, 2, 1, ("spoils", 1), ("recoil", 2), ("doubletap", 1));

            Fight(state);

            Assert.AreEqual(26, state.Players[0].Health);
            Assert.AreEqual(2, state.Players[0].cardsInHand.Count);
        }

        [Test]
        public void Informant_RecoilCanKillItsOwner()
        {
            var state = NewState();
            state.Players[0].Health = 2;
            Place(state, 0, 0, 0, 2, 1, ("recoil", 2));

            var events = Fight(state);

            Assert.AreEqual(1, events.OfType<GameEndedEvent>().Single().WinnerId);
        }

        // ------------------------------------------------ Skittish Cutthroat (restless)

        [Test]
        public void Restless_EnemyPlaysAGuy_MovesToAnotherEmptySlotOnItsOwnSide()
        {
            var state = NewMatch();
            var cutthroat = Place(state, 1, 2, 0, 4, 1, ("restless", 1));

            var events = Play(state, GiveHand(state, 0, 1, 1), lane: 0);

            var move = events.OfType<CardMovedEvent>().Single();
            Assert.AreEqual((2, 0), (move.FromLane, move.FromSlot));
            Assert.AreNotEqual((2, 0), (move.ToLane, move.ToSlot));
            Assert.AreSame(cutthroat, state.Lanes[move.ToLane].SublaneOf(1).Slots[move.ToSlot]);
            Assert.IsNull(state.Lanes[2].SublaneOf(1).Slots[0], "not in two places");
        }

        [Test]
        public void Restless_ItsOwnersGuy_DoesNotMoveIt()
        {
            var state = NewMatch();
            Place(state, 0, 2, 0, 4, 1, ("restless", 1));

            var events = Play(state, GiveHand(state, 0, 1, 1), lane: 0);

            Assert.IsFalse(events.OfType<CardMovedEvent>().Any());
        }

        [Test]
        public void Restless_FullBoard_StaysPut()
        {
            var state = NewMatch();
            foreach (var lane in state.Lanes)
                for (int i = 0; i < lane.P2.Slots.Length; i++)
                    lane.P2.Place(Make(state, 1, 4, 1, ("restless", 1)), i);

            var events = Play(state, GiveHand(state, 0, 1, 1), lane: 0);

            Assert.IsFalse(events.OfType<CardMovedEvent>().Any());
        }

        [Test]
        public void Restless_LaneModifier_IsLeftBehindAndPickedUp()
        {
            var state = NewMatch();
            // The only free slot is in the Bulwark (+0/+2), and it starts in another one.
            state.Lanes[0].LaneTypeId = "bulwark";
            foreach (var lane in state.Lanes)
                for (int i = 0; i < lane.P2.Slots.Length; i++)
                    lane.P2.Place(Make(state, 1, 0, 1), i);
            state.Lanes[0].P2.RemoveAt(0);
            state.Lanes[3].P2.RemoveAt(0);
            var cutthroat = Place(state, 1, 3, 0, 4, 1, ("restless", 1));

            Play(state, GiveHand(state, 0, 1, 1), lane: 1);
            Assert.AreSame(cutthroat, state.Lanes[0].P2.Slots[0]);
            Assert.AreEqual(3, cutthroat.CurrentHealth, "the Bulwark's +2");

            Play(state, GiveHand(state, 0, 1, 1), lane: 1);
            Assert.AreSame(cutthroat, state.Lanes[3].P2.Slots[0]);
            Assert.AreEqual(1, cutthroat.CurrentHealth, "left behind again");
        }

        [Test]
        public void Restless_MovingIntoAWitheringField_CanKillIt()
        {
            var state = NewMatch();
            state.Lanes[0].LaneTypeId = "withering";
            foreach (var lane in state.Lanes)
                for (int i = 0; i < lane.P2.Slots.Length; i++)
                    lane.P2.Place(Make(state, 1, 0, 5), i);
            state.Lanes[0].P2.RemoveAt(0);
            state.Lanes[3].P2.RemoveAt(0);
            var cutthroat = Place(state, 1, 3, 0, 4, 1, ("restless", 1));

            var events = Play(state, GiveHand(state, 0, 1, 1), lane: 1);

            Assert.IsFalse(OnBoard(state, cutthroat));
            Assert.AreEqual(cutthroat.InstanceId, events.OfType<CardDiedEvent>().Single().CardInstanceId);
        }

        // ------------------------------------------------ Guildmaster (inspire)

        [Test]
        public void Inspire_BuffsOtherFriendlyGuysOnly_AndStacks()
        {
            var state = NewMatch();
            var ally = Place(state, 0, 1, 0, 2, 2);
            var enemy = Place(state, 1, 1, 0, 2, 2);
            var inHand = GiveHand(state, 0, 2, 2);
            var first = GiveHand(state, 0, 3, 3, ("inspire", 1));
            var second = GiveHand(state, 0, 3, 3, ("inspire", 1));

            Play(state, first, lane: 2);
            Assert.AreEqual((3, 2), (ally.CurrentAttack, ally.CurrentHealth));
            Assert.AreEqual(3, first.CurrentAttack, "not itself");
            Assert.AreEqual(2, enemy.CurrentAttack);
            Assert.AreEqual(2, inHand.CurrentAttack);

            Play(state, second, lane: 3);
            Assert.AreEqual(4, ally.CurrentAttack);
            Assert.AreEqual(4, first.CurrentAttack, "they buff each other");
            Assert.AreEqual(4, second.CurrentAttack);
        }

        [Test]
        public void Inspire_EndsForLaterLanesWhenItDies()
        {
            var state = NewState();
            Place(state, 0, 0, 0, 3, 3, ("inspire", 1));
            Place(state, 1, 0, 0, 9, 9);
            var ally = Place(state, 0, 1, 0, 2, 2);

            Fight(state);

            Assert.AreEqual(2, ally.CurrentAttack);
            Assert.AreEqual(28, state.Players[1].Health, "it swung for 2, not 3");
        }

        // ------------------------------------------------ Shadow Broker (darkpact)

        /// <summary>Ends NewMatch's opening stretch (P0 P1 P1 P0), and returns the
        /// batch that holds the combat and everything after it.</summary>
        private static List<GameEvent> EndPhasesThroughCombat(GameState state)
        {
            for (int i = 0; i < 3; i++)
                CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));
            var events = CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));
            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any());
            return events;
        }

        [Test]
        public void Darkpact_AfterCombat_DrawsAndPaysTheCardsCost([Values(0, 1)] int seat)
        {
            var state = NewMatch();
            Place(state, seat, 3, 0, 0, 9, ("darkpact", 1));
            var owner = state.Players[seat];
            owner.cardsInHand.Clear();
            owner.Deck.Clear();
            var drawn = Make(state, seat, 1, 1);
            drawn.CurrentCost = 4;
            owner.Deck.Add(drawn);

            EndPhasesThroughCombat(state);

            Assert.IsTrue(owner.cardsInHand.Contains(drawn));
            Assert.AreEqual(26, owner.Health);
        }

        [Test]
        public void Darkpact_FullHand_CostsNothing()
        {
            var state = NewMatch();
            Place(state, 1, 3, 0, 0, 9, ("darkpact", 1));
            var p1 = state.Players[1];
            while (p1.cardsInHand.Count < CommandResolver.MaxHandSize) GiveHand(state, 1, 1, 1);

            EndPhasesThroughCombat(state);

            Assert.AreEqual(30, p1.Health);
        }

        [Test]
        public void Darkpact_CanKillItsOwner_AndTheMatchEndsOnce()
        {
            var state = NewMatch();
            Place(state, 1, 3, 0, 0, 9, ("darkpact", 1));
            var p1 = state.Players[1];
            p1.Health = 3;
            p1.Deck[0].CurrentCost = 5;

            var events = EndPhasesThroughCombat(state);

            Assert.AreEqual(0, p1.Health);
            Assert.AreEqual(0, events.OfType<GameEndedEvent>().Single().WinnerId);
        }

        [Test]
        public void BloodPrice_Lethal_AnnouncesTheEnd()
        {
            var state = NewMatch();
            state.Players[0].Health = 5;

            var events = Play(state, GiveHand(state, 0, 4, 1, ("bloodprice", 5)), lane: 0);

            Assert.AreEqual(1, events.OfType<GameEndedEvent>().Single().WinnerId);
        }

        // ------------------------------------------------ Looming Death (lifebound)

        [Test]
        public void Lifebound_AtFullHealth_DiesOnArrival_NoGoldPaid()
        {
            var state = NewMatch();
            int enemyGold = state.Players[1].Gold;
            var death = GiveHand(state, 0, 20, 20, ("lifebound", 1));
            death.KillRewardGold = 80;

            var events = Play(state, death, lane: 0);

            Assert.IsFalse(OnBoard(state, death));
            Assert.AreEqual(death.InstanceId, events.OfType<CardDiedEvent>().Single().CardInstanceId);
            Assert.AreEqual(enemyGold, state.Players[1].Gold);
        }

        [Test]
        public void Lifebound_FollowsHealthBothWays_AndDamageStays()
        {
            var state = NewState();
            var p0 = state.Players[0];
            p0.Health = 12;
            var death = Place(state, 0, 0, 0, 20, 20, ("lifebound", 1));
            var events = new List<GameEvent>();

            ContinuousStats.Sync(state, events);
            Assert.AreEqual((8, 8), (death.CurrentAttack, death.CurrentHealth));

            MutationHelper.DealDirectDamage(death, 3, -1, events);
            p0.Health = 10;
            ContinuousStats.Sync(state, events);
            Assert.AreEqual((10, 7), (death.CurrentAttack, death.CurrentHealth), "bigger, still 3 damaged");

            p0.Health = 16;
            ContinuousStats.Sync(state, events);
            Assert.AreEqual((4, 1), (death.CurrentAttack, death.CurrentHealth), "healing shrinks it");

            p0.Health = 17;
            ContinuousStats.Sync(state, events);
            Assert.IsFalse(OnBoard(state, death), "and can kill it");
        }

        [Test]
        public void Lifebound_InHand_ShowsItsStats_AndRecoversFromTheFloor()
        {
            var state = NewState();
            var death = GiveHand(state, 0, 20, 20, ("lifebound", 1));
            var events = new List<GameEvent>();

            ContinuousStats.Sync(state, events);
            Assert.AreEqual((0, 0), (death.CurrentAttack, death.CurrentHealth));
            Assert.IsTrue(state.Players[0].cardsInHand.Contains(death));

            state.Players[0].Health = 5;
            ContinuousStats.Sync(state, events);
            Assert.AreEqual((15, 15), (death.CurrentAttack, death.CurrentHealth));
        }

        [Test]
        public void Lifebound_GrowsBetweenLanes_AndNeverComesBackFromTheDead()
        {
            var state = NewState();
            state.Players[0].Health = 15;
            Place(state, 1, 0, 0, 5, 5);                                   // hits P0 for 5 in lane 0
            var death = Place(state, 0, 1, 0, 20, 20, ("lifebound", 1));   // 5/5, then 10/10

            Fight(state);

            Assert.AreEqual(20, state.Players[1].Health, "it swung for 10");

            var events = new List<GameEvent>();
            MutationHelper.DestroyCard(death, -1);
            state.Players[0].Health = 1;
            ContinuousStats.Sync(state, events);
            Assert.IsFalse(OnBoard(state, death));
        }
    }
}
