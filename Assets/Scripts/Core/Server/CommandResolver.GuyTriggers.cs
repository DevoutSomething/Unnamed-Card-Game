using System.Collections.Generic;
using Game.Core.Abilities;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Lanes;
using Game.Core.State;

namespace Game.Core.Server
{
    /// <summary>Card effects that need the resolver's own tools (drawing, slots)
    /// but aren't part of handling one command.</summary>
    public static partial class CommandResolver
    {
        /// <summary>
        /// "Whenever this deals damage to the enemy hero": the guy's owner loses X
        /// life (recoil), then draws X (spoils) — Crimson Informant. The life goes
        /// even if a full hand stops the draw, and it can be lethal; the caller
        /// checks for the end of the game.
        /// </summary>
        internal static void ApplyOwnerHeroHitEffects(GameState state, CardInstance source, List<GameEvent> events)
        {
            var owner = state.Players[source.OwnerId];

            int life = AbilityRuntime.Sum(
                source, AbilityTrigger.OnDamageHero, AbilityEffect.LoseHealth, AbilityTarget.Owner);
            MutationHelper.LosePlayerHealth(owner, life, events);

            int draws = AbilityRuntime.Sum(
                source, AbilityTrigger.OnDamageHero, AbilityEffect.DrawCard, AbilityTarget.Owner);
            for (int i = 0; i < draws; i++)
                DrawCard(state, owner, events);
        }

        /// <summary>
        /// Darkpact (Shadow Broker): draw a card, lose life equal to what it costs,
        /// X times. A full hand draws nothing and so costs nothing; an empty deck's
        /// conjured card is paid for like any other. Stops once the player is dead.
        /// </summary>
        private static void DrawAndPayLife(GameState state, Player player, int count, List<GameEvent> events)
        {
            for (int i = 0; i < count && player.Health > 0; i++)
            {
                int before = player.cardsInHand.Count;
                DrawCard(state, player, events);
                if (player.cardsInHand.Count <= before) return;

                var drawn = player.cardsInHand[player.cardsInHand.Count - 1];
                MutationHelper.LosePlayerHealth(player, drawn.CurrentCost, events);
            }
        }

        // ---------------------------------------------------------------
        // Spell extras
        // ---------------------------------------------------------------

        /// <summary>The guy a SacrificeGuy spell (Ritual Dagger) is paid with: the
        /// caster's own, alive, on the board, and not the spell's own target —
        /// that would leave the spell with nothing to hit.</summary>
        private static bool TryResolveSacrifice(
            GameState state, PlayCardCommand cmd, Player caster, CardInstance target,
            out CardInstance sacrifice, out string error)
        {
            error = null;
            sacrifice = cmd.SacrificeCardInstanceId < 0 ? null : state.FindCardInLanes(cmd.SacrificeCardInstanceId);
            if (sacrifice == null || sacrifice.CurrentHealth <= 0 || sacrifice.OwnerId != caster.Id)
                error = "choose one of your guys on the board to sacrifice";
            else if (target != null && target.InstanceId == sacrifice.InstanceId)
                error = "you can't sacrifice the guy you're targeting";

            if (error != null) sacrifice = null;
            return error == null;
        }

        /// <summary>Is the slot named by a MovesTarget spell (Shadow Step) somewhere the
        /// guy can go: an exact, empty slot on the caster's own side, any lane?</summary>
        private static bool TryResolveMoveSlot(GameState state, PlayCardCommand cmd, Player caster, out string error)
        {
            bool open = cmd.LaneIndex >= 0 && cmd.LaneIndex < state.Lanes.Length && cmd.SlotIndex >= 0
                        && state.Lanes[cmd.LaneIndex].SublaneOf(caster.Id).ResolveSlot(cmd.SlotIndex) == cmd.SlotIndex;
            error = open ? null : "choose an empty slot on your side to move to";
            return open;
        }

