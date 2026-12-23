using System;
using System.Linq;
using System.Threading.Tasks;
using Game.Client.View;
using Game.Core.Commands;
using Game.Core.Heroes;
using Game.Net;
using UnityEngine;

namespace Game.Client
{
    /// <summary>
    /// GameController's online half: getting two players into a game and
    /// keeping them there.
    ///
    ///   Play Online screen  → Host a Game (opens a room, shouted to the LAN and
    ///                         opened to the internet through Unity Relay), or
    ///                         join one: from the list
    ///                         of games on your network, or with an invite code
    ///                         / IP address.
    ///   Room (RoomView)     → both players, their heroes, the guest's Ready, chat;
    ///                         the host starts. After a match, Back to Room = rematch.
    ///   During a match      → Menu ▸ Leave tells the other player. A guest whose
    ///                         connection drops reconnects by itself (with the
    ///                         session token from its welcome); the host waits,
    ///                         with End Match available. A deliberate leave
    ///                         (ByeMessage) is never mistaken for a drop.
    ///
    /// No rules here either — the host's NetworkHostServer owns the room and the
    /// match; this only moves screens and forwards clicks.
    /// </summary>
    public partial class GameController
    {
        // ---- knobs (easily changeable) ----
        private const float RejoinIntervalSeconds = 2f;
        private const int RejoinAttempts = 60;   // ~2 minutes of trying before giving up

        private LanBrowser _lanBrowser;
        private RoomView _room;
        private MatchOverlayView _overlay;

        // Guest: how to get back in after a dropped connection.
        private Func<Task<INetLink>> _rejoinDial;   // dials the same host the same way again
        private string _rejoinToken;
        private bool _rejoining;
        private int _rejoinAttempt;
        private float _nextRejoinAt;

        private const int LanConnectTimeoutMs = 6000;   // the OS default is ~20 s: far too long to stare at "Connecting..."

        // Host: the internet side of the room (Unity Relay). The LAN side is always there.
        private RelayListener _relay;
        private string _relayCode;
        private RoomView.InternetStage _relayStage;
        private string _relayText;

        // A move sent to the host and not answered yet (guest).
        private const float SendingBannerAfterSeconds = 0.6f;
        private bool _sendingShown, _sendingBanner;
        private float _sendingSince;

        /// <summary>An online game is going on (hosting, joined, or reconnecting).</summary>
        public bool IsOnline => _hostServer != null || _clientServer != null || _rejoining;

        // ------------------------------------------------------------------
        // Your name (shown to the other player; editable on the menu, the Play
        // Online screen and in the room — all the same name)
        // ------------------------------------------------------------------

        private const string PrefName = "ucg.playerName";

        public string PlayerName { get; private set; } = "Player";

        private void LoadPlayerName()
        {
            string saved = PlayerPrefs.GetString(PrefName, "").Trim();
            if (saved.Length == 0)
            {
                // First run: a name that isn't the same "Player" as everyone else's.
                saved = $"Player {UnityEngine.Random.Range(10, 100)}";
                PlayerPrefs.SetString(PrefName, saved);
                PlayerPrefs.Save();
            }
            PlayerName = saved;
        }

        /// <summary>Renames you everywhere: remembered, shown on every name field,
        /// and — in a room — sent to the other player. A blank name is ignored
        /// (the field just snaps back).</summary>
        public void SetPlayerName(string name)
        {
            name = (name ?? "").Replace('\n', ' ').Replace('\r', ' ').Trim();
            if (name.Length > RoomState.MaxNameLength) name = name.Substring(0, RoomState.MaxNameLength).Trim();
            if (name.Length > 0 && name != PlayerName)
            {
                PlayerName = name;
                PlayerPrefs.SetString(PrefName, name);
                PlayerPrefs.Save();
                if (_hostServer != null) _hostServer.SetHostName(name);
                else _clientServer?.SendName(name);
            }
            _lobby.RefreshName();
            RedrawRoom();
        }

        /// <summary>Banner buttons, left to right (the first is highlighted).</summary>
        private static (string, Action)[] Buttons(params (string label, Action onClick)[] buttons) => buttons;

