using System.Collections.Generic;
using NUnit.Framework;
using Game.Core.Abilities;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using Game.Core.Util;

namespace Game.Core.Tests
{
    /// <summary>
    /// The dodge keyword: a chance to avoid a combat hit entirely.
    ///
    /// X is in TENS OF PERCENT (MutationHelper.DodgePercentPerX), so dodge:3 is a
    /// 30% chance and dodge:10 is flat immunity to guys. That unit choice is what
    /// keeps X inside the 1-10 band the costing model is tuned for.
    ///
    /// The chance tests lean on GameRng.Chance(p) being `NextDouble() &lt; p`, where
    /// NextDouble() is in [0, 1): p = 1.0 is therefore ALWAYS true and p = 0.0 is
    /// always false, which makes the two ends exactly testable rather than
    /// statistically testable. The middle is tested with a fixed seed over many
    /// trials, so it is deterministic too — a failure means the maths moved, not
    /// that the dice were unkind.
    ///
    /// Everything here builds plain CardInstances and registers its abilities
    /// directly, with no ScriptableObject and no JsonUtility, so these run outside
    /// the Unity Test Runner as well as inside it.
    /// </summary>
    public class DodgeTests
    {
        [SetUp]
        public void Configure()
        {
            var db = new AbilityDatabase();
            db.Register(new AbilityDefinition
            {
                AbilityId = "dodge",
                DisplayName = "Dodge",
                DescriptionTemplate = "{X}0% chance to avoid a combat hit entirely.",
                Trigger = AbilityTrigger.OnDamaged,
                Effect = AbilityEffect.DodgeDamage,
                Target = AbilityTarget.Self,
            });
            db.Register(new AbilityDefinition
            {
                AbilityId = "defend",
                Trigger = AbilityTrigger.OnDamaged,
                Effect = AbilityEffect.ReduceDamage,
                Target = AbilityTarget.Self,
            });
            db.Register(new AbilityDefinition
            {
                AbilityId = "thorns",
                Trigger = AbilityTrigger.OnDamaged,
                Effect = AbilityEffect.DealDamage,
                Target = AbilityTarget.Attacker,
            });
            AbilityRuntime.Configure(db);
        }

        [TearDown]
        public void Reset() => AbilityRuntime.Configure(null);

        // ---------- helpers ----------

        private static CardInstance Guy(int instanceId, int attack, int health,
                                        params (string id, int x)[] abilities)
        {
            var card = new CardInstance
            {
                InstanceId = instanceId,
                DefinitionId = "test",
                OwnerId = 0,
                CurrentAttack = attack,
                CurrentHealth = health,
                MaxHealth = health,
            };
            foreach (var (id, x) in abilities)
                card.Abilities.Add(new AbilityRef { Id = id, X = x });
            return card;
        }

        /// <summary>Always dodges / never dodges, exactly — see the class comment.</summary>
        private static GameRng AnyRng() => new GameRng(1234);

        // ---------- the two certain ends ----------

        [Test]
        public void NoDodgeKeyword_TakesTheHitNormally()
        {
            var attacker = Guy(1, attack: 3, health: 3);
            var target = Guy(2, attack: 1, health: 5);
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(2, target.CurrentHealth, "no dodge keyword, so the hit lands");
            Assert.IsEmpty(Of<CardDodgedEvent>(events));
        }

        [Test]
        public void DodgeTen_IsFlatImmunityToGuys()
        {
            var attacker = Guy(1, attack: 7, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 10));   // 100%

