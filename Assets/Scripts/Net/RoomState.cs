using System.Collections.Generic;
using Game.Core.State;

namespace Game.Net
{
    /// <summary>
    /// The pre-match room of an online game: who's in each seat, which hero
    /// they'll play, whether the guest is ready, and the chat. Owned by the host
    /// (NetworkHostServer changes it and broadcasts every change in a
    /// RoomStateMessage); the guest only ever displays the copy it was sent.
    ///
    /// The room outlives a match: after a game both players come back to it for
    /// a rematch, and while a match runs it remembers the guest's seat so a
    /// dropped guest can rejoin.
    /// </summary>
    public class RoomState
    {
        /// <summary>[0] = the host (player 0 in the match), [1] = the guest (player 1).</summary>
        public RoomSeat[] Seats = { new RoomSeat(), new RoomSeat() };

        /// <summary>A match is being played (started and not over yet). New
        /// players are turned away, and only the guest it started with may rejoin.</summary>
        public bool MatchRunning;

        /// <summary>Oldest first; trimmed to the last MaxChatLines by the host.</summary>
        public List<RoomChatLine> Chat = new List<RoomChatLine>();

        public const int MaxChatLines = 50;
        public const int MaxChatLength = 200;
        public const int MaxNameLength = 20;

        public RoomSeat Host => Seats[0];
        public RoomSeat Guest => Seats[1];
    }

    public class RoomSeat
    {
        /// <summary>Someone holds this seat — connected now, or dropped mid-match and allowed back.</summary>
        public bool Taken;
        public bool Connected;
        public string Name;
        public string HeroId;

        /// <summary>Their hero skin and equipped arts (cosmetic), for the seat's portrait and the match.</summary>
        public PlayerLook Look = new PlayerLook();

        /// <summary>The guest is ready to play; the host's Start waits for it.
        /// (The host has no Ready of its own: pressing Start is that.)</summary>
        public bool Ready;

        /// <summary>On the room screen — false while playing, or while still
        /// looking at the results of the last match.</summary>
        public bool InRoom;
    }

    public class RoomChatLine
    {
        /// <summary>0 / 1 = the seat that said it; -1 = the room itself ("X joined").</summary>
        public int Seat;
        public string Name;
        public string Text;
    }
}