        private string Fingerprint => NetProtocol.Fingerprint(_db.All);

        private RoomState CurrentRoom => _hostServer?.Room ?? _clientServer?.Room;
        private int MySeat => _hostServer != null ? 0 : 1;

        /// <summary>The host's Start Match is live (always false for a guest).</summary>
        public bool CanStartHosted => _hostServer?.CanStart ?? false;

        /// <summary>Per frame, from Update (before its match-only early-outs).</summary>
        private void TickOnline()
        {
            if (_lanBrowser != null && _lanBrowser.Pump())
                _lobby.SetLanGames(_lanBrowser.Games, _lanBrowser.Problem);
            _lobby?.Tick();

            TickRejoin();
            _overlay?.Tick();
            _room?.Tick();

            TickSending();

            if (_relay != null && _relay.Lost) OnRelayLost();
        }

        /// <summary>
        /// Sends a player's action to whoever resolves it. As the guest, one at a
        /// time: until the host answers, the screen still shows the moment before,
        /// so another click would be aimed at something that may have changed.
        /// False = not sent (still waiting for the last one).
        /// </summary>
        private bool Act(Command cmd)
        {
            if (_clientServer != null && ReferenceEquals(_server, _clientServer) &&
                _clientServer.AwaitingHost && !(cmd is SelectPackCardsCommand)) return false;
            _server.Submit(cmd);
            return true;
        }

        /// <summary>Shows a guest that the click landed, before the host's answer:
        /// End Phase says so at once; if the line is slow, a banner does too.</summary>
        private void TickSending()
        {
            bool awaiting = _clientServer != null && ReferenceEquals(_server, _clientServer) && _clientServer.AwaitingHost;
            if (awaiting != _sendingShown)
            {
                _sendingShown = awaiting;
                _sendingSince = Time.unscaledTime;
                _board?.SetSending(awaiting);
                if (!awaiting) Redraw();   // End Phase and the played card come back to life
            }
            if (awaiting && !_sendingBanner && !_overlay.BannerVisible &&
                Time.unscaledTime - _sendingSince > SendingBannerAfterSeconds)
            {
                _sendingBanner = true;
                _overlay.ShowBanner("Slow connection — sending your move...", UiKit.Warn, pulse: true);
            }
            else if (!awaiting && _sendingBanner)
            {
                _sendingBanner = false;
                if (!_rejoining) _overlay.HideBanner();
            }

            _board?.SetPing(_hostServer != null ? _hostServer.PingMs : _clientServer?.PingMs ?? -1);
        }

        // ------------------------------------------------------------------
        // Play Online screen
        // ------------------------------------------------------------------

        public void OnPlayOnlineClicked()
        {
            StartLanBrowser();
            _lobby.ShowOnline(null);
        }

        /// <summary>Back (or Cancel, mid-join) on the Play Online screen.</summary>
        public void OnOnlineBackClicked()
        {
            if (_clientServer != null)
            {
                // Cancelling a join in flight: stay on the screen.
                TeardownNetworking();
                _lobby.ShowOnline(null);
                return;
            }
            StopLanBrowser();
            _lobby.ShowMainMenu();
        }

        private void StartLanBrowser()
        {
            if (_lanBrowser != null) return;
            _lanBrowser = new LanBrowser(Fingerprint);
            _lobby.SetLanGames(_lanBrowser.Games, _lanBrowser.Problem);
        }

        private void StopLanBrowser()
        {
            _lanBrowser?.Dispose();
            _lanBrowser = null;
        }

        public void OnJoinLanClicked(LanGame game)
        {
            if (game == null || !game.Joinable) return;
            Connect(DialLan(game.Address, game.Port), $"{game.HostName}'s game", rejoinToken: null);
        }

