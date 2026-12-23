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
    /// One test per ability keyword in abilities.json, driven through the real
    /// resolvers (no mocks): place guys, run combat, assert the outcome.
    /// </summary>
    public class AbilityEngineTests
    {
        [SetUp]
        public void LoadRealVocabulary()
        {
            AbilityRuntime.Configure(AbilityLoader.Parse(
                System.IO.File.ReadAllText("Assets/GameData/abilities.json")));
        }

        [TearDown]
        public void Reset()
        {
            AbilityRuntime.Configure(null);
            CardCatalogRuntime.Configure(null);
        }

        // ---------- helpers ----------

        /// <summary>Place a guy directly on the board with stats + abilities.</summary>
        private static CardInstance PlaceGuy(GameState state, int playerId, int lane, int slot,
                                             int attack, int health, int killGold = 0,
                                             params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++,
                DefinitionId = "test",
                OwnerId = playerId,
                CurrentAttack = attack,
                CurrentHealth = health,
                MaxHealth = health,
                KillRewardGold = killGold,
            };
            foreach (var (id, x) in abilities)
                card.Abilities.Add(new AbilityRef { Id = id, X = x });
            state.Lanes[lane].SublaneOf(playerId).Slots[slot] = card;
            return card;
        }

        private static List<GameEvent> RunCombat(GameState state)
        {
            var events = new List<GameEvent>();
            CombatResolver.Resolve(state, events);
            return events;
        }

        /// <summary>A started match on the last slot before its first combat, with
        /// plain lanes. EndTurn from here fights, then runs everything that happens
        /// "after each combat".</summary>
        private static GameState BeforeCombat()
        {
            var state = new GameState(seed: 42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            foreach (var lane in state.Lanes) lane.LaneTypeId = null;
            for (int i = 0; i < 3; i++) EndTurn(state);
            return state;
        }

        private static List<GameEvent> EndTurn(GameState state) =>
            CommandResolver.Resolve(state, new EndPhaseCommand(state.ActivePlayerId));

        // ---------- pierce ----------

        [Test]
        public void Pierce_HitsEveryEnemyGuyInLane()
        {
            var state = new GameState(seed: 1);
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("pierce", 1));
            var front = PlaceGuy(state, 1, 0, 0, attack: 0, health: 5);
            var back = PlaceGuy(state, 1, 0, 1, attack: 0, health: 5);

            RunCombat(state);

            Assert.AreEqual(3, front.CurrentHealth, "front hit for 2");
            Assert.AreEqual(3, back.CurrentHealth, "back hit for the same 2 — pierce cleaves the lane");
        }

        [Test]
        public void Pierce_HitsFaceWhenLaneIsEmpty()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("pierce", 1));

            RunCombat(state);

            Assert.AreEqual(faceStart - 2, state.Players[1].Health, "no guys to cleave -> normal face hit");
        }

        // ---------- overkill ----------

        [Test]
        public void Overkill_ExcessDamageHitsEnemyPlayer()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 5, health: 10, abilities: ("overkill", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 1);

            RunCombat(state);

            Assert.IsNull(state.Lanes[0].P2.Slots[0], "1-hp blocker dies");
            Assert.AreEqual(faceStart - 4, state.Players[1].Health, "5 attack - 1 hp = 4 overflow to face");
        }

        [Test]
        public void Overkill_ExcessHitsTheBackGuy_ThenThePlayer()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 10, health: 20, abilities: ("overkill", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 2);
            PlaceGuy(state, 1, 0, 1, attack: 0, health: 3);

            var events = RunCombat(state);

            Assert.IsNull(state.Lanes[0].P2.Slots[0], "front dies to the first 2");
            Assert.IsNull(state.Lanes[0].P2.Slots[1], "back dies to the next 3 of the 8 carried");
            Assert.AreEqual(faceStart - 5, state.Players[1].Health, "10 - 2 - 3 = 5 reaches the player");
            var spills = events.OfType<OverkillSpilledEvent>().ToList();
            Assert.AreEqual(2, spills.Count, "front → back, then back → hero");
            Assert.AreEqual(8, spills[0].Amount);
            Assert.AreEqual(5, spills[1].Amount);
            Assert.AreEqual(-1, spills[1].ToCardId);
        }

        [Test]
        public void Overkill_BackGuySoaksTheRest_PlayerUntouched()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 5, health: 20, abilities: ("overkill", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 2);
            var back = PlaceGuy(state, 1, 0, 1, attack: 0, health: 10);

            RunCombat(state);

            Assert.AreEqual(7, back.CurrentHealth, "the 3 carried past the front lands on the back guy");
            Assert.AreEqual(faceStart, state.Players[1].Health, "nothing left over for the player");
        }

        [Test]
        public void Overkill_BackGuysArmourAppliesToTheCarriedDamage()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 6, health: 20, abilities: ("overkill", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 1);
            var back = PlaceGuy(state, 1, 0, 1, attack: 0, health: 2, abilities: ("defend", 1));

            RunCombat(state);

            // 5 carried, armour 1 → 4 against 2 health: dies, 2 go on to the player.
            Assert.IsNull(state.Lanes[0].P2.Slots[1], "back dies");
            Assert.AreEqual(faceStart - 2, state.Players[1].Health);
        }

        [Test]
        public void NoOverkill_ExcessDamageIsLost()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 5, health: 10);
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 1);

            RunCombat(state);

            Assert.AreEqual(faceStart, state.Players[1].Health, "no overkill keyword -> no overflow");
        }

        // ---------- double tap ----------

        [Test]
        public void DoubleTap_AttacksTwice()
        {
            var state = new GameState(seed: 1);
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("doubletap", 1));
            var wall = PlaceGuy(state, 1, 0, 0, attack: 0, health: 10);

            RunCombat(state);

            Assert.AreEqual(6, wall.CurrentHealth, "two swings of 2 = 4 damage");
        }

        [Test]
        public void DoubleTap_SecondSwingRetargetsPastCorpses()
        {
            var state = new GameState(seed: 1);
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 10, abilities: ("doubletap", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 3);   // dies to swing 1
            var back = PlaceGuy(state, 1, 0, 1, attack: 0, health: 5);

            RunCombat(state);

            Assert.IsNull(state.Lanes[0].P2.Slots[0], "front died to the first swing");
            Assert.AreEqual(2, back.CurrentHealth, "second swing must hit the living back card, not the corpse");
        }

        // ---------- precision ----------

        [Test]
        public void Precision_AttacksPlayerIgnoringBlockers()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 10, abilities: ("precision", 1));
            var blocker = PlaceGuy(state, 1, 0, 0, attack: 0, health: 10);

            RunCombat(state);

            Assert.AreEqual(faceStart - 3, state.Players[1].Health, "precision goes straight at the hero");
            Assert.AreEqual(10, blocker.CurrentHealth, "the blocker is ignored entirely");
        }

        // ---------- growth (after combat) ----------

        [Test]
        public void Growth_BuffsAfterTheCombat_NotBeforeIt()
        {
            var state = BeforeCombat();
            int faceStart = state.Players[1].Health;
            var monk = PlaceGuy(state, 0, 0, 0, attack: 1, health: 3, abilities: ("growth", 1));

            EndTurn(state);

            Assert.AreEqual(faceStart - 1, state.Players[1].Health, "it swung with the attack it had going in");
            Assert.AreEqual(2, monk.CurrentAttack, "1 attack + growth 1");
            Assert.AreEqual(4, monk.CurrentHealth, "3 health + growth 1");
            Assert.AreEqual(4, monk.MaxHealth, "growth raises the heal cap too");
        }

        [Test]
        public void Growth_CannotSaveAGuyTheCombatKills()
        {
            var state = BeforeCombat();
            var monk = PlaceGuy(state, 0, 0, 0, attack: 0, health: 3, abilities: ("growth", 1));
            PlaceGuy(state, 1, 0, 0, attack: 3, health: 9);

            EndTurn(state);

            Assert.IsNull(state.FindCardInLanes(monk.InstanceId), "3 damage kills a 3-health guy");
        }

        // ---------- heal + mending ----------

        [Test]
        public void Heal_RestoresLaneAlliesCappedAtMaxHealth_AndTriggersMending()
        {
            var state = new GameState(seed: 1);
            var nurse = PlaceGuy(state, 0, 0, 0, attack: 1, health: 2, abilities: ("heal", 2));
            var patient = PlaceGuy(state, 0, 0, 1, attack: 2, health: 3, abilities: ("mending", 1));
            patient.CurrentHealth = 2;   // damaged: heal 2 must only restore 1

            RunCombat(state);

            // heal wave: patient 2 -> 3 (capped), then mending: +1/+1 -> 4/4, attack 3
            Assert.AreEqual(3, patient.CurrentAttack, "mending buffed attack");
            Assert.AreEqual(4, patient.CurrentHealth, "healed to cap, then +1 max from mending");
            Assert.AreEqual(4, patient.MaxHealth);
            Assert.AreEqual(2, nurse.CurrentHealth, "nurse was full: no self-overheal");
        }

        [Test]
        public void Heal_AtFullHealth_DoesNothing()
        {
            var state = new GameState(seed: 1);
            var patient = PlaceGuy(state, 0, 0, 1, attack: 2, health: 3, abilities: ("mending", 1));
            PlaceGuy(state, 0, 0, 0, attack: 1, health: 2, abilities: ("heal", 2));

            RunCombat(state);

            Assert.AreEqual(2, patient.CurrentAttack, "no actual healing -> mending must not fire");
            Assert.AreEqual(3, patient.MaxHealth);
        }

        // ---------- rob ----------

        [Test]
        public void Rob_StealsDamageTimesXWhenHittingThePlayer()
        {
            var state = new GameState(seed: 1);
            int thiefStart = state.Players[0].Gold;
            state.Players[1].Gold = 10;
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("rob", 2));
            // no blockers: the attack hits the player for 2 -> steals 2 * 2 = 4

            RunCombat(state);

            Assert.AreEqual(thiefStart + 4, state.Players[0].Gold, "stole damage (2) * X (2)");
            Assert.AreEqual(6, state.Players[1].Gold);
        }

        [Test]
        public void Rob_DoesNotStealWhenBlocked()
        {
            var state = new GameState(seed: 1);
            int thiefStart = state.Players[0].Gold;
            state.Players[1].Gold = 10;
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("rob", 2));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 10);   // soaks the hit: no player damage

            RunCombat(state);

            Assert.AreEqual(thiefStart, state.Players[0].Gold, "rob fires only on player damage");
            Assert.AreEqual(10, state.Players[1].Gold);
        }

        [Test]
        public void Rob_IsCappedByVictimsGold()
        {
            var state = new GameState(seed: 1);
            int thiefStart = state.Players[0].Gold;
            state.Players[1].Gold = 2;
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 10, abilities: ("rob", 3));
            // face hit for 3 -> wants 9, victim only has 2

            RunCombat(state);

            Assert.AreEqual(thiefStart + 2, state.Players[0].Gold, "can only steal what exists");
            Assert.AreEqual(0, state.Players[1].Gold);
        }

        // ---------- regen (after combat) ----------

        [Test]
        public void Regen_HealsGuyAfterEachCombat_CappedAtMax([Values(0, 1)] int seat)
        {
            var state = BeforeCombat();
            var guy = PlaceGuy(state, seat, 0, 0, attack: 0, health: 5, abilities: ("regen", 2));
            guy.CurrentHealth = 1;

            EndTurn(state);   // -> combat
            Assert.AreEqual(3, guy.CurrentHealth, "regen 2, whichever seat its owner is in");

            guy.CurrentHealth = 4;
            for (int i = 0; i < 3; i++) EndTurn(state);
            Assert.AreEqual(4, guy.CurrentHealth, "nothing between combats");

            EndTurn(state);   // -> the second combat
            Assert.AreEqual(5, guy.CurrentHealth, "capped at MaxHealth");
        }

        [Test]
        public void HeroRegen_HealsOwnerAfterEachCombat_CappedAtMax()
        {
            var state = BeforeCombat();

            // Measured against the actual MaxHealth so the test tracks the tunable
            // starting-health value instead of a hardcoded one.
            int max = state.Players[1].MaxHealth;
            int opponentBefore = state.Players[0].Health;
            state.Players[1].Health = max - 5;
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 5, abilities: ("heroregen", 3));

            EndTurn(state);   // -> combat
            Assert.AreEqual(max - 2, state.Players[1].Health, "hero regen 3 healed the owner");
            Assert.AreEqual(opponentBefore, state.Players[0].Health, "opponent untouched");

            for (int i = 0; i < 4; i++) EndTurn(state);   // -> the second combat
            Assert.AreEqual(max, state.Players[1].Health, "capped at MaxHealth");
        }

        // ---------- gold generation / stealing (after combat) ----------

        [Test]
        public void GoldGen_GainsGoldAfterCombat_OnTopOfTheIncome()
        {
            var state = BeforeCombat();
            int income = CommandResolver.RoundIncomeFor(0);
            int p0Start = state.Players[0].Gold;
            int p1Start = state.Players[1].Gold;
            PlaceGuy(state, 1, 0, 0, attack: 2, health: 2, abilities: ("goldgen", 10));

            EndTurn(state);

            Assert.AreEqual(p1Start + income + 10, state.Players[1].Gold);
            Assert.AreEqual(p0Start + income, state.Players[0].Gold, "only its owner is paid");
        }

        [Test]
        public void GoldGen_AGuyThatDiedInTheCombatPaysNothing()
        {
            var state = BeforeCombat();
            int start = state.Players[1].Gold;
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 2, abilities: ("goldgen", 10));
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 2);

            EndTurn(state);

            Assert.AreEqual(start + CommandResolver.RoundIncomeFor(0), state.Players[1].Gold);
        }

        [Test]
        public void GoldSteal_TakesFromOpponentAfterCombat()
        {
            var state = BeforeCombat();
            int income = CommandResolver.RoundIncomeFor(0);
            int p1Start = state.Players[1].Gold;
            state.Players[0].Gold = 20;
            PlaceGuy(state, 1, 0, 0, attack: 5, health: 4, abilities: ("goldsteal", 15));

            EndTurn(state);

            Assert.AreEqual(p1Start + income + 15, state.Players[1].Gold, "landlord stole");
            Assert.AreEqual(20 + income - 15, state.Players[0].Gold, "and the victim paid it");
        }

        // ---------- mutual kill ----------

        [Test]
        public void Bounty_MutualKillPaysBothKillersRegardlessOfSeat()
        {
            var state = new GameState(seed: 1);
            int p0Start = state.Players[0].Gold;
            int p1Start = state.Players[1].Gold;
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 3, killGold: 1, abilities: ("bounty", 2));
            PlaceGuy(state, 1, 0, 0, attack: 3, health: 3, killGold: 1, abilities: ("bounty", 2));

            RunCombat(state);

            // Each side collects the other's killRewardGold (1) plus its own bounty (2).
            Assert.AreEqual(p0Start + 3, state.Players[0].Gold, "P0's killer died in the trade but still earns its bounty");
            Assert.AreEqual(p1Start + 3, state.Players[1].Gold, "same trade, same gold — no seat advantage");
        }

        [Test]
        public void Thorns_PostMortemRetaliationDoesNotEraseKillCredit()
        {
            var state = new GameState(seed: 1);
            // Killer swings first and combat-kills the victim; the victim's dead
            // counterswing then takes thorns back — that post-mortem direct hit
            // must not overwrite who combat-killed it.
            int p0Start = state.Players[0].Gold;
            PlaceGuy(state, 0, 0, 0, attack: 5, health: 10,
                     abilities: new[] { ("thorns", 1), ("bounty", 2) });
            PlaceGuy(state, 1, 0, 0, attack: 2, health: 3, killGold: 4);

            RunCombat(state);

            Assert.AreEqual(p0Start + 6, state.Players[0].Gold, "kill gold (4) + bounty (2) survive the corpse's thorns hit");
        }

        // ---------- hero damage ----------

        [Test]
        public void HeroDamage_ChipsEnemyPlayerEvenWhenBlocked()
        {
            var state = new GameState(seed: 1);
            int faceStart = state.Players[1].Health;
            PlaceGuy(state, 0, 0, 0, attack: 2, health: 10, abilities: ("herodamage", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 10);   // blocker soaks the attack

            RunCombat(state);

            Assert.AreEqual(faceStart - 1, state.Players[1].Health,
                "start-of-combat hero damage bypasses the blocker (attack itself was soaked)");
        }

        // ---------- guy damage ----------

        [Test]
        public void GuyDamage_KillsWithoutAwardingKillGold()
        {
            var state = new GameState(seed: 1);
            int p0Start = state.Players[0].Gold;
            PlaceGuy(state, 0, 0, 0, attack: 0, health: 10, abilities: ("guydamage", 2));
            var victim = PlaceGuy(state, 1, 3, 0, attack: 0, health: 2, killGold: 9);  // only enemy on board

            var events = RunCombat(state);

            Assert.IsNull(state.Lanes[3].P2.Slots[0], "victim died to guy damage");
            Assert.AreEqual(p0Start, state.Players[0].Gold, "spell-like kill must award no gold");
            Assert.IsTrue(events.OfType<CardDiedEvent>().Any(e => e.CardInstanceId == victim.InstanceId));
        }

        // ---------- defend, against damage that isn't an attack ----------
        // (The Volcanic Vent is in AfterCombatTests.)

        [Test]
        public void Defend_ReducesGuyDamage()
        {
            var state = new GameState(seed: 1);
            PlaceGuy(state, 0, 0, 0, attack: 0, health: 10, abilities: ("guydamage", 3));
            var tank = PlaceGuy(state, 1, 3, 0, attack: 0, health: 5, abilities: ("defend", 2));

            RunCombat(state);

            Assert.AreEqual(4, tank.CurrentHealth, "3 - 2 armour");
        }

        [Test]
        public void Defend_ReducesThornsDamage()
        {
            var state = new GameState(seed: 1);
            var tank = PlaceGuy(state, 0, 0, 0, attack: 1, health: 5, abilities: ("defend", 2));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 9, abilities: ("thorns", 3));

            RunCombat(state);

            Assert.AreEqual(4, tank.CurrentHealth, "3 thorns - 2 armour");
        }

        [Test]
        public void Defend_ReducesSpellDamage()
        {
            var bolt = ScriptableObject.CreateInstance<SpellCardDefinition>();
            bolt.CardId = "bolt";
            bolt.Target = SpellTarget.AnyGuy;
            bolt.DamageAmount = 4;
            CardCatalogRuntime.Configure(new CardDefinition[] { bolt });
            var state = BeforeCombat();   // P0's spell turn
            var spell = CardFactory.Create(state, bolt, 0);
            state.Players[0].cardsInHand.Add(spell);
            var tank = PlaceGuy(state, 1, 0, 0, attack: 0, health: 5, abilities: ("defend", 3));

            var events = CommandResolver.Resolve(state, new PlayCardCommand(
                0, spell.InstanceId, LaneIndex: -1, TargetCardInstanceId: tank.InstanceId));

            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any());
            Assert.AreEqual(4, tank.CurrentHealth, "4 - 3 armour");
        }

        // ---------- draw on play ----------

        [Test]
        public void DrawKeyword_DrawsOnPlay()
        {
            var state = new GameState(seed: 42);
            CommandResolver.Resolve(state, new StartGameCommand(0));
            var p0 = state.Players[0];

            var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
            def.CardId = "initiate_test";
            def.DisplayName = "Initiate";
            def.EnergyCost = 1;
            def.BaseAttack = 1;
            def.BaseHealth = 1;
            def.Abilities.Add(new AbilityRef { Id = "draw", X = 1 });

            var card = CardFactory.Create(state, def, 0);
            p0.cardsInHand.Add(card);
            int handBefore = p0.cardsInHand.Count;
            int deckBefore = p0.Deck.Count;

            var events = CommandResolver.Resolve(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: 0));

            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any());
            Assert.AreEqual(1, events.OfType<CardDrawnEvent>().Count(), "played card drew 1");
            Assert.AreEqual(deckBefore - 1, p0.Deck.Count);
            Assert.AreEqual(handBefore - 1 + 1, p0.cardsInHand.Count, "one played out, one drawn in");
        }

        // ---------- starter decks from the catalog ----------

        [Test]
        public void StarterDecks_AreBuiltFromConfiguredCatalog()
        {
            var pool = new List<CardDefinition>();
            for (int i = 0; i < 12; i++)
            {
                var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
                def.CardId = $"pool_{i}";
                def.DisplayName = $"Pool {i}";
                def.EnergyCost = 1;
                def.BaseAttack = 1;
                def.BaseHealth = 2;
                pool.Add(def);
            }
            CardCatalogRuntime.Configure(pool);

            var state = new GameState(seed: 7);
            CommandResolver.Resolve(state, new StartGameCommand(0));

            foreach (var p in state.Players)
            {
                Assert.AreEqual(10, p.Deck.Count + p.cardsInHand.Count, $"P{p.Id} got a 10-card deck");
                foreach (var c in p.Deck.Concat(p.cardsInHand))
                {
                    StringAssert.StartsWith("pool_", c.DefinitionId, "cards must come from the catalog");
                    Assert.AreEqual(2, c.MaxHealth, "MaxHealth seeded from the definition");
                }
            }
        }

        [Test]
        public void StarterDecks_SameSeedSameDecks_WithCatalog()
        {
            var pool = new List<CardDefinition>();
            for (int i = 0; i < 15; i++)
            {
                var def = ScriptableObject.CreateInstance<GuyCardDefinition>();
                def.CardId = $"pool_{i}";
                def.EnergyCost = 1;
                def.BaseAttack = 1;
                def.BaseHealth = 1;
                pool.Add(def);
            }
            CardCatalogRuntime.Configure(pool);

            var a = new GameState(seed: 9);
            CommandResolver.Resolve(a, new StartGameCommand(0));
            var b = new GameState(seed: 9);
            CommandResolver.Resolve(b, new StartGameCommand(0));

            CollectionAssert.AreEqual(
                a.Players[0].Deck.Select(c => c.DefinitionId).ToList(),
                b.Players[0].Deck.Select(c => c.DefinitionId).ToList(),
                "same seed must produce identical decks");
        }

        // ---------- bloodprice ----------

        [Test]
        public void BloodPrice_OwnerLosesHealthDirectly_NotAsDamage()
        {
            var state = new GameState(seed: 1);
            var player = state.Players[0];
            player.CurrentEnergy = 1;
            int startHealth = player.Health;

            // DefinitionId is in no catalog, so IsGuyCard treats it as a guy and
            // it plays through the guy path where OnPlay abilities fire. Slot 0 is
            // P0's main action slot (Rotation.IsMainActionSlot[0]), so a guy is legal.
            var guy = new CardInstance
            {
                InstanceId = state.NextCardInstanceId++,
                DefinitionId = "bloodprice_test",
                OwnerId = 0,
                CurrentAttack = 1,
                CurrentHealth = 1,
                MaxHealth = 1,
                CurrentCost = 0,
            };
            guy.Abilities.Add(new AbilityRef { Id = "bloodprice", X = 3 });
            player.cardsInHand.Add(guy);

            var events = CommandResolver.Resolve(
                state, new PlayCardCommand(0, guy.InstanceId, LaneIndex: 0));

            Assert.IsFalse(events.OfType<CommandRejectedEvent>().Any(), "play should be accepted");
            Assert.AreEqual(startHealth - 3, player.Health, "owner pays 3 health on play");
            Assert.AreEqual(1, events.OfType<PlayerLostHealthEvent>().Count(),
                "emits exactly one PlayerLostHealthEvent");
            Assert.IsFalse(events.OfType<PlayerDamagedEvent>().Any(),
                "blood price is a cost, not damage — no PlayerDamagedEvent");
        }

        // ---------- lifesteal (heals the hero, never the guy) ----------

        [Test]
        public void Lifesteal_HealsItsOwnersHero_NotTheAttacker([Values(0, 1)] int seat)
        {
            var state = new GameState(seed: 1);
            var owner = state.Players[seat];
            owner.Health = 10;
            var attacker = PlaceGuy(state, seat, 0, 0, attack: 3, health: 10, abilities: ("lifesteal", 1));
            attacker.CurrentHealth = 5;
            var blocker = PlaceGuy(state, 1 - seat, 0, 0, attack: 0, health: 10);

            RunCombat(state);

            Assert.AreEqual(7, blocker.CurrentHealth, "blocker took the 3 attack");
            Assert.AreEqual(13, owner.Health, "healed for damage dealt (3) * X (1)");
            Assert.AreEqual(5, attacker.CurrentHealth, "the guy itself heals nothing");
        }

        [Test]
        public void Lifesteal_ScalesWithX_AndIsCappedAtTheHerosMaxHealth()
        {
            var state = new GameState(seed: 1);
            var owner = state.Players[0];
            owner.Health = 10;
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 10, abilities: ("lifesteal", 2));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 10);

            RunCombat(state);
            Assert.AreEqual(16, owner.Health, "3 damage * 2");

            owner.Health = owner.MaxHealth - 1;
            RunCombat(state);
            Assert.AreEqual(owner.MaxHealth, owner.Health);
        }

        [Test]
        public void Lifesteal_AnAttackerKilledByThorns_StillHealsItsHero_AndStaysDead()
        {
            var state = new GameState(seed: 1);
            state.Players[0].Health = 10;
            // Attacker (2 hp) deals 3 to the blocker but takes 5 thorns back and dies.
            PlaceGuy(state, 0, 0, 0, attack: 3, health: 2, abilities: ("lifesteal", 1));
            PlaceGuy(state, 1, 0, 0, attack: 0, health: 5, abilities: ("thorns", 5));

            RunCombat(state);

            Assert.IsNull(state.Lanes[0].P1.Slots[0], "attacker died to thorns mid-attack");
            Assert.AreEqual(13, state.Players[0].Health, "the hit still landed");
        }
    }
}
