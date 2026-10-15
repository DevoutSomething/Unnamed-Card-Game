using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Game.Cards;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Server;
using Game.Core.State;
using UnityEngine;

namespace Game.Core.Tests
{
    /// <summary>
    /// Tutoring (Devil Tutor): pay energy + life, then pick any card from your
    /// own deck into your hand; the deck is shuffled after. Until you pick you
    /// can't play or end your phase. Most tests use the vanilla decks with
    /// PendingTutors set directly, so they need no card assets.
    /// </summary>
    public class TutorTests
    {
        [TearDown]
        public void Reset() => CardCatalogRuntime.Configure(null);

        private static List<GameEvent> Submit(GameState s, Command c) => CommandResolver.Resolve(s, c);
        private static bool Rejected(List<GameEvent> e) => e.OfType<CommandRejectedEvent>().Any();

        private static GameState NewGame()
        {
            var state = new GameState(11);
            Submit(state, new StartGameCommand(11));
            return state;
        }

        [Test]
        public void PickingMovesTheCardFromDeckToHand()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.PendingTutors = 1;
            var wanted = p0.Deck[p0.Deck.Count - 1];   // the bottom card: proves it's a real search
            int deck = p0.Deck.Count, hand = p0.cardsInHand.Count;

            var events = Submit(state, new ChooseTutorCardCommand(0, wanted.InstanceId));

            Assert.IsFalse(Rejected(events));
            Assert.IsTrue(p0.cardsInHand.Contains(wanted));
            Assert.IsFalse(p0.Deck.Contains(wanted));
            Assert.AreEqual(deck - 1, p0.Deck.Count);
            Assert.AreEqual(hand + 1, p0.cardsInHand.Count);
            Assert.AreEqual(0, p0.PendingTutors);
            Assert.AreEqual(1, events.OfType<CardTutoredEvent>().Count());
        }

        [Test]
        public void YouCantActUntilYouPick()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.PendingTutors = 1;
            Assert.IsTrue(Rejected(Submit(state, new EndPhaseCommand(0))), "must search first");
            Submit(state, new ChooseTutorCardCommand(0, p0.Deck[0].InstanceId));
            Assert.IsFalse(Rejected(Submit(state, new EndPhaseCommand(0))), "free again");
        }

        [Test]
        public void OnlyYourOwnDeck_AndOnlyWhenSearching()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            Assert.IsTrue(Rejected(Submit(state, new ChooseTutorCardCommand(0, p0.Deck[0].InstanceId))), "not searching");
            p0.PendingTutors = 1;
            Assert.IsTrue(Rejected(Submit(state, new ChooseTutorCardCommand(0, state.Players[1].Deck[0].InstanceId))),
                "not the opponent's deck");
            Assert.IsTrue(Rejected(Submit(state, new ChooseTutorCardCommand(0, p0.cardsInHand[0].InstanceId))),
                "not a card already in hand");
            Assert.AreEqual(1, p0.PendingTutors);
        }

        [Test]
        public void Fizzles_WhenTheDeckIsEmpty()
        {
            var state = NewGame();
            var p0 = state.Players[0];
            p0.PendingTutors = 1;
            p0.Deck.Clear();
            Submit(state, new ChooseTutorCardCommand(0, -1));   // any command re-checks
            Assert.AreEqual(0, p0.PendingTutors, "nothing to search -> nothing owed");
        }

        /// Needs Unity (ScriptableObject): the real spell, cast on a spell turn.
        [Test]
        public void DevilTutor_CostsTwoEnergyAndTwoLife_ThenSearches()
        {
            var tutor = ScriptableObject.CreateInstance<SpellCardDefinition>();
            tutor.CardId = "devil_tutor";
            tutor.DisplayName = "Devil Tutor";
            tutor.EnergyCost = 2;
            tutor.Rarity = Rarity.Mythic;
            tutor.Archetypes = new List<Archetype> { Archetype.Colorless };
            tutor.Target = SpellTarget.None;
            tutor.LifeCost = 2;
            tutor.TutorCount = 1;
            var defs = new List<CardDefinition> { tutor };
            for (int i = 0; i < 10; i++)
            {
                var g = ScriptableObject.CreateInstance<GuyCardDefinition>();
                g.CardId = $"guy_{i}"; g.DisplayName = g.CardId; g.EnergyCost = 1; g.BaseAttack = 1; g.BaseHealth = 1;
                defs.Add(g);
            }
            CardCatalogRuntime.Configure(defs);

            var state = new GameState(11);
            Submit(state, new StartGameCommand(11));
            // To P1's spell turn: slot 0 (P1 main) -> 1 -> 2 -> 3 (P1 spell).
            Submit(state, new EndPhaseCommand(0));
            Submit(state, new EndPhaseCommand(1));
            Submit(state, new EndPhaseCommand(1));
            var p0 = state.Players[0];
            p0.CurrentEnergy = 5;
            var card = CardFactory.Create(state, tutor, 0);
            p0.cardsInHand.Add(card);
            int hp = p0.Health;

            var events = Submit(state, new PlayCardCommand(0, card.InstanceId, LaneIndex: -1));

            Assert.IsFalse(Rejected(events), string.Join("; ", events.OfType<CommandRejectedEvent>().Select(r => r.Reason)));
            Assert.AreEqual(3, p0.CurrentEnergy, "2 energy");
            Assert.AreEqual(hp - 2, p0.Health, "and 2 life");
            Assert.AreEqual(1, p0.PendingTutors, "now searching the deck");
            Assert.AreEqual(1, events.OfType<TutorRequiredEvent>().Count());
        }
    }
}
