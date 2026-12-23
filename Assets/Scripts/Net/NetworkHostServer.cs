using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Game.Client;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.Server;
using Game.Core.State;

namespace Game.Net
{
    /// <summary>
    /// The authoritative side of an online game. It owns the ROOM (seats,
    /// heroes, ready, chat — see RoomState) and, once started, the MATCH (the
    /// real GameState + CommandResolver), with one guest connected to it.
    /// The host plays as player 0; the guest is always player 1.
    ///
    /// Every command — the host's own clicks and the guest's — is resolved here;
    /// the guest gets the resulting state + events as a StateUpdateMessage (the
    /// full state, so the two can never drift apart). Room changes go out as a
    /// RoomStateMessage. The guest never decides anything.
    ///
    /// CONNECTIONS. A new connection gets NetChannel.SilenceTimeoutMs to
    /// introduce itself (JoinRequestMessage); until it has, it can do nothing
    /// and holds no seat — so a stray connection can't lock the room. A guest
    /// whose connection drops mid-match keeps their seat: they, and only they
    /// (the SessionToken from their welcome proves it), can rejoin, and get the
    /// current state straight away — even before we've noticed the old connection
    /// die, which they often do first: the new one replaces it. Outside a match a dropped guest just frees
    /// the seat. A guest that leaves on purpose says so (ByeMessage).
    ///
    /// HOW guests connect is INetListener's business: TCP on the LAN from the
    /// start, and any other added with AddListener (the internet relay), all
    /// feeding this one room. Optionally shouts the room to the LAN (LanBeacon).
    ///
    /// WHAT A GUEST MAY SEND: its own player's moves, nothing else — see
    /// IsAllowedFromGuest. Its messages are size-limited, and one that crashes
    /// the rules costs it its seat, not the host its game.
    ///
    /// NOT hidden-information-safe: both hands and decks are sent to the guest
    /// (only the random seed is held back, see NetJson). Fine for playing with a
    /// trusted friend; a modified client could read the opponent's hand off the
    /// wire. BuildViewFor is the one place to change that.
    /// </summary>
    public class NetworkHostServer : IGameServer, IDisposable
    {
        public GameState State { get; private set; }
        public RoomState Room { get; } = new RoomState();
        public event Action<List<GameEvent>> OnEvents;

        /// <summary>Main thread: anything about the room changed (seats, heroes,
        /// ready, chat, a match starting or ending).</summary>
        public event Action<RoomState> OnRoomChanged;
        /// <summary>Main thread: a guest took the seat (their name).</summary>
        public event Action<string> OnGuestJoined;
        /// <summary>Main thread: the guest's connection dropped mid-match; their
        /// seat waits for them to rejoin (the reason).</summary>
        public event Action<string> OnGuestDropped;
        /// <summary>Main thread: the dropped guest is back in the match.</summary>
        public event Action OnGuestRejoined;
        /// <summary>Main thread: the guest is gone and the seat is free (reason,
        /// whether they left on purpose). Mid-match, that ends the match.</summary>
        public event Action<string, bool> OnGuestLeft;

        /// <summary>The LAN's TCP port (0 = not listening on the LAN).</summary>
        public int Port { get; }
        public string HostName { get; private set; }

        /// <summary>This build's NetProtocol.Fingerprint; a guest must match it to
        /// join. Null skips the check (tools/tests only).</summary>
        public string Fingerprint { get; }

        /// <summary>Something went wrong that the player needn't be told about but
        /// a log should have (an exception caused by the guest's input).</summary>
        public event Action<string> OnProblem;

        public bool GuestConnected => _guest != null;

        /// <summary>Round trip to the guest in ms; -1 = unknown.</summary>
        public int PingMs => _guest?.PingMs ?? -1;

        /// <summary>Start Match is allowed: a guest is here, in the room and ready,
        /// and no match is running.</summary>
        public bool CanStart => !Room.MatchRunning && _guest != null && Room.Guest.Taken &&
                                Room.Guest.InRoom && Room.Guest.Ready;

        /// <summary>The largest message a guest may send. Its biggest real one (a
        /// pack selection) is well under 1 KB. Easily changeable.</summary>
        public const int MaxGuestMessageBytes = 64 * 1024;

        /// <summary>Connections that haven't introduced themselves yet; more are
        /// turned away. Each has a time limit, so this frees itself.</summary>
        private const int MaxPending = 4;

