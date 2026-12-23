using System;

namespace Game.Net
{
    /// <summary>
    /// One connection to the other player, as something that carries whole
    /// messages (byte arrays) both ways, in order, without losing any. HOW they
    /// travel is the implementation's business: TcpLink on a LAN, RelayLink over
    /// the internet. Everything above it (NetChannel, both servers, the game)
    /// is the same for all of them.
    ///
    /// The rules every link keeps:
    ///  - Send NEVER blocks: it's called on the game's main thread, and the
    ///    host's main thread is what runs the match for both players.
    ///  - OnMessage / OnClosed may be raised from any thread, and not before Start().
    ///  - OnClosed is raised at most once, and never because WE closed the link.
    /// </summary>
    public interface INetLink : IDisposable
    {
        event Action<byte[]> OnMessage;

        /// <summary>The connection ended from the far side or broke (the reason,
        /// in words a player understands).</summary>
        event Action<string> OnClosed;

        /// <summary>Begins delivering. Subscribe first, or early messages are lost.</summary>
        void Start();

        /// <summary>Queues one message. Safe from any thread; never waits.</summary>
        void Send(byte[] message);

        /// <summary>Delivers what's already queued, then hangs up. The link looks
        /// after itself from here on — nobody has to keep pumping it.</summary>
        void CloseAfterSending();

        /// <summary>Main thread, once per frame, for links that need it.</summary>
        void Pump();
    }

    /// <summary>Somewhere guests can connect to. A room can have several at once
    /// (the LAN and the internet relay); they all feed the same room.</summary>
    public interface INetListener : IDisposable
    {
        /// <summary>Main thread, once per frame.</summary>
        void Pump();

        /// <summary>The next newly connected guest, if there is one.</summary>
        bool TryAccept(out INetLink link);
    }
}