        /// <summary>Join from the code box: the code from a friend's room, or an
        /// address ("192.168.1.12", "192.168.1.12:7777", "my-pc:7777").</summary>
        public void OnJoinCodeClicked(string text)
        {
            text = (text ?? "").Trim();
            string code = RelayRoom.CleanCode(text);
            if (code != null)
            {
                Connect(() => RelayRoom.JoinAsync(code), "the game", rejoinToken: null);
                return;
            }
            if (!TryParseAddress(text, out string host, out int joinPort))
            {
                _lobby.ShowOnline("Paste the code from your friend's room, or an address like 192.168.1.12:7777.");
                return;
            }
            Connect(DialLan(host, joinPort), $"{host}:{joinPort}", rejoinToken: null);
        }

        private static Func<Task<INetLink>> DialLan(string host, int joinPort) =>
            () => TcpLink.ConnectAsync(host, joinPort, LanConnectTimeoutMs);

        private static bool TryParseAddress(string text, out string host, out int port)
        {
            host = null;
            port = 7777;
            if (string.IsNullOrWhiteSpace(text)) return false;

            text = text.Trim();
            int splitAt = text.LastIndexOf(':');
            if (splitAt < 0)
            {
                host = text;
                return true;
            }

            host = text.Substring(0, splitAt);
            return int.TryParse(text.Substring(splitAt + 1), out port) && port > 0 && port <= 65535 &&
                   !string.IsNullOrEmpty(host);
        }

        /// <summary>Opens a connection as the guest — a fresh join, or (with a
        /// token) one attempt to get back into a match after a drop.</summary>
        private void Connect(Func<Task<INetLink>> dial, string label, string rejoinToken)
        {
            TeardownNetworking();
            EnsureHeroesPicked();
            var client = new NetworkClientServer(dial(), PlayerName, _selectedHeroIds[0],
                                                 Fingerprint, rejoinToken);
            _clientServer = client;
            client.OnWelcomed += _ => OnJoinedRoom(client, dial);
            client.OnRoomChanged += _ => { if (client == _clientServer) RedrawRoom(); };
            client.OnMatchStarted += () => OnGuestMatchStarted(client);
            client.OnDisconnected += (reason, deliberate) => OnGuestConnectionEnded(client, label, reason, deliberate);
            if (rejoinToken == null) _lobby.SetConnecting($"Connecting to {label}...");
        }

        private void OnJoinedRoom(NetworkClientServer client, Func<Task<INetLink>> dial)
        {
            if (client != _clientServer) return;
            _rejoinDial = dial;
            _rejoinToken = client.SessionToken;
            if (client.Rejoined) return;   // straight back into the match: its state follows at once

            StopLanBrowser();
            _lobby.Hide();
            ShowRoom();
        }

        private void OnGuestMatchStarted(NetworkClientServer client)
        {
            if (client != _clientServer) return;
            bool wasRejoin = _rejoining;
            _rejoining = false;
            _actingPlayerId = client.LocalPlayerId;
            UseServer(client);
            BeginMatchView();
            if (wasRejoin)
                _overlay.ShowBanner("Reconnected — you're back in the match.", UiKit.Good, autoHideSeconds: 3f);
            else
                _overlay.HideBanner();
        }

        /// <summary>The guest's connection ended — refused, dropped, or the host
        /// said goodbye. Mid-match and unexpected: try to get back in. Otherwise
        /// back out, saying why.</summary>
        private void OnGuestConnectionEnded(NetworkClientServer client, string label, string reason, bool deliberate)
        {
            if (client != _clientServer) return;
            bool welcomed = client.LocalPlayerId >= 0;
            bool inMatch = ReferenceEquals(_server, client) && _board != null && _board.Visible &&
                           client.State != null && !client.State.IsGameOver;
            client.Dispose();
            _clientServer = null;

            if (_rejoining)
            {
                // One reconnect attempt failed. Refused outright (the match is over,
                // or gone): stop. Otherwise TickRejoin tries again shortly.
                if (deliberate)
                {
                    _rejoining = false;
                    _overlay.ShowBanner($"The match has ended — couldn't get back in. {reason}", UiKit.Bad, blockInput: true,
                                        buttons: Buttons(("Main Menu", () => ExitToMenu(null))));
                }
                return;
            }

            if (inMatch && !deliberate && _rejoinToken != null)
            {
                BeginRejoin();
                return;
            }

            if (inMatch || (_board != null && _board.Visible))
            {
                // The host left (or the line died at the results screen): nothing to come back to.
                ExitToMenu(deliberate ? reason : $"Lost connection to the host ({reason}).");
                return;
            }

            if (!welcomed)
            {
                // Never got in: stay on Play Online and say why.
                // Name what was actually dialled: when the box held a stray character
                // or a space for a colon, seeing the address is what gives it away.
                string message = deliberate ? reason
                    : $"Couldn't connect to {UiKit.BreakLongWords(label)}: {reason}.";
                Debug.Log($"join failed: {label} — {reason}");
                StartLanBrowser();
                _lobby.ShowOnline(message);
                return;
            }

            // In the room.
            _room.Hide();
            StartLanBrowser();
            _lobby.ShowOnline(deliberate ? reason : $"Lost connection to the host ({reason}).");
        }