            for (int i = 0; i < 200; i++)
            {
                var events = new List<GameEvent>();
                MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);
                Assert.AreEqual(5, target.CurrentHealth, $"hit {i} should have been dodged");
                Assert.AreEqual(1, Of<CardDodgedEvent>(events).Count);
            }
        }

        [Test]
        public void DodgeAboveTen_ClampsAndStillAlwaysDodges()
        {
            var attacker = Guy(1, attack: 4, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 25));   // 250% -> clamped

            var events = new List<GameEvent>();
            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(5, target.CurrentHealth);
            Assert.AreEqual(1, Of<CardDodgedEvent>(events).Count);
        }

        [Test]
        public void DodgeZero_NeverDodges()
        {
            var attacker = Guy(1, attack: 2, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 0));

            var events = new List<GameEvent>();
            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(3, target.CurrentHealth, "dodge:0 is not a dodge");
            Assert.IsEmpty(Of<CardDodgedEvent>(events));
        }

        // ---------- the middle, made deterministic by a fixed seed ----------

        [Test]
        public void DodgeFive_AvoidsRoughlyHalfOfTheHits()
        {
            var rng = new GameRng(seed: 20240617);
            int dodged = 0, trials = 2000;

            for (int i = 0; i < trials; i++)
            {
                var attacker = Guy(1, attack: 1, health: 3);
                var target = Guy(2, attack: 1, health: 5, ("dodge", 5));   // 50%
                var events = new List<GameEvent>();

                MutationHelper.DealCombatDamage(target, attacker, rng, events);
                if (target.CurrentHealth == 5) dodged++;
            }

            // A fixed seed makes this exact in practice; the band is wide enough
            // that only a real change to the maths can break it.
            Assert.That(dodged, Is.InRange(trials * 0.45, trials * 0.55),
                        $"50% dodge over {trials} hits should land near half, got {dodged}");
        }

        [Test]
        public void DodgeStacksAdditively()
        {
            // Two dodge:5 is 100%, not 75% — Sum() adds the X of every matching ability.
            var attacker = Guy(1, attack: 3, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 5));
            target.Abilities.Add(new AbilityRef { Id = "dodge", X = 5 });

            for (int i = 0; i < 100; i++)
            {
                var events = new List<GameEvent>();
                MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);
            }
            Assert.AreEqual(5, target.CurrentHealth, "5 + 5 = 100%, so nothing ever lands");
        }

        // ---------- what a dodge does to everything else ----------

        [Test]
        public void DodgedHit_ReflectsNoThorns()
        {
            // You weren't hit, so nothing that keys off being hit happens.
            var attacker = Guy(1, attack: 3, health: 4);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 10), ("thorns", 2));
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(5, target.CurrentHealth, "dodged");
            Assert.AreEqual(4, attacker.CurrentHealth, "thorns must not fire on a dodged hit");
        }

        [Test]
        public void DodgedHit_CarriesNoOverkill()
        {
            // The return value is the overflow combat uses for overkill; a dodge
            // has to report 0 or a dodged lethal hit would still hit the hero.
            var attacker = Guy(1, attack: 9, health: 3);
            var target = Guy(2, attack: 1, health: 2, ("dodge", 10));

            int overflow = MutationHelper.DealCombatDamage(
                target, attacker, AnyRng(), new List<GameEvent>());

            Assert.AreEqual(0, overflow);
            Assert.AreEqual(2, target.CurrentHealth);
        }

        [Test]
        public void DodgedHit_EmitsNoDamageEvent()
        {
            var attacker = Guy(1, attack: 3, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 10));
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.IsEmpty(Of<CardDamagedEvent>(events), "a dodge is not a 0-damage hit");
            var dodge = Of<CardDodgedEvent>(events)[0];
            Assert.AreEqual(2, dodge.CardInstanceId);
            Assert.AreEqual(1, dodge.AttackerCardId);
            Assert.AreEqual(3, dodge.DamageAvoided, "reports what the hit would have been");
        }

        [Test]
        public void ArmourAppliesFirst_AndReportsTheReducedDamageAsAvoided()
        {
            // defend trims the hit before dodge sees it, so DamageAvoided is the
            // number that would actually have landed.
            var attacker = Guy(1, attack: 5, health: 3);
            var target = Guy(2, attack: 1, health: 9, ("defend", 2), ("dodge", 10));
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(3, Of<CardDodgedEvent>(events)[0].DamageAvoided, "5 attack - 2 defend");
        }

        [Test]
        public void ArmourThatAbsorbsEverything_DoesNotCountAsADodge()
        {
            // The hit was already going nowhere, so it mustn't pop "DODGED" or
            // burn a roll — the full-armour path returns before dodge is reached.
            var attacker = Guy(1, attack: 2, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("defend", 5), ("dodge", 10));
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.AreEqual(5, target.CurrentHealth);
            Assert.IsEmpty(Of<CardDodgedEvent>(events));
        }

        [Test]
        public void ZeroAttackSwing_DoesNotCountAsADodge()
        {
            var attacker = Guy(1, attack: 0, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 10));
            var events = new List<GameEvent>();

            MutationHelper.DealCombatDamage(target, attacker, AnyRng(), events);

            Assert.IsEmpty(Of<CardDodgedEvent>(events), "nothing was coming, so nothing was dodged");
        }

        [Test]
        public void NoRng_DegradesToNeverDodging_RatherThanThrowing()
        {
            // A call site that forgets the rng must not take combat down mid-fight.
            var attacker = Guy(1, attack: 3, health: 3);
            var target = Guy(2, attack: 1, health: 5, ("dodge", 10));

            MutationHelper.DealCombatDamage(target, attacker, null, new List<GameEvent>());

            Assert.AreEqual(2, target.CurrentHealth);
        }

        // ---------- through the real combat resolver ----------

        [Test]
        public void DodgeSurvivesAFullCombat()
        {
            var state = new GameState(seed: 7, laneCount: 1, slotsPerSide: 2);
            var attacker = Guy(state.NextCardInstanceId++, attack: 4, health: 4);
            var ghost = Guy(state.NextCardInstanceId++, attack: 5, health: 1, ("dodge", 10));
            ghost.OwnerId = 1;
            state.Lanes[0].SublaneOf(0).Slots[0] = attacker;
            state.Lanes[0].SublaneOf(1).Slots[0] = ghost;

            var events = new List<GameEvent>();
            CombatResolver.Resolve(state, events);

            Assert.AreEqual(1, ghost.CurrentHealth, "a 1-health guy survives behind 100% dodge");
            Assert.AreEqual(0, attacker.CurrentHealth, "but it still swings back for 5");
            Assert.IsNotEmpty(Of<CardDodgedEvent>(events), "the dodge reaches the client as an event");
        }

        private static List<T> Of<T>(List<GameEvent> events) where T : GameEvent
        {
            var found = new List<T>();
            foreach (var e in events) if (e is T hit) found.Add(hit);
            return found;
        }
    }
}