        /// <summary>
        /// Puts a fresh copy of a guy into the first empty slot of each of this
        /// player's lanes (Night of Knives); a full lane gets nothing. They aren't
        /// "played" — no OnPlay, no Restless, no Library draw — but they do stand in
        /// the lane, so its stat modifier and the "all your guys" augment apply.
        /// </summary>
        private static void SummonInEachLane(GameState state, Player player, string cardId, List<GameEvent> events)
        {
            var def = FindDefinition(cardId);
            if (def == null) return;

            int augmentBuff = AugmentRuntime.Sum(
                player, AbilityTrigger.Passive, AbilityEffect.BuffStats, AbilityTarget.OwnedGuys);

            foreach (var lane in state.Lanes)
            {
                var side = lane.SublaneOf(player.Id);
                int slot = side.FirstEmptySlot;
                if (slot < 0 || !CardFactory.TryCreate(state, def, player.Id, out var guy, out _)) continue;

                side.Place(guy, slot);
                events.Add(new CardPlacedOnBoardEvent(player.Id, guy.InstanceId, lane.Position, slot, player.Id));

                MutationHelper.ApplyStatModifier(guy, augmentBuff, augmentBuff, events);
                EnterLane(guy, lane, events);
            }
        }

        // ---------------------------------------------------------------
        // Moving
        // ---------------------------------------------------------------

        /// <summary>
        /// Restless (Skittish Cutthroat): the enemy of <paramref name="ownerId"/> just
        /// played a guy, so each of this player's restless guys jumps to a random
        /// other empty slot on their own side, any lane, front or back. With no empty
        /// slot it stays put.
        /// </summary>
        private static void MoveRestlessGuys(GameState state, int ownerId, List<GameEvent> events)
        {
            // Listed first: a guy moving into a later lane must not be moved again.
            var movers = new List<CardInstance>();
            foreach (var lane in state.Lanes)
                foreach (var card in lane.SublaneOf(ownerId).Cards)
                    if (card.CurrentHealth > 0 && AbilityRuntime.Sum(
                            card, AbilityTrigger.OnEnemyGuyPlayed, AbilityEffect.MoveToRandomSlot, AbilityTarget.Self) > 0)
                        movers.Add(card);

            foreach (var card in movers)
                MoveToRandomEmptySlot(state, card, events);
        }

        private static void MoveToRandomEmptySlot(GameState state, CardInstance card, List<GameEvent> events)
        {
            var empty = new List<(Lane lane, int slot)>();
            foreach (var lane in state.Lanes)
            {
                var slots = lane.SublaneOf(card.OwnerId).Slots;
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] == null) empty.Add((lane, i));
            }
            if (empty.Count == 0) return;

            var (toLane, toSlot) = state.Rng.Pick(empty);
            MoveToSlot(state, card, toLane, toSlot, events);
        }

        /// <summary>Moves a guy already on the board to an empty slot on its own side.
        /// Not "played": no OnPlay, no Restless, no Library draw. The only way a guy
        /// changes slot, so the lanes' stat modifiers are always handed over right.</summary>
        private static void MoveToSlot(GameState state, CardInstance card, Lane toLane, int toSlot, List<GameEvent> events)
        {
            Lane fromLane = null;
            int fromSlot = -1;
            foreach (var lane in state.Lanes)
            {
                var slots = lane.SublaneOf(card.OwnerId).Slots;
                for (int i = 0; i < slots.Length; i++)
                    if (slots[i] != null && slots[i].InstanceId == card.InstanceId) { fromLane = lane; fromSlot = i; }
            }
            if (fromLane == null) return;

            fromLane.SublaneOf(card.OwnerId).RemoveAt(fromSlot);
            toLane.SublaneOf(card.OwnerId).Place(card, toSlot);
            events.Add(new CardMovedEvent(
                card.InstanceId, fromLane.Position, fromSlot, toLane.Position, toSlot));

            if (toLane == fromLane) return;

            // A lane's stat modifier belongs to whoever stands in it: hand the old
            // one back and take the new one, exactly once each — ClearLaneType later
            // takes it off whoever is standing there.
            var left = LaneCatalog.Get(fromLane.LaneTypeId);
            if (left != null && left.HasStatModifier)
                MutationHelper.RemoveStatModifier(card, left.AttackModifier, left.HealthModifier, events);
            EnterLane(card, toLane, events);
        }

        /// <summary>A guy that arrived without being played takes the lane's stat
        /// modifier; a -1 health lane can kill it, same as playing it there.</summary>
        private static void EnterLane(CardInstance card, Lane lane, List<GameEvent> events)
        {
            var def = LaneCatalog.Get(lane.LaneTypeId);
            if (def == null || !def.HasStatModifier) return;
            MutationHelper.ApplyStatModifier(card, def.AttackModifier, def.HealthModifier, events);
            CombatResolver.ClearDeadInLane(lane, events);
        }
    }
}