        // ------------------------------------------------------------------
        // Rejoin (guest)
        // ------------------------------------------------------------------

        private void BeginRejoin()
        {
            _rejoining = true;
            _rejoinAttempt = 0;
            _nextRejoinAt = Time.unscaledTime + 0.5f;
            ShowRejoinBanner();
        }

        private void ShowRejoinBanner()
        {
            string attempt = _rejoinAttempt > 1 ? $"  (attempt {_rejoinAttempt})" : "";
            _overlay.ShowBanner($"Connection lost — reconnecting to the host...{attempt}", UiKit.Warn,
                                pulse: true, blockInput: true, buttons: Buttons(("Leave", () => ExitToMenu(null))));
        }

        private void TickRejoin()
        {
            if (!_rejoining || _clientServer != null || Time.unscaledTime < _nextRejoinAt) return;
            if (_rejoinAttempt >= RejoinAttempts)
            {
                _rejoining = false;
                _overlay.ShowBanner("The match has ended — the host can't be reached.", UiKit.Bad, blockInput: true,
                                    buttons: Buttons(("Main Menu", () => ExitToMenu(null))));
                return;
            }
            _rejoinAttempt++;
            _nextRejoinAt = Time.unscaledTime + RejoinIntervalSeconds;
            ShowRejoinBanner();
            Connect(_rejoinDial, null, _rejoinToken);
        }

        // ------------------------------------------------------------------
        // Hosting
        // ------------------------------------------------------------------

        public void OnHostClicked()
        {
            StopLanBrowser();
            TeardownNetworking();
            EnsureHeroesPicked();
            NetworkHostServer host;
            try
            {
                // The fingerprint turns away a guest on a different build (see NetProtocol).
                host = new NetworkHostServer(port, PlayerName, Fingerprint, _selectedHeroIds[0],
                                             advertiseOnLan: true);
            }
            catch (Exception e)
            {
                StartLanBrowser();
                _lobby.ShowOnline($"Couldn't host on port {port} ({e.Message}). Is another copy of the game already hosting?");
                return;
            }

            _hostServer = host;
            host.OnRoomChanged += _ => { if (host == _hostServer) RedrawRoom(); };
            host.OnGuestDropped += reason => { if (host == _hostServer) OnHostGuestDropped(); };
            host.OnGuestRejoined += () =>
            {
                if (host == _hostServer)
                    _overlay.ShowBanner("Your opponent reconnected.", UiKit.Good, autoHideSeconds: 3f);
            };
            host.OnGuestLeft += (reason, deliberate) =>
            {
                if (host == _hostServer) OnHostGuestLeft(deliberate ? reason : "Your opponent disconnected.");
            };

            host.OnProblem += problem => Debug.LogError(problem);

            _lobby.Hide();
            ShowRoom();
            OpenToInternet();
        }

