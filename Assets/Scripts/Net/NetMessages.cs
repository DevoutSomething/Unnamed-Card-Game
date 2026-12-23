using System.Collections.Generic;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.State;

namespace Game.Net
{
    /// <summary>
    /// Everything that can cross a NetChannel. Plain mutable-field classes
    /// (not records like Command/GameEvent) — these are wire DTOs owned by
    /// this layer, not game-rule types, so there's no reason for them to be
    /// immutable. Polymorphic dispatch (which concrete message arrived) goes
    /// through NetJson's TypeNameHandling, same as Command/GameEvent.
    /// </summary>
    public abstract class NetMessage { }

    // ---- Both ways ----

    /// <summary>"Still here." Sent every few seconds by a background timer once
    /// the handshake is done, so a peer that vanished without hanging up (crash,
    /// sleep, Wi-Fi gone) is noticed by the silence. Never surfaced to the game.</summary>
    public class HeartbeatMessage : NetMessage
    {
        /// <summary>The sender's own clock; the receiver sends it straight back as
        /// Pong, which is how NetChannel.PingMs is measured. 0 = not set.</summary>
        public long Ping;
        public long Pong;
    }

    /// <summary>A deliberate goodbye ("left the match", "closed the room"), sent
    /// just before hanging up — so the other side shows why, and a guest doesn't
    /// try to reconnect to someone who left on purpose.</summary>
    public class ByeMessage : NetMessage
    {
        public string Reason;
    }

    // ---- Client -> Host ----

    /// <summary>First message a joining client sends, right after connecting.</summary>
    public class JoinRequestMessage : NetMessage
    {
        public string PlayerName;

        /// <summary>The hero the joining player wants to start with (they can
        /// change it in the room). Null = the host's default.</summary>
        public string HeroId;

        /// <summary>Their hero skin and equipped card arts, for that hero.</summary>
        public PlayerLook Look;

        /// <summary>NetProtocol.Fingerprint of the joining player's build. The
        /// host refuses a join whose fingerprint differs from its own (or is
        /// missing — an older build), since the two would play differently.</summary>
        public string Fingerprint;

        /// <summary>Set when coming back into a match after a dropped connection:
        /// the SessionToken the host handed out in the original WelcomeMessage.
        /// It's what lets the dropped guest — and nobody else — retake the seat.</summary>
        public string RejoinToken;
    }

    /// <summary>A local player action, forwarded to the host for resolution.</summary>
    public class SubmitCommandMessage : NetMessage
    {
        /// <summary>1, 2, 3... per connection. The host ignores one it has already
        /// handled and reports the last it did (StateUpdateMessage.AckSeq), so the
        /// guest knows when its click has been answered.</summary>
        public int Seq;
        public Command Command;
    }

    /// <summary>Room: the guest picks a different hero (ignored while they're Ready).</summary>
    public class RoomHeroMessage : NetMessage
    {
        public string HeroId;

        /// <summary>Equipped looks depend on the hero, so they come along with it.</summary>
        public PlayerLook Look;
    }

    /// <summary>Room: the guest renamed themselves (the host cleans it up and broadcasts it).</summary>
    public class RoomNameMessage : NetMessage
    {
        public string Name;
    }

    /// <summary>Room: the guest is (or is no longer) ready to start.</summary>
    public class RoomReadyMessage : NetMessage
    {
        public bool Ready;
    }

    /// <summary>Room: one chat line from the guest.</summary>
    public class RoomChatMessage : NetMessage
    {
        public string Text;
    }

    /// <summary>Room: the guest left the results screen and is back in the room (rematch).</summary>
    public class RoomReturnMessage : NetMessage { }

    // ---- Host -> Client ----

    /// <summary>Accepts a join: assigns the client's player id (always 1 — host is 0).</summary>
    public class WelcomeMessage : NetMessage
    {
        public int YourPlayerId;
        public string HostName;

        /// <summary>Keep it: presented as JoinRequestMessage.RejoinToken, it gets
        /// this guest back into the match after a dropped connection.</summary>
        public string SessionToken;

        /// <summary>True = back into a match in progress; its state follows at once.</summary>
        public bool Rejoined;
    }

    /// <summary>Turns a connection away, with a reason the joining player is
    /// shown as-is (game full, match in progress, different build...).</summary>
    public class JoinRejectedMessage : NetMessage
    {
        public string Reason;
    }

    /// <summary>The whole room (seats, ready flags, chat), sent on every change.
    /// The host owns it; the guest only ever displays it.</summary>
    public class RoomStateMessage : NetMessage
    {
        public RoomState Room;
    }

    /// <summary>
    /// The result of resolving one command (or the very first one, from
    /// StartGameCommand): full state snapshot + the event batch it produced.
    /// The first StateUpdateMessage after the room says MatchRunning is what
    /// starts the match on the guest — there's no separate MatchStarted message.
    /// </summary>
    public class StateUpdateMessage : NetMessage
    {
        public GameState State;
        public List<GameEvent> Events;

        /// <summary>The host's clock (UTC ticks) when this was sent. Every timer
        /// in GameState is a host-clock timestamp; the guest uses this to move
        /// them onto its own clock (ClockSync), so a PC whose clock is off by a
        /// minute still counts down — and opens the shop — on time.</summary>
        public long HostUtcTicks;

        /// <summary>The last of the guest's commands (SubmitCommandMessage.Seq) that
        /// is already reflected in this state — accepted or rejected.</summary>
        public int AckSeq;
    }
}
