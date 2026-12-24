using System.Collections.Generic;
using Game.Cards;
using Game.Client.View;
using Game.Core.State;

namespace Game.Client
{
    /// <summary>
    /// Spells that move one of your guys (SpellCardDefinition.MovesTarget — Shadow
    /// Step). Drop the spell on the guy, then click the empty slot it goes to
    /// (SlotPicker). Like a sacrifice, the pick is purely local: one complete
    /// PlayCardCommand is sent at the end, and cancelling costs nothing. The
    /// waiting cast itself is shared with GameController.Sacrifice.cs.
    /// </summary>
    public partial class GameController
    {
        private SlotPicker _slotPicker;

        private bool PickingSlot => _slotPicker != null && _slotPicker.IsOpen;

        /// <summary>A spell is waiting for its extra pick: nothing else may be done under it.</summary>
        private bool PickingForSpell => PickingSacrifice || PickingSlot;

        /// <summary>False = not a moving spell (or one that can't be cast), send it as it is.
        /// True = handled here: the picker is up, or the player was told why not.</summary>
        private bool TryBeginMove(CardInstance card, int targetCardInstanceId, int targetPlayerId)
        {
            if (!(_db?.Get(card.DefinitionId) is SpellCardDefinition def) || !def.MovesTarget) return false;

            var state = _server.State;
            int casterId = ActingPlayerId;

            // Doomed whatever slot is picked: let the resolver say why.
            if (!CouldCast(state, casterId, card.InstanceId, def, targetCardInstanceId, targetPlayerId)) return false;
            if (WaitingOnHost()) return true;

            HoldCast(state, casterId, card.InstanceId, def, targetCardInstanceId, targetPlayerId);
            if (EmptySlots(state).Count == 0)
            {
                _board.ShowMessage($"{def.DisplayName} needs an empty slot on your side — your board is full");
                return true;
            }

            _slotPicker.Open($"<b>{def.DisplayName}  →  {TargetName(state)}</b>\nClick a glowing slot: it moves there.\n" +
                             "<color=#A0A8B8>Nothing is spent until you pick. Esc or right click cancels.</color>");
            return true;
        }

        /// <summary>Every empty slot on the caster's own side.</summary>
        private List<(int lane, int slot)> EmptySlots(GameState state)
        {
            var empty = new List<(int lane, int slot)>();
            for (int lane = 0; lane < state.Lanes.Length; lane++)
            {
                var slots = state.Lanes[lane].SublaneOf(_castPlayerId).Slots;
                for (int slot = 0; slot < slots.Length; slot++)
                    if (slots[slot] == null) empty.Add((lane, slot));
            }
            return empty;
        }

        /// <summary>Per frame, before Update's early-outs (a finished match must close it too).</summary>
        private void TickSlotPicker()
        {
            if (!PickingSlot) return;
            var state = _server?.State;
            if (state == null || _board == null || !_board.Visible)
            {
                _slotPicker.Close();
                return;
            }
            if (SacrificePicker.CancelPressed())
            {
                CancelMove();
                return;
            }
            if (!HeldCastStillValid(state, out _))
            {
                AbandonMove(state);
                return;
            }
            _slotPicker.Tick(_castPlayerId, _castTargetCardId, EmptySlots(state), Animating);
        }

        /// <summary>A glowing slot clicked: now the whole cast goes out as one command.</summary>
        private void OnMoveSlotPicked(int lane, int slot)
        {
            if (!PickingSlot || Animating) return;
            var state = _server?.State;
            if (state == null || !HeldCastStillValid(state, out _) || !EmptySlots(state).Contains((lane, slot)))
            {
                AbandonMove(state);
                return;
            }

            if (!SendSpell(_castPlayerId, _castSpellId, _castTargetCardId, _castTargetPlayerId,
                           laneIndex: lane, slotIndex: slot))
                return;   // guest, still waiting on the host: the picker stays up, click again
            _slotPicker.Close();
            Redraw();
        }

        private void CancelMove()
        {
            _slotPicker.Close();
            _board.ShowMessage("");
        }

        private void AbandonMove(GameState state)
        {
            _slotPicker.Close();
            SayCastWentStale(state);
        }
    }
}