        /// <summary>Gets the room its internet code. Failing leaves a perfectly
        /// good LAN room, with the reason and a Try Again button.</summary>
        public async void OpenToInternet()
        {
            var host = _hostServer;
            if (host == null || _relayStage == RoomView.InternetStage.Working) return;
            SetRelay(RoomView.InternetStage.Working, null, "Getting a code for friends on other networks...");
            try
            {
                var (listener, code) = await RelayRoom.HostAsync(NetworkHostServer.MaxGuestMessageBytes);
                if (host != _hostServer) { listener.Dispose(); return; }   // the room closed meanwhile
                host.AddListener(listener);
                _relay = listener;
                SetRelay(RoomView.InternetStage.Open, code, "Ready. Your friend types this code on the Play Online screen.");
            }
            catch (Exception e)
            {
                if (host == _hostServer)
                    SetRelay(RoomView.InternetStage.Failed, null, $"Network play only: {e.Message}.");
            }
        }

        private void SetRelay(RoomView.InternetStage stage, string code, string text)
        {
            _relayStage = stage;
            _relayCode = code;
            _relayText = text;
            RedrawRoom();
        }

        /// <summary>The relay gave up on us (asleep, or offline too long). Its code
        /// can't be revived, so an internet guest has no way back into the match.</summary>
        private void OnRelayLost()
        {
            _relay = null;
            SetRelay(RoomView.InternetStage.Failed, null, "The code stopped working because the connection was lost.");
            if (_board != null && _board.Visible && _hostServer.Room.MatchRunning && !_hostServer.GuestConnected)
                _overlay.ShowBanner("Your internet connection dropped — your opponent can't rejoin this match.", UiKit.Bad,
                                    buttons: Buttons(("End Match", OnBackToRoomClicked)));
        }

        private void OnHostGuestDropped()
        {
            if (_board == null || !_board.Visible) return;
            _overlay.ShowBanner("Your opponent lost connection — waiting for them to rejoin...", UiKit.Warn, pulse: true,
                                buttons: Buttons(("End Match", ConfirmEndMatch)));
        }

        private void OnHostGuestLeft(string reason)
        {
            if (_board == null || !_board.Visible) return;   // in the room: the seat and chat say it
            bool matchOver = _server?.State != null && _server.State.IsGameOver;
            if (matchOver)
            {
                _overlay.ShowBanner(reason, UiKit.InkDim, autoHideSeconds: 4f);
                return;
            }
            _overlay.ShowBanner(reason, UiKit.Bad, blockInput: true,
                                buttons: Buttons(("Back to Room", OnBackToRoomClicked), ("Main Menu", () => ExitToMenu(null))));
        }

        private void ConfirmEndMatch() =>
            _overlay.ShowConfirm("End the match?", "Your opponent hasn't come back. You'll return to the room.",
                                 "End Match", OnBackToRoomClicked);

        private void StartHostedMatch()
        {
            var host = _hostServer;
            if (host == null || !host.CanStart) return;

            _actingPlayerId = 0;
            UseServer(host);   // subscribe BEFORE StartMatch
            BeginMatchView();
            _overlay.HideBanner();

            int matchSeed = seed != 0 ? seed : new System.Random().Next(1, int.MaxValue);
            Debug.Log($"starting hosted match with seed {matchSeed}");
            // draft:true runs keep-4-cut-4 online exactly as it does locally.
            host.StartMatch(matchSeed, draft: true);
        }

        // ------------------------------------------------------------------
        // The room
        // ------------------------------------------------------------------

        private void ShowRoom()
        {
            _room.Show();
            RedrawRoom();
        }

        private void RedrawRoom()
        {
            var room = CurrentRoom;
            if (room == null || !_room.Visible) return;
            _room.Redraw(room, MySeat, _hostServer?.CanStart ?? false);
            if (_hostServer != null) _room.SetInvite(BuildInvite());
        }

        private RoomView.Invite BuildInvite() => new RoomView.Invite
        {
            Code = _relayCode,
            Stage = _relayStage,
            Status = _relayText,
            LanAddress = $"{NetworkHostServer.PrimaryLocalAddress()}:{_hostServer.Port}",
        };

