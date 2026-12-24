using System.Collections.Generic;
using Game.Cards;
using Game.Client.View;
using Game.Core.Commands;
using Game.Core.State;

namespace Game.Client
{
    /// <summary>
    /// Spells that cost a guy (SpellCardDefinition.SacrificeGuy — Ritual Dagger).
    /// The spell is aimed exactly like any other; then, before anything is sent,
    /// the player picks which of their own guys dies for it (SacrificePicker).
    /// The pick is purely local: the server only ever sees one complete
    /// PlayCardCommand, so cancelling costs nothing and there is no half-cast
    /// spell to keep in sync online. The resolver stays the referee — the checks
    /// here only avoid asking for a guy when the answer couldn't matter.
    ///
    /// Spells that move a guy ask for a slot the same way (GameController.Move.cs)
    /// and share the waiting cast below.
    /// </summary>
    public partial class GameController
    {
        private SacrificePicker _sacrifice;

        // The cast waiting for its guy (or slot). Ids, never instances: an online
        // guest's state is replaced by every update from the host.
        private int _castSpellId, _castTargetCardId, _castTargetPlayerId;
        private int _castPlayerId, _castSlotIndex, _castRotationIndex;
        private readonly List<int> _castCandidateIds = new List<int>();

        private bool PickingSacrifice => _sacrifice != null && _sacrifice.IsOpen;

        /// <summary>
        /// Called with every spell cast. False = nothing to pick, send it as it is.
        /// True = handled here: the picker is up, or the player was told why not.
        /// </summary>
        private bool TryBeginSacrifice(CardInstance card, int targetCardInstanceId, int targetPlayerId)
        {
            if (!(_db?.Get(card.DefinitionId) is SpellCardDefinition def) || !def.SacrificeGuy) return false;

            var state = _server.State;
            int casterId = ActingPlayerId;

            // Doomed whatever guy is picked (wrong turn, no energy, bad target):
            // send it, so the resolver's own reason is what the player reads.
            if (!CouldCast(state, casterId, card.InstanceId, def, targetCardInstanceId, targetPlayerId)) return false;
            if (WaitingOnHost()) return true;

            HoldCast(state, casterId, card.InstanceId, def, targetCardInstanceId, targetPlayerId);

            _castCandidateIds.Clear();
            foreach (var guy in SacrificeCandidates(state)) _castCandidateIds.Add(guy.InstanceId);
            if (_castCandidateIds.Count == 0)
            {
                var target = state.FindCardInLanes(_castTargetCardId);
                _board.ShowMessage(target != null && target.OwnerId == casterId
                    ? $"{def.DisplayName} needs another guy to sacrifice — it can't be the one you're targeting"
                    : $"{def.DisplayName} needs one of your guys to sacrifice — you have none on the board");
                return true;
            }

            string aim = !def.NeedsTarget ? def.DisplayName : $"{def.DisplayName}  →  {TargetName(state)}";
            _sacrifice.Open($"<b>{aim}</b>\nClick one of your glowing guys: it dies to pay for the spell.\n" +
                            "<color=#A0A8B8>Nothing is spent until you pick. Esc or right click cancels.</color>");
            return true;
        }

        /// <summary>Guest, last move still unanswered: this screen may be out of date,
        /// so don't open a pick on it. Says so.</summary>
        private bool WaitingOnHost()
        {
            if (_clientServer == null || !ReferenceEquals(_server, _clientServer) || !_clientServer.AwaitingHost) return false;
            _board.ShowMessage("Still sending your last move...");
            return true;
        }

        /// <summary>Remembers a cast while the player makes its extra pick.</summary>
        private void HoldCast(GameState state, int casterId, int spellId, SpellCardDefinition def,
                              int targetCardInstanceId, int targetPlayerId)
        {
            _castSpellId = spellId;
            // An untargeted spell arrives with whatever it was dropped on; that
            // guy isn't its target, so it may still be the one sacrificed.
            _castTargetCardId = def.NeedsTarget ? targetCardInstanceId : -1;
            _castTargetPlayerId = def.NeedsTarget ? targetPlayerId : -1;
            _castPlayerId = casterId;
            _castSlotIndex = state.SlotIndex;
            _castRotationIndex = state.RotationIndex;
        }

        /// <summary>Everything about the cast except the extra pick, as the resolver
        /// will check it (HandlePlayCard / TryResolveSpellTarget).</summary>
        private static bool CouldCast(GameState state, int casterId, int spellId, SpellCardDefinition def,
                                      int targetCardId, int targetPlayerId)
        {
            if (state.IsGameOver || state.CurrentSlotType != SlotType.Action ||
                state.ActivePlayerId != casterId || state.IsMainActionSlot) return false;

            var player = state.Players[casterId];
            var spell = player.cardsInHand.Find(c => c.InstanceId == spellId);
            if (spell == null || player.HasPendingChoice || spell.CurrentCost > player.CurrentEnergy) return false;

            if (!def.NeedsTarget) return true;
            if (targetPlayerId >= 0) return def.Target == SpellTarget.AnyCharacter;

            var target = state.FindCardInLanes(targetCardId);
            return target != null && target.CurrentHealth > 0
                   && def.CanTargetGuyOf(target.OwnerId, casterId)
                   && (!def.Destroy || def.CanDestroy(target));
        }

