using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// The second Assassin batch: sacrifice spells (Ritual Dagger), summoning into
    /// each lane (Night of Knives), draw for life (Crimson Bargain), bleed
    /// (Reckless Duelist) and frenzy (Vengeful Revenant).
    /// </summary>
    public class AssassinSpellTests
    {
        [TearDown]
        public void Reset()
        {
            CardCatalogRuntime.Configure(null);
            AbilityRuntime.Configure(null);
        }

        private static void ConfigureAbilities()
        {
            var db = new AbilityDatabase();
            void Add(string id, AbilityTrigger trigger, AbilityEffect effect, AbilityTarget target) =>
                db.Register(new AbilityDefinition { AbilityId = id, Trigger = trigger, Effect = effect, Target = target });

            Add("bleed", AbilityTrigger.AfterCombat, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            Add("frenzy", AbilityTrigger.OnOwnerLoseHealth, AbilityEffect.FrenzyUntilCombatEnd, AbilityTarget.Self);
            Add("bloodprice", AbilityTrigger.OnPlay, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            Add("draw", AbilityTrigger.OnPlay, AbilityEffect.DrawCard, AbilityTarget.Owner);
            AbilityRuntime.Configure(db);
        }

        private static T Def<T>(string id) where T : CardDefinition
        {
            var def = ScriptableObject.CreateInstance<T>();
            def.CardId = id;
            def.DisplayName = id;
            return def;
        }

        private static SpellCardDefinition Dagger()
        {
            var def = Def<SpellCardDefinition>("dagger");
            def.EnergyCost = 2;
            def.Target = SpellTarget.AnyCharacter;
            def.DamageAmount = 4;
            def.SacrificeGuy = true;
            return def;
        }

        private static SpellCardDefinition Knives()
        {
            var def = Def<SpellCardDefinition>("knives");
            def.EnergyCost = 8;
            def.SummonEachLaneCardId = "blade";
            return def;
        }

        /// <summary>A match parked on P0's spell turn, holding one copy of the spell.</summary>
        private static GameState OnSpellTurn(SpellCardDefinition spellDef, out CardInstance spell)
        {
            ConfigureAbilities();
            var blade = Def<GuyCardDefinition>("blade");
            blade.BaseAttack = 3;
            blade.BaseHealth = 1;
            blade.Tags = new List<string> { "token" };
            var defs = new List<CardDefinition> { spellDef, blade };
            for (int i = 0; i < 10; i++)
            {
                var guy = Def<GuyCardDefinition>($"guy_{i}");
                guy.BaseAttack = 2;
                guy.BaseHealth = 2;
                defs.Add(guy);
            }
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            CommandResolver.Resolve(state, new EndPhaseCommand(0));
            CommandResolver.Resolve(state, new EndPhaseCommand(1));
            CommandResolver.Resolve(state, new EndPhaseCommand(1));
            Assert.AreEqual(0, state.ActivePlayerId);
            Assert.IsFalse(state.IsMainActionSlot);

            var p0 = state.Players[0];
            p0.CurrentEnergy = 10;
            p0.cardsInHand.Clear();
            spell = CardFactory.Create(state, spellDef, 0);
            p0.cardsInHand.Add(spell);
            return state;
        }

        private static CardInstance Place(GameState state, int owner, int lane, int slot, int attack, int health,
                                          params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "guy_0", OwnerId = owner,
                CurrentAttack = attack, CurrentHealth = health, MaxHealth = health,
            };
            foreach (var (id, x) in abilities) card.Abilities.Add(new AbilityRef { Id = id, X = x });
            state.Lanes[lane].SublaneOf(owner).Place(card, slot);
            return card;
        }

        private static GameState BareBoard()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            return state;
        }

        private static List<GameEvent> Fight(GameState state)
        {
            var events = new List<GameEvent>();
            CombatResolver.Resolve(state, events);
            return events;
        }

        private static bool Rejected(List<GameEvent> events) => events.OfType<CommandRejectedEvent>().Any();

        // ------------------------------------------------ Ritual Dagger

        [Test]
        public void Dagger_KillsTheSacrificeAndHitsTheTarget_NoGoldPaid()
        {
            var state = OnSpellTurn(Dagger(), out var spell);
            var mine = Place(state, 0, 1, 0, 2, 9);
            mine.KillRewardGold = 50;
            var enemy = Place(state, 1, 2, 0, 2, 6);
            int enemyGold = state.Players[1].Gold;

            var events = CommandResolver.Resolve(state, new PlayCardCommand(
                0, spell.InstanceId, -1, TargetCardInstanceId: enemy.InstanceId, SacrificeCardInstanceId: mine.InstanceId));

            Assert.IsFalse(Rejected(events));
            Assert.IsNull(state.FindCardInLanes(mine.InstanceId));
            Assert.AreEqual(2, enemy.CurrentHealth);
            Assert.AreEqual(enemyGold, state.Players[1].Gold);
            Assert.AreEqual(8, state.Players[0].CurrentEnergy);
        }

        [Test]
        public void Dagger_CanHitTheHero()
        {
            var state = OnSpellTurn(Dagger(), out var spell);
            var mine = Place(state, 0, 1, 0, 2, 2);

            CommandResolver.Resolve(state, new PlayCardCommand(
                0, spell.InstanceId, -1, TargetPlayerId: 1, SacrificeCardInstanceId: mine.InstanceId));

            Assert.AreEqual(26, state.Players[1].Health);
        }

        [Test]
        public void Dagger_WithoutAProperSacrifice_IsRefusedForFree()
        {
            var state = OnSpellTurn(Dagger(), out var spell);
            var mine = Place(state, 0, 1, 0, 2, 2);
            var enemy = Place(state, 1, 2, 0, 2, 6);

            // Nobody named, the enemy's guy, a guy that isn't there, and the target itself.
            foreach (int id in new[] { -1, enemy.InstanceId, 99999 })
                Assert.IsTrue(Rejected(CommandResolver.Resolve(state, new PlayCardCommand(
                    0, spell.InstanceId, -1, TargetPlayerId: 1, SacrificeCardInstanceId: id))));
            Assert.IsTrue(Rejected(CommandResolver.Resolve(state, new PlayCardCommand(
                0, spell.InstanceId, -1, TargetCardInstanceId: mine.InstanceId, SacrificeCardInstanceId: mine.InstanceId))));

            Assert.AreEqual(10, state.Players[0].CurrentEnergy);
            Assert.IsTrue(state.Players[0].cardsInHand.Contains(spell));
            Assert.IsNotNull(state.FindCardInLanes(mine.InstanceId));
            Assert.AreEqual(30, state.Players[1].Health);
        }

        // ------------------------------------------------ Night of Knives

        [Test]
        public void Knives_FrontSlotFirst_ThenBack_ThenNothing()
        {
            var state = OnSpellTurn(Knives(), out var spell);
            Place(state, 0, 0, 0, 1, 1);   // lane 0: front taken
            Place(state, 0, 1, 0, 1, 1);
            Place(state, 0, 1, 1, 1, 1);   // lane 1: full
            Place(state, 0, 2, 1, 1, 1);   // lane 2: only the back taken

            var events = CommandResolver.Resolve(state, new PlayCardCommand(0, spell.InstanceId, -1));

            Assert.IsFalse(Rejected(events));
            for (int i = 0; i < state.Lanes.Length; i++)
            {
                var blades = state.Lanes[i].P1.Cards.Where(c => c.DefinitionId == "blade").ToList();
                Assert.AreEqual(i == 1 ? 0 : 1, blades.Count, $"lane {i}");
                foreach (var b in blades) Assert.AreEqual((3, 1), (b.CurrentAttack, b.CurrentHealth));
                Assert.IsFalse(state.Lanes[i].P2.Cards.Any(), "never on the enemy's side");
            }
            Assert.AreEqual("blade", state.Lanes[0].P1.Slots[1].DefinitionId, "behind the guy already there");
            Assert.AreEqual("blade", state.Lanes[2].P1.Slots[0].DefinitionId, "in front of the guy already there");
            Assert.AreEqual("blade", state.Lanes[3].P1.Slots[0].DefinitionId, "an empty lane: the front");
        }

        [Test]
        public void Knives_LaneModifiersApply()
        {
            var state = OnSpellTurn(Knives(), out var spell);
            state.Lanes[0].LaneTypeId = "withering";
            state.Lanes[1].LaneTypeId = "bulwark";

            CommandResolver.Resolve(state, new PlayCardCommand(0, spell.InstanceId, -1));

            Assert.IsFalse(state.Lanes[0].P1.Cards.Any(), "a 3/1 dies in a -1/-1 lane");
            Assert.AreEqual(3, state.Lanes[1].P1.Slots[0].CurrentHealth);
        }

        /// <summary>The rule above always worked, and the card still did nothing: its
        /// imported asset had lost the field. So check the assets the game loads.</summary>
        [Test]
        public void ImportedSpells_StillHaveTheirEffects()
        {
            const string why = "run Cards ▸ Pipeline ▸ Import All";
            var knives = Resources.Load<SpellCardDefinition>("Cards/night_of_knives_01");
            var blade = Resources.Load<GuyCardDefinition>("Cards/hired_blade_01");
            var dagger = Resources.Load<SpellCardDefinition>("Cards/ritual_dagger_01");

            Assert.AreEqual("hired_blade_01", knives.SummonEachLaneCardId, why);
            Assert.AreEqual((3, 1), (blade.BaseAttack, blade.BaseHealth), why);
            CollectionAssert.Contains(blade.Tags, "token", why);
            Assert.IsTrue(dagger.SacrificeGuy, why);
        }

        // ------------------------------------------------ Crimson Bargain

        [Test]
        public void Bargain_DrawsThreeAndLosesThree()
        {
            var def = Def<SpellCardDefinition>("bargain");
            def.EnergyCost = 3;
            def.DrawCount = 3;
            def.LifeCost = 3;
            var state = OnSpellTurn(def, out var spell);

            CommandResolver.Resolve(state, new PlayCardCommand(0, spell.InstanceId, -1));

            Assert.AreEqual(3, state.Players[0].cardsInHand.Count);
            Assert.AreEqual(27, state.Players[0].Health);
        }

        // ------------------------------------------------ Reckless Duelist (bleed)

        [Test]
        public void Bleed_AfterTheCombat_OnItsOwnerOnly()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            CommandResolver.Resolve(state, new StartGameCommand(7));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            Place(state, 1, 2, 0, 0, 2, ("bleed", 3));

            foreach (int p in new[] { 0, 1, 1 }) CommandResolver.Resolve(state, new EndPhaseCommand(p));
            Assert.AreEqual(30, state.Players[1].Health, "not on any turn before the combat");

            CommandResolver.Resolve(state, new EndPhaseCommand(0));   // -> combat
            Assert.AreEqual(27, state.Players[1].Health);
            Assert.AreEqual(30, state.Players[0].Health);
        }

        // ------------------------------------------------ Vengeful Revenant (frenzy)

        [Test]
        public void Frenzy_ItsOwnBloodPriceCounts_ButNothingBefore()
        {
            ConfigureAbilities();
            var state = new GameState(7);
            CommandResolver.Resolve(state, new StartGameCommand(7));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            var p0 = state.Players[0];
            MutationHelper.LosePlayerHealth(p0, 1, new List<GameEvent>());
            MutationHelper.LosePlayerHealth(p0, 1, new List<GameEvent>());
            var revenant = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++, DefinitionId = "vanilla_1", OwnerId = 0,
                CurrentAttack = 9, CurrentHealth = 5, MaxHealth = 5,
            };
            revenant.Abilities.Add(new AbilityRef { Id = "bloodprice", X = 5 });
            revenant.Abilities.Add(new AbilityRef { Id = "frenzy", X = 1 });
            p0.cardsInHand.Add(revenant);
            // Any command lets the hand catch up with what was lost before.
            CommandResolver.Resolve(state, new EndPhaseCommand(1));

            CommandResolver.Resolve(state, new PlayCardCommand(0, revenant.InstanceId, LaneIndex: 0));

            Assert.AreEqual(23, p0.Health);
            Assert.AreEqual(10, revenant.CurrentAttack);
        }

        [Test]
        public void Frenzy_PlusOnePerHit_OverkillsInALaterLane_ThenWearsOff()
        {
            var state = BareBoard();
            Place(state, 1, 0, 0, 5, 9);                                    // two hits on P0 in lane 0
            Place(state, 1, 0, 1, 2, 9);
            var revenant = Place(state, 0, 1, 0, 9, 50, ("frenzy", 1));
            Place(state, 1, 1, 0, 0, 4);                                    // blocks lane 1
            ContinuousStats.Sync(state, new List<GameEvent>());

            Fight(state);

            Assert.AreEqual(23, state.Players[0].Health);
            Assert.AreEqual(30 - (11 - 4), state.Players[1].Health, "11 attack, 4 absorbed, the rest overkills");
            Assert.AreEqual(9, revenant.CurrentAttack, "worn off after the combat");
            Assert.AreEqual(0, revenant.FrenzyBonus);
        }

        [Test]
        public void Frenzy_WithoutALoss_HasNoOverkill()
        {
            var state = BareBoard();
            var revenant = Place(state, 0, 1, 0, 9, 50, ("frenzy", 1));
            Place(state, 1, 1, 0, 0, 4);

            Fight(state);

            Assert.AreEqual(30, state.Players[1].Health);
            Assert.AreEqual(9, revenant.CurrentAttack);
        }

        [Test]
        public void Frenzy_ALossInTheLastLane_DoesNotCarryIntoTheNextCombat()
        {
            var state = BareBoard();
            var revenant = Place(state, 0, 0, 0, 9, 50, ("frenzy", 1));
            Place(state, 1, state.Lanes.Length - 1, 0, 3, 9);

            Fight(state);
            ContinuousStats.Sync(state, new List<GameEvent>());

            Assert.AreEqual(27, state.Players[0].Health);
            Assert.AreEqual(9, revenant.CurrentAttack);
        }
    }
}