        private readonly List<INetListener> _listeners = new List<INetListener>();
        private readonly List<NetChannel> _pending = new List<NetChannel>();   // connected, not yet introduced
        private readonly LanBeacon _beacon;
        private NetChannel _guest;
        private string _guestToken;
        private int _guestSeq;      // last command handled on the guest's current connection
        private bool _disposed;

        /// <param name="port">TCP port to listen on (0 = any free port, see Port;
        /// -1 = no TCP at all, only what AddListener adds).</param>
        /// <param name="heroId">The host's starting hero (changeable in the room).</param>
        /// <param name="advertiseOnLan">Shout the room to the local network.</param>
        /// <param name="look">The host's equipped arts and hero skin for that hero.</param>
        public NetworkHostServer(int port, string hostName, string fingerprint = null, string heroId = null,
                                 bool advertiseOnLan = false, PlayerLook look = null)
        {
            HostName = CleanName(hostName, "Host");
            Fingerprint = fingerprint;

            if (port >= 0)
            {
                var tcp = new TcpLinkListener(port, MaxGuestMessageBytes);
                Port = tcp.Port;
                _listeners.Add(tcp);
            }

            var host = Room.Host;
            host.Taken = host.Connected = host.InRoom = true;
            host.Name = HostName;
            host.HeroId = heroId;
            host.Look = PlayerLook.Clean(look);

            if (advertiseOnLan && Port > 0) _beacon = new LanBeacon(HostName, Port, fingerprint);
            UpdateBeacon();
        }

        /// <summary>Opens the room to guests arriving another way too. Owned (and
        /// eventually disposed) by this server from here on.</summary>
        public void AddListener(INetListener listener)
        {
            if (_disposed) listener.Dispose();
            else _listeners.Add(listener);
        }

        // ------------------------------------------------------------------
        // Addresses (for the room screen)
        // ------------------------------------------------------------------

        /// <summary>Best-effort local IPv4 addresses (every adapter).</summary>
        public static List<string> GetLocalAddresses()
        {
            var result = new List<string>();
            try
            {
                foreach (var ip in Dns.GetHostAddresses(Dns.GetHostName()))
                    if (ip.AddressFamily == AddressFamily.InterNetwork)
                        result.Add(ip.ToString());
            }
            catch { /* best-effort only */ }
            if (result.Count == 0) result.Add("127.0.0.1");
            return result;
        }

        /// <summary>The address of the adapter this PC actually uses (the one on
        /// the default route) — what someone on the same network should dial.
        /// A UDP "connect" picks the route without sending anything.</summary>
        public static IPAddress PrimaryLocalAddress()
        {
            try
            {
                using (var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Connect("8.8.8.8", 53);
                    return ((IPEndPoint)probe.LocalEndPoint).Address;
                }
            }
            catch
            {
                return IPAddress.TryParse(GetLocalAddresses()[0], out var ip) ? ip : IPAddress.Loopback;
            }
        }

        // ------------------------------------------------------------------
        // Connections
        // ------------------------------------------------------------------

        /// <summary>Call once per frame from the main thread.</summary>
        public void Pump()
        {
            if (_disposed) return;
            foreach (var listener in _listeners)
            {
                listener.Pump();
                while (listener.TryAccept(out var link))
                {
                    if (_pending.Count >= MaxPending) { link.Dispose(); continue; }
                    var channel = new NetChannel(link, MaxGuestMessageBytes);
                    channel.OnMessage += msg => HandleMessage(channel, msg);
                    channel.OnDisconnected += reason => HandleDisconnected(channel, reason);
                    _pending.Add(channel);
                }
            }

            foreach (var channel in _pending.ToList()) channel.Pump();
            _guest?.Pump();
        }

