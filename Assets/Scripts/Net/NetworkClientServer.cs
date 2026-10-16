using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;
using Game.Client;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.State;

namespace Game.Net
{
    /// <summary>
    /// The joining side of an online game: forwards local actions to the host
    /// and displays whatever the host broadcasts — the room (RoomState) and,
    /// during a match, the state + events. Never runs CommandResolver itself:
    /// the host is the sole authority, so the two sides can't disagree, at the
    /// cost of a round trip before your own action shows (no prediction).
    ///
    /// One instance = one connection. Rejoining after a drop is a NEW instance
    /// given the SessionToken the first one was welcomed with (see
    /// GameController's rejoin loop); the host then sends the current state at once.
    /// </summary>
    public class NetworkClientServer : IGameServer, IDisposable
    {
        /// <summary>How long to wait for the host to pick up before giving up
        /// (the OS default is ~20 s — far too long to stare at "Connecting...").</summary>
        private const int ConnectTimeoutMs = 6000;

        public GameState State { get; private set; }
        public RoomState Room { get; private set; }
        public event Action<List<GameEvent>> OnEvents;

        /// <summary>Main thread: the host let us in (our player id).</summary>
        public event Action<int> OnWelcomed;
        /// <summary>Main thread: the room changed.</summary>
        public event Action<RoomState> OnRoomChanged;
        /// <summary>Main thread: a match began (or, rejoining, resumed) — State is set.</summary>
        public event Action OnMatchStarted;
        /// <summary>Main thread: the connection failed, was refused, or ended
        /// (reason, deliberate). Deliberate = the host turned us away or said
        /// goodbye — don't try to reconnect.</summary>
        public event Action<string, bool> OnDisconnected;

        public int LocalPlayerId { get; private set; } = -1;
        public string HostName { get; private set; }
        public string SessionToken { get; private set; }

        /// <summary>This connection is a rejoin into a match in progress.</summary>
        public bool Rejoined { get; private set; }

        public string Address { get; }
        public int Port { get; }

        private readonly string _playerName;
        private readonly string _heroId;
        private readonly string _fingerprint;
        private readonly string _rejoinToken;
        private readonly ClockSkew _clock = new ClockSkew();
        private NetChannel _channel;
        private bool _inMatch;   // from a match's first state until we go back to the room
        private volatile bool _disposed;
        private volatile string _pendingDisconnectReason;
        private volatile bool _pendingDeliberate;

        /// <param name="heroId">The hero to start with in the room (changeable there).</param>
        /// <param name="fingerprint">NetProtocol.Fingerprint of this build; the
        /// host refuses the join if it doesn't match its own.</param>
        /// <param name="rejoinToken">Coming back after a drop: the SessionToken
        /// of the connection that dropped.</param>
        public NetworkClientServer(string address, int port, string playerName, string heroId = null,
                                   string fingerprint = null, string rejoinToken = null)
        {
            Address = address;
            Port = port;
            _playerName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName;
            _heroId = heroId;
            _fingerprint = fingerprint;
            _rejoinToken = rejoinToken;
            new Thread(ConnectAndHandshake) { IsBackground = true, Name = "NetworkClientServer-Connect" }.Start();
        }

        private void ConnectAndHandshake()
        {
            TcpClient tcp = null;
            try
            {
                tcp = new TcpClient();
                var connect = tcp.ConnectAsync(Address, Port);
                if (!connect.Wait(ConnectTimeoutMs))
                    throw new TimeoutException("no answer from that address — check it, and that the game there is hosting");
                if (_disposed) { tcp.Close(); return; }

                var channel = new NetChannel(tcp);
                channel.OnMessage += HandleMessage;
                channel.OnDisconnected += reason => Fail(reason, deliberate: false);
                _channel = channel;
                channel.Send(new JoinRequestMessage
                {
                    PlayerName = _playerName,
                    HeroId = _heroId,
                    Fingerprint = _fingerprint,
                    RejoinToken = _rejoinToken,
                });
            }
            catch (Exception e)
            {
                try { tcp?.Close(); } catch { /* never connected */ }
                Fail(NetChannel.Describe(e), deliberate: false);
            }
        }