        /// <summary>The caster's living guys, minus the spell's own target.</summary>
        private List<CardInstance> SacrificeCandidates(GameState state)
        {
            var guys = new List<CardInstance>();
            foreach (var lane in state.Lanes)
                foreach (var guy in lane.SublaneOf(_castPlayerId).Slots)
                    if (guy != null && guy.CurrentHealth > 0 && guy.InstanceId != _castTargetCardId)
                        guys.Add(guy);
            return guys;
        }

        private string TargetName(GameState state)
        {
            if (_castTargetPlayerId >= 0) return _castTargetPlayerId == _castPlayerId ? "your hero" : "the enemy hero";
            var target = state.FindCardInLanes(_castTargetCardId);
            return target == null ? "?" : _db?.Get(target.DefinitionId)?.DisplayName ?? target.DefinitionId;
        }

        /// <summary>
        /// Can the waiting cast still go ahead? Not once the slot or the acting
        /// player changed (turn ended, hot-seat handover), the match ended, or the
        /// spell or its target is gone.
        /// </summary>
        private bool HeldCastStillValid(GameState state, out CardInstance spell)
        {
            spell = null;
            if (state.IsGameOver || ActingPlayerId != _castPlayerId ||
                state.SlotIndex != _castSlotIndex || state.RotationIndex != _castRotationIndex) return false;

            spell = state.Players[_castPlayerId].cardsInHand.Find(c => c.InstanceId == _castSpellId);
            return spell != null && _db?.Get(spell.DefinitionId) is SpellCardDefinition def &&
                   CouldCast(state, _castPlayerId, _castSpellId, def, _castTargetCardId, _castTargetPlayerId);
        }

        /// <summary>Is the pick still the one the player was offered? Also off once
        /// the set of guys differs.</summary>
        private bool PickStillValid(GameState state, out CardInstance spell, out List<CardInstance> candidates)
        {
            candidates = null;
            if (!HeldCastStillValid(state, out spell)) return false;

            candidates = SacrificeCandidates(state);
            if (candidates.Count != _castCandidateIds.Count) return false;
            foreach (var guy in candidates)
                if (!_castCandidateIds.Contains(guy.InstanceId)) return false;
            return true;
        }

        /// <summary>Per frame, before Update's early-outs (a finished match must close it too).</summary>
        private void TickSacrifice()
        {
            if (!PickingSacrifice) return;
            var state = _server?.State;
            if (state == null || _board == null || !_board.Visible)
            {
                _sacrifice.Close();
                return;
            }
            if (SacrificePicker.CancelPressed())
            {
                CancelSacrifice();
                return;
            }
            if (!PickStillValid(state, out var spell, out var candidates))
            {
                AbandonSacrifice(state);
                return;
            }
            _sacrifice.Tick(spell, candidates, Animating);
        }

        /// <summary>A glowing guy clicked: now the whole cast goes out as one command.</summary>
        private void OnSacrificePicked(int guyInstanceId)
        {
            if (!PickingSacrifice || Animating) return;
            var state = _server?.State;
            if (state == null || !PickStillValid(state, out _, out _) || !_castCandidateIds.Contains(guyInstanceId))
            {
                AbandonSacrifice(state);
                return;
            }

            if (!SendSpell(_castPlayerId, _castSpellId, _castTargetCardId, _castTargetPlayerId, guyInstanceId))
                return;   // guest, still waiting on the host: the picker stays up, click again
            _sacrifice.Close();
            Redraw();
        }

        private void CancelSacrifice()
        {
            _sacrifice.Close();
            _board.ShowMessage("");
        }

        private void AbandonSacrifice(GameState state)
        {
            _sacrifice.Close();
            SayCastWentStale(state);
        }

        /// <summary>The offer went stale under the player. Only worth a message if
        /// it's still their turn to try again.</summary>
        private void SayCastWentStale(GameState state)
        {
            if (state != null && !state.IsGameOver && ActingPlayerId == _castPlayerId &&
                state.SlotIndex == _castSlotIndex && state.RotationIndex == _castRotationIndex)
                _board.ShowMessage("The board changed — cast the spell again");
        }

        /// <summary>The one place a spell cast is sent, with or without an extra pick:
        /// a guy to sacrifice, or the slot to move the target to.
        /// False = not sent (see Act).</summary>
        private bool SendSpell(int casterId, int spellId, int targetCardInstanceId, int targetPlayerId,
                               int sacrificeCardInstanceId = -1, int laneIndex = -1, int slotIndex = -1)
        {
            if (!Act(new PlayCardCommand(
                casterId, spellId,
                LaneIndex: laneIndex, SlotIndex: slotIndex,
                TargetCardInstanceId: targetCardInstanceId,
                TargetPlayerId: targetPlayerId,
                SacrificeCardInstanceId: sacrificeCardInstanceId))) return false;
            _board.MarkSending(spellId);
            return true;
        }
    }
}