        private void HandleMessage(NetChannel from, NetMessage msg)
        {
            if (from != _guest)
            {
                // Before a join, the only thing a connection may do is introduce itself.
                if (msg is JoinRequestMessage join && _pending.Contains(from)) HandleJoin(from, join);
                return;
            }

            switch (msg)
            {
                case SubmitCommandMessage submit:
                    if (submit.Seq <= _guestSeq) break;   // already handled
                    _guestSeq = submit.Seq;
                    if (Room.MatchRunning && State != null && IsAllowedFromGuest(submit.Command))
                        ResolveFromGuest(submit.Command);
                    break;

                case RoomHeroMessage hero:
                    if (!Room.MatchRunning && !Room.Guest.Ready) SetHero(Room.Guest, hero.HeroId, hero.Look);
                    break;

                case RoomNameMessage rename:
                    Rename(Room.Guest, rename.Name);
                    break;

                case RoomReadyMessage ready:
                    if (Room.MatchRunning || !Room.Guest.InRoom || Room.Guest.Ready == ready.Ready) break;
                    Room.Guest.Ready = ready.Ready;
                    if (ready.Ready) AddLine(-1, null, $"{Room.Guest.Name} is ready.");
                    BroadcastRoom();
                    break;

                case RoomChatMessage chat:
                    AddChat(1, chat.Text);
                    break;

                case RoomReturnMessage _:
                    if (Room.MatchRunning || Room.Guest.InRoom) break;
                    Room.Guest.InRoom = true;
                    Room.Guest.Ready = false;
                    AddLine(-1, null, $"{Room.Guest.Name} is back in the room.");
                    BroadcastRoom();
                    break;

                case ByeMessage bye:
                    GuestGone(bye.Reason ?? "Your opponent left.", deliberate: true);
                    break;
            }
        }

        private void HandleJoin(NetChannel channel, JoinRequestMessage join)
        {
            void Reject(string reason)
            {
                _pending.Remove(channel);
                channel.SendAndClose(new JoinRejectedMessage { Reason = reason });
            }

            // Different builds would play differently (see NetProtocol): turn them
            // away now, with the reason, rather than start a broken match.
            if (Fingerprint != null && join.Fingerprint != Fingerprint)
            {
                Reject("Different game version from the host — you both need the same build " +
                       "(pull the latest, then Cards > Pipeline > Import All).");
                return;
            }

            bool rejoin = Room.MatchRunning && Room.Guest.Taken && !string.IsNullOrEmpty(join.RejoinToken) &&
                          join.RejoinToken == _guestToken;
            if (_guest != null && !rejoin)
            {
                Reject("This game already has two players.");
                return;
            }
            if (Room.MatchRunning && !rejoin)
            {
                Reject(Room.Guest.Taken
                    ? "A match is being played here — only the player who dropped out can rejoin it."
                    : "A match is being played here.");
                return;
            }

            _pending.Remove(channel);
            _guest?.Dispose();   // a rejoin that beat us to noticing the drop: the old line is dead
            _guest = channel;
            _guestSeq = 0;
            channel.StartHeartbeat();

            var seat = Room.Guest;
            if (rejoin)
            {
                seat.Connected = true;
            }
            else
            {
                _guestToken = Guid.NewGuid().ToString("N");
                seat = Room.Seats[1] = new RoomSeat
                {
                    Taken = true,
                    Connected = true,
                    InRoom = true,
                    Name = CleanName(join.PlayerName, "Guest"),
                };
                SetHero(seat, join.HeroId, join.Look, broadcast: false);
                if (seat.HeroId == null) seat.HeroId = Room.Host.HeroId;
            }

            channel.Send(new WelcomeMessage
            {
                YourPlayerId = 1,
                HostName = HostName,
                SessionToken = _guestToken,
                Rejoined = rejoin,
            });
            AddLine(-1, null, rejoin ? $"{seat.Name} reconnected." : $"{seat.Name} joined.");
            BroadcastRoom();

            if (rejoin)
            {
                // Straight back to where the match is — no waiting for the next move.
                if (State != null) _guest.Send(BuildViewFor(1, new List<GameEvent>()));
                OnGuestRejoined?.Invoke();
            }
            else
            {
                OnGuestJoined?.Invoke(seat.Name);
            }
        }

        private void HandleDisconnected(NetChannel channel, string reason)
        {
            if (channel == _guest)
            {
                GuestGone(reason, deliberate: false);
                return;
            }
            _pending.Remove(channel);
            channel.Dispose();
        }

        /// <summary>The guest's connection ended. Mid-match and not on purpose,
        /// the seat waits for a rejoin; otherwise it's free again.</summary>
        private void GuestGone(string reason, bool deliberate)
        {
            var channel = _guest;
            _guest = null;
            channel?.Dispose();

            var seat = Room.Guest;
            string name = seat.Name ?? "Your opponent";
            if (Room.MatchRunning && !deliberate)
            {
                seat.Connected = false;
                seat.Ready = false;
                AddLine(-1, null, $"{name} lost connection.");
                BroadcastRoom();
                OnGuestDropped?.Invoke(reason);
                return;
            }

            Room.Seats[1] = new RoomSeat();
            _guestToken = null;
            Room.MatchRunning = false;   // a guest who quit mid-match ends it
            AddLine(-1, null, $"{name} left.");
            BroadcastRoom();
            OnGuestLeft?.Invoke(reason, deliberate);
        }