        /// <summary>Call once per frame from the main thread.</summary>
        public void Pump()
        {
            _channel?.Pump();

            if (_pendingDisconnectReason != null && !_disposed)
            {
                string reason = _pendingDisconnectReason;
                bool deliberate = _pendingDeliberate;
                _pendingDisconnectReason = null;
                _disposed = true;   // report once; this connection is finished
                _channel?.Dispose();
                OnDisconnected?.Invoke(reason, deliberate);
            }
        }

        /// <summary>Remembers why the connection ended — the first reason wins,
        /// so a host's goodbye isn't overwritten by the hang-up that follows it.</summary>
        private void Fail(string reason, bool deliberate)
        {
            if (_pendingDisconnectReason != null) return;
            _pendingDeliberate = deliberate;
            _pendingDisconnectReason = reason ?? "connection closed";
        }

        private void HandleMessage(NetMessage msg)
        {
            switch (msg)
            {
                case WelcomeMessage welcome:
                    LocalPlayerId = welcome.YourPlayerId;
                    HostName = welcome.HostName;
                    SessionToken = welcome.SessionToken;
                    Rejoined = welcome.Rejoined;
                    _channel?.StartHeartbeat();
                    OnWelcomed?.Invoke(LocalPlayerId);
                    break;

                case JoinRejectedMessage rejected:
                    Fail(rejected.Reason, deliberate: true);
                    break;

                case ByeMessage bye:
                    Fail(bye.Reason ?? "The host left.", deliberate: true);
                    break;

                case RoomStateMessage room:
                    Room = room.Room;
                    OnRoomChanged?.Invoke(Room);
                    break;

                case StateUpdateMessage update:
                    bool starting = false;
                    if (!_inMatch)
                    {
                        // A match's first state follows the room saying it's on; a
                        // stray state outside a match (e.g. the last one of a game
                        // we've already left) is ignored.
                        if (Room == null || !Room.MatchRunning) return;
                        _inMatch = true;
                        starting = true;
                    }
                    ClockSync.Rebase(update.State, _clock.Observe(update.HostUtcTicks));
                    State = update.State;
                    if (starting) OnMatchStarted?.Invoke();
                    OnEvents?.Invoke(update.Events ?? new List<GameEvent>());
                    break;
            }
        }

        // ------------------------------------------------------------------
        // Room actions (the host decides; its next RoomState shows the result)
        // ------------------------------------------------------------------

        public void SendHero(string heroId) => Send(new RoomHeroMessage { HeroId = heroId });
        public void SendName(string name) => Send(new RoomNameMessage { Name = name });
        public void SendReady(bool ready) => Send(new RoomReadyMessage { Ready = ready });
        public void SendChat(string text) => Send(new RoomChatMessage { Text = text });

        /// <summary>Leaves the results screen for the room (rematch).</summary>
        public void ReturnToRoom()
        {
            _inMatch = false;
            Send(new RoomReturnMessage());
        }

        /// <summary>
        /// IGameServer.Submit — sends the action to the host; there is no
        /// local resolution here, so State only changes once the host's
        /// echoed StateUpdateMessage arrives (see HandleMessage above).
        /// </summary>
        public void Submit(Command cmd) => Send(new SubmitCommandMessage { Command = cmd });

        private void Send(NetMessage msg)
        {
            if (!_disposed) _channel?.Send(msg);
        }

        /// <summary>Leaves on purpose: tells the host (so it doesn't wait for a
        /// rejoin), then hangs up. Raises no OnDisconnected.</summary>
        public void Leave(string reason = "Your opponent left.")
        {
            if (_disposed) return;
            _disposed = true;
            if (_channel != null) _channel.SendAndClose(new ByeMessage { Reason = reason });
        }

        public void Dispose()
        {
            _disposed = true;
            _channel?.Dispose();
        }
    }
}