        public void OnRoomHeroCycle(int direction)
        {
            var room = CurrentRoom;
            var roster = HeroRuntime.Database.All.ToList();
            if (room == null || roster.Count == 0) return;

            int at = roster.FindIndex(h => h.HeroId == room.Seats[MySeat].HeroId);
            if (at < 0) at = 0;
            string heroId = roster[(at + direction + roster.Count) % roster.Count].HeroId;
            _selectedHeroIds[0] = heroId;   // remembered: the hero you walk in with next time

            if (_hostServer != null) _hostServer.SetHostHero(heroId);
            else _clientServer?.SendHero(heroId);
        }

        /// <summary>The room's big button: Start Match (host) or Ready / Not Ready (guest).</summary>
        public void OnRoomPrimaryClicked()
        {
            if (_hostServer != null)
            {
                StartHostedMatch();
                return;
            }
            var room = _clientServer?.Room;
            if (room != null) _clientServer.SendReady(!room.Guest.Ready);
        }

        public void OnRoomChatSend(string text)
        {
            if (_hostServer != null) _hostServer.SendChat(text);
            else _clientServer?.SendChat(text);
        }

        /// <summary>Close Room (host) / Leave Room (guest): back to Play Online.</summary>
        public void OnRoomLeaveClicked()
        {
            TeardownNetworking();
            _room.Hide();
            StartLanBrowser();
            _lobby.ShowOnline(null);
        }

        public void OnCopyInviteClicked(string code)
        {
            if (string.IsNullOrEmpty(code)) return;
            GUIUtility.systemCopyBuffer = code;
            _room.FlashCopied();
        }

        /// <summary>The game-over screen's Back to Room (and the host's End Match):
        /// both players meet in the room again for a rematch.</summary>
        public void OnBackToRoomClicked()
        {
            if (_hostServer == null && _clientServer == null)
            {
                ExitToMenu(null);   // the other side is gone: there's no room to go back to
                return;
            }
            HideMatchViews();
            if (_hostServer != null) _hostServer.ReturnToRoom();
            else _clientServer.ReturnToRoom();
            ShowRoom();
        }

        // ------------------------------------------------------------------
        // Leaving
        // ------------------------------------------------------------------

        /// <summary>The board's Menu button: confirm, then leave.</summary>
        public void OnMenuClicked()
        {
            if (!IsOnline)
            {
                _overlay.ShowConfirm("Leave this match?", "A local match can't be picked up again later.", "Leave",
                                     () => ExitToMenu(null));
                return;
            }
            if (_hostServer != null)
                _overlay.ShowConfirm("Leave this match?", "You're the host — leaving ends the game for your opponent too.",
                                     "Leave", () => ExitToMenu(null, "The host left the match."));
            else
                _overlay.ShowConfirm("Leave this match?", "Your opponent will be told you left. You can't rejoin afterwards.",
                                     "Leave", () => ExitToMenu(null, "Your opponent left the match."));
        }

        /// <summary>
        /// Back to the main menu from anywhere: says goodbye to the other player
        /// (<paramref name="goodbye"/> is what THEY are shown), hangs up, hides
        /// every match and room screen, and shows <paramref name="message"/>.
        /// </summary>
        private void ExitToMenu(string message, string goodbye = null)
        {
            _rejoining = false;
            _rejoinToken = null;
            TeardownNetworking(goodbye);
            StopLanBrowser();
            UseServer(null);
            _actingPlayerId = null;
            HideMatchViews();
            _room.Hide();
            _lobby.ShowMainMenu(message);
        }

        /// <summary>Hangs up any online game, telling the other side why (so the
        /// host doesn't hold a seat for a guest who left on purpose, and a guest
        /// doesn't try to reconnect to a host who closed the room).</summary>
        private void TeardownNetworking(string goodbye = null)
        {
            if (_hostServer != null)
            {
                _hostServer.Close(goodbye ?? "The host closed the game.");
                _hostServer = null;
                _relay = null;
                _relayCode = _relayText = null;
                _relayStage = RoomView.InternetStage.None;
            }
            if (_clientServer != null)
            {
                _clientServer.Leave(goodbye ?? "Your opponent left.");
                _clientServer = null;
            }
        }
    }
}