        // ------------------------------------------------------------------
        // The room (host side)
        // ------------------------------------------------------------------

        /// <summary>The host picks a different hero (between matches only).</summary>
        public void SetHostHero(string heroId, PlayerLook look = null)
        {
            if (!Room.MatchRunning) SetHero(Room.Host, heroId, look);
        }

        /// <summary>One chat line from the host.</summary>
        public void SendChat(string text) => AddChat(0, text);

        /// <summary>The host renamed themselves (the LAN listing follows).</summary>
        public void SetHostName(string name)
        {
            if (!Rename(Room.Host, name)) return;
            HostName = Room.Host.Name;
            _beacon?.SetHostName(HostName);
        }

        /// <summary>Renames a seat (cleaned up the same way joins are) and tells
        /// the room. False if nothing changed.</summary>
        private bool Rename(RoomSeat seat, string name)
        {
            string clean = CleanName(name, null);
            if (clean == null || clean == seat.Name) return false;
            string old = seat.Name;
            seat.Name = clean;
            AddLine(-1, null, $"{old} is now {clean}.");
            BroadcastRoom();
            return true;
        }

        /// <summary>
        /// The host is back in the room: after a match (rematch), or abandoning
        /// one the guest can no longer finish (they left, or dropped and never
        /// came back). A dropped guest's seat is freed — there's nothing left to
        /// rejoin.
        /// </summary>
        public void ReturnToRoom()
        {
            if (Room.MatchRunning && _guest != null) return;   // the guest is mid-match: Close() ends it instead
            if (Room.MatchRunning || !Room.Guest.Connected)
            {
                Room.MatchRunning = false;
                if (_guest == null && Room.Guest.Taken)
                {
                    Room.Seats[1] = new RoomSeat();
                    _guestToken = null;
                }
            }
            State = null;
            Room.Host.InRoom = true;
            BroadcastRoom();
        }

        /// <summary>Host-only: begins a match with the room's heroes, once
        /// CanStart. <paramref name="draft"/> runs the keep-4-cut-4 ceremony
        /// first — both players at once, since each has their own screen.</summary>
        public bool StartMatch(int seed, bool draft = true)
        {
            if (!CanStart) return false;

            Room.MatchRunning = true;
            Room.Host.InRoom = Room.Guest.InRoom = false;
            Room.Guest.Ready = false;
            BroadcastRoom();   // the guest learns a match is on BEFORE its first state arrives

            State = new GameState(seed);
            ResolveAndBroadcast(new StartGameCommand(seed, new[] { Room.Host.HeroId, Room.Guest.HeroId }, draft,
                                                     SimultaneousDraft: true,
                                                     Looks: new[] { Room.Host.Look, Room.Guest.Look }));
            return true;
        }

        /// <summary>Changes a seat's hero and, with it, how that seat looks: the
        /// arts someone equips can differ per hero, so the two always arrive together.</summary>
        private void SetHero(RoomSeat seat, string heroId, PlayerLook look, bool broadcast = true)
        {
            // The same hero again is only news if it comes with a look: arts can be
            // changed without changing hero.
            if (string.IsNullOrEmpty(heroId) || (seat.HeroId == heroId && look == null)) return;
            // Only heroes this build knows (the fingerprint makes them the same on
            // both sides). No roster at all = headless tools: take it as given.
            var roster = HeroRuntime.Database.All;
            if (roster.Count > 0 && !roster.Any(h => h.HeroId == heroId)) return;
            seat.HeroId = heroId;
            seat.Look = PlayerLook.Clean(look);
            if (broadcast) BroadcastRoom();
        }

        private void AddChat(int seat, string text)
        {
            text = (text ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (text.Length == 0) return;
            if (text.Length > RoomState.MaxChatLength) text = text.Substring(0, RoomState.MaxChatLength);
            AddLine(seat, Room.Seats[seat].Name, text);
            BroadcastRoom();
        }

        private void AddLine(int seat, string name, string text)
        {
            Room.Chat.Add(new RoomChatLine { Seat = seat, Name = name, Text = text });
            while (Room.Chat.Count > RoomState.MaxChatLines) Room.Chat.RemoveAt(0);
        }

        private void BroadcastRoom()
        {
            _guest?.Send(new RoomStateMessage { Room = Room });
            UpdateBeacon();
            OnRoomChanged?.Invoke(Room);
        }

        private void UpdateBeacon()
        {
            _beacon?.SetStatus(Room.MatchRunning
                ? (Room.Guest.Taken && !Room.Guest.Connected ? "rejoin" : "playing")
                : (_guest != null ? "full" : "open"));
        }

        // ------------------------------------------------------------------
        // The match
        // ------------------------------------------------------------------

        /// <summary>IGameServer.Submit — the host's own local player's actions.</summary>
        public void Submit(Command cmd) => ResolveAndBroadcast(cmd);

        /// <summary>The guest is always player 1. Anything claiming to act as the
        /// host is refused, and so are the commands that belong to nobody's hand —
        /// starting a match, the timers, dev tools — whatever player id they claim.</summary>
        private static bool IsAllowedFromGuest(Command cmd)
        {
            switch (cmd)
            {
                case null:
                case StartGameCommand _:
                case DevCommand _:
                case ForceEndDraftCommand _:
                case ForceEndShopCommand _:
                case ForceEndAugmentCommand _:
                case ForceEndHandChoicesCommand _:
                    return false;
                default:
                    return cmd.PlayerId == 1;
            }
        }

        /// <summary>The rules reject bad moves politely; one that makes them THROW
        /// isn't a move our own game would send. The host keeps running and the
        /// guest is out. (Only the rules are guarded: an exception from the host's
        /// own screens is the host's bug, not the guest's doing.)</summary>
        private void ResolveFromGuest(Command cmd)
        {
            List<GameEvent> events;
            try
            {
                events = CommandResolver.Resolve(State, cmd);
            }
            catch (Exception e)
            {
                OnProblem?.Invoke($"The guest's {cmd.GetType().Name} broke the rules engine: {e}");
                _guest?.SendAndClose(new ByeMessage { Reason = "The host couldn't understand your game's last move." });
                GuestGone("Your opponent's game sent something invalid.", deliberate: true);
                return;
            }
            Broadcast(events);
        }

        private void ResolveAndBroadcast(Command cmd)
        {
            if (State == null) return;   // no match: nothing to resolve against
            Broadcast(CommandResolver.Resolve(State, cmd));
        }

        private void Broadcast(List<GameEvent> events)
        {
            OnEvents?.Invoke(events);
            if (State == null) return;   // handling the events ended the match
            _guest?.Send(BuildViewFor(1, events));

            // The match just ended: both players are on the results screen, and
            // a guest who'd dropped has nothing left to rejoin.
            if (Room.MatchRunning && State.IsGameOver)
            {
                Room.MatchRunning = false;
                Room.Host.InRoom = Room.Guest.InRoom = false;
                Room.Guest.Ready = false;
                if (_guest == null && Room.Guest.Taken)
                {
                    Room.Seats[1] = new RoomSeat();
                    _guestToken = null;
                }
                BroadcastRoom();
            }
        }

        /// <summary>
        /// What one player is sent: the ONLY way match state leaves this machine,
        /// so hiding the opponent's hand and decks later means building a redacted
        /// state (and events) here, and nowhere else. Today everyone sees all of
        /// it, minus the random seed (NetJson).
        /// </summary>
        private StateUpdateMessage BuildViewFor(int playerId, List<GameEvent> events) => new StateUpdateMessage
        {
            State = State,
            Events = events,
            HostUtcTicks = DateTime.UtcNow.Ticks,
            AckSeq = playerId == 1 ? _guestSeq : 0,
        };

        // ------------------------------------------------------------------
        // Shutting down
        // ------------------------------------------------------------------

        /// <summary>Closes the room: tells the guest why (so their game shows it
        /// and doesn't try to reconnect), then stops hosting.</summary>
        public void Close(string reason = "The host closed the game.")
        {
            var guest = _guest;
            _guest = null;
            guest?.SendAndClose(new ByeMessage { Reason = reason });
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            foreach (var listener in _listeners) listener.Dispose();
            _listeners.Clear();
            foreach (var channel in _pending) channel.Dispose();
            _pending.Clear();
            _guest?.Dispose();
            _guest = null;
            _beacon?.Dispose();
        }

        private static string CleanName(string name, string fallback)
        {
            name = (name ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (name.Length == 0) return fallback;
            return name.Length > RoomState.MaxNameLength ? name.Substring(0, RoomState.MaxNameLength) : name;
        }
    }
}
