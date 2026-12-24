using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Game.Core.Commands;
using Game.Core.Events;
using Game.Core.Heroes;
using Game.Core.MatchEvents;
using Game.Core.Packs;
using Game.Core.State;
using Game.Net;

namespace Game.Core.Tests
{
    /// <summary>
    /// A real host and a real guest playing each other inside one process: over
    /// localhost TCP, over an in-memory link that can be slowed down or stalled,
    /// and over the Relay driver on local UDP (no internet, no Unity account).
    /// Vanilla test decks, so no card assets are needed.
    /// </summary>
    public class NetworkTests
    {
        private const int TimeoutMs = 5000;
        private readonly List<IDisposable> _open = new List<IDisposable>();

        [TearDown]
        public void CloseEverything()
        {
            foreach (var thing in _open) thing.Dispose();
            _open.Clear();
            NetChannel.SilenceTimeoutMs = 10000;
        }

        // ------------------------------------------------------------------
        // Harness
        // ------------------------------------------------------------------

        private T Track<T>(T thing) where T : IDisposable { _open.Add(thing); return thing; }

        private static void Until(Func<bool> done, string what, params Action[] pumps)
        {
            var end = DateTime.UtcNow.AddMilliseconds(TimeoutMs);
            while (!done())
            {
                if (DateTime.UtcNow > end) Assert.Fail($"timed out waiting for: {what}");
                foreach (var pump in pumps) pump();
                Thread.Sleep(1);
            }
        }

        private static void For(int ms, params Action[] pumps)
        {
            var end = DateTime.UtcNow.AddMilliseconds(ms);
            while (DateTime.UtcNow < end) { foreach (var pump in pumps) pump(); Thread.Sleep(1); }
        }

        private NetworkHostServer Host(int port = 0) => Track(new NetworkHostServer(port, "Hana", "same", "a"));

        private NetworkClientServer Guest(Task<INetLink> dial, string token = null, string fingerprint = "same") =>
            Track(new NetworkClientServer(dial, "Gus", "b", fingerprint, token));

        private NetworkClientServer TcpGuest(NetworkHostServer host, string token = null, string fingerprint = "same") =>
            Guest(TcpLink.ConnectAsync("127.0.0.1", host.Port, TimeoutMs), token, fingerprint);

        private static void StartMatch(NetworkHostServer host, NetworkClientServer guest, bool draft = false)
        {
            Until(() => guest.Room != null, "the guest in the room", host.Pump, guest.Pump);
            guest.SendReady(true);
            Until(() => host.CanStart, "ready", host.Pump, guest.Pump);
            Assert.IsTrue(host.StartMatch(4242, draft));
            Until(() => guest.State != null, "the match on the guest", host.Pump, guest.Pump);
        }

        /// <summary>Host ends its first slot, so the guest has slots 1 and 2 in a row.</summary>
        private static void ToGuestTurn(NetworkHostServer host, NetworkClientServer guest)
        {
            host.Submit(new EndPhaseCommand(0));
            Until(() => guest.State.SlotIndex == 1, "the guest's turn", host.Pump, guest.Pump);
        }

        private static string Json(GameState state) =>
            // Timer stamps are moved onto the guest's clock on arrival: compare everything else.
            System.Text.RegularExpressions.Regex.Replace(NetJson.Serialize(state), "\"[A-Za-z]*Utc\":(null|\"[^\"]*\"),?", "");

        private static void PlayAFewRotations(NetworkHostServer host, NetworkClientServer guest)
        {
            for (int step = 0; step < 60 && !host.State.IsGameOver; step++)
            {
                var s = host.State;
                if (s.CurrentSlotType == SlotType.Action)
                {
                    int who = s.ActivePlayerId;
                    var play = new PlayCardCommand(who, s.Players[who].cardsInHand.FirstOrDefault()?.InstanceId ?? -1, step % s.Lanes.Length);
                    var end = new EndPhaseCommand(who, s.SlotIndex, s.RotationIndex);
                    if (who == 0) { host.Submit(play); host.Submit(end); }
                    else { guest.Submit(play); guest.Submit(end); }
                }
                else if (s.CurrentSlotType == SlotType.Shop) { host.Submit(new EndShopCommand(0)); guest.Submit(new EndShopCommand(1)); }
                else if (s.CurrentSlotType == SlotType.Event)   // Bountiful's packs
                {
                    host.Submit(new ResolvePackCommand(0, new int[0]));
                    guest.Submit(new ResolvePackCommand(1, new int[0]));
                }
                else if (s.CurrentSlotType == SlotType.Augment)
                {
                    host.Submit(new SelectAugmentCommand(0, s.Players[0].AugmentOffers.FirstOrDefault()));
                    guest.Submit(new SelectAugmentCommand(1, s.Players[1].AugmentOffers.FirstOrDefault()));
                }
                int slot = s.SlotIndex, rotation = s.RotationIndex;
                Until(() => !guest.AwaitingHost && Json(host.State) == Json(guest.State),
                      $"both sides to agree (step {step}, slot {slot}, rotation {rotation})", host.Pump, guest.Pump);
            }
        }

        // ------------------------------------------------------------------
        // Playing
        // ------------------------------------------------------------------

        [Test, Category("Smoke")]   // the one online test in the quick set (SmokeTests)
        public void Match_StaysIdenticalOnBothSides()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            PlayAFewRotations(host, guest);
            Assert.Greater(host.State.RotationIndex, 0);
        }

        [Test]
        public void Bountiful_BothOpenTheirPackAtOnce_AndTheMatchMovesOn()
        {
            var cards = new List<Game.Cards.CardDefinition>();
            for (int i = 0; i < 8; i++)
            {
                var guy = UnityEngine.ScriptableObject.CreateInstance<Game.Cards.GuyCardDefinition>();
                guy.CardId = $"guy_{i}";
                guy.Rarity = Game.Cards.Rarity.Epic;
                guy.BaseAttack = guy.BaseHealth = 2;
                cards.Add(guy);
            }
            Game.Core.Server.CardCatalogRuntime.Configure(cards);
            MatchEventCatalog.Configure(new[] { MatchEventCatalog.Bountiful });
            try
            {
                var host = Host();
                var guest = TcpGuest(host);
                StartMatch(host, guest);
                // The guest's last slot of an event rotation.
                host.State.RotationIndex = Array.IndexOf(Rotation.InterludeCycle, SlotType.Event);
                host.State.SlotIndex = 8;
                guest.Submit(new EndPhaseCommand(1));
                Until(() => !guest.AwaitingHost && guest.State.CurrentSlotType == SlotType.Event,
                      "the event", host.Pump, guest.Pump);
                Assert.AreEqual(4, guest.State.Players[1].OpenPack.Count, "the guest sees their pack");
                Assert.IsTrue(guest.State.ShopDeadlineUtc.HasValue, "and its timer");
                Assert.AreEqual(Json(host.State), Json(guest.State));

                int kept = guest.State.Players[1].OpenPack[0].InstanceId;
                guest.Submit(new ResolvePackCommand(1, new[] { kept }));
                Until(() => !guest.AwaitingHost, "the guest's pick", host.Pump, guest.Pump);
                Assert.AreEqual(SlotType.Event, host.State.CurrentSlotType, "the host still has theirs");
                Assert.IsTrue(host.State.Players[1].Deck.Exists(c => c.InstanceId == kept));

                host.Submit(new ResolvePackCommand(0, new int[0]));
                Until(() => guest.State.CurrentSlotType == SlotType.Action, "the next rotation", host.Pump, guest.Pump);
                Assert.AreEqual(Json(host.State), Json(guest.State));
            }
            finally
            {
                MatchEventCatalog.Configure(null);
                Game.Core.Server.CardCatalogRuntime.Configure(null);
            }
        }

        [Test]
        public void DoubleEndPhase_EndsOnlyTheSlotThatWasOnScreen()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            ToGuestTurn(host, guest);

            var click = new EndPhaseCommand(1, guest.State.SlotIndex, guest.State.RotationIndex);
            guest.Submit(click);
            guest.Submit(click);   // before the first one's answer
            Assert.IsTrue(guest.AwaitingHost);
            Until(() => !guest.AwaitingHost, "both answered", host.Pump, guest.Pump);

            Assert.AreEqual(2, host.State.SlotIndex, "the guest still has their spell slot");
        }

        [Test]
        public void SelectingPackCards_NeverHoldsTheNextClick()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            guest.Submit(new SelectPackCardsCommand(1, new int[0]));
            Assert.IsFalse(guest.AwaitingHost);
        }

        [Test]
        public void Seed_NeverReachesTheGuest()
        {
            var host = Host();
            var guest = TcpGuest(host);
            GameStartedEvent started = null;
            guest.OnEvents += events => started = started ?? events.OfType<GameStartedEvent>().FirstOrDefault();
            StartMatch(host, guest);

            Assert.AreEqual(4242, host.State.Seed);
            Assert.AreEqual(0, guest.State.Seed);
            Assert.AreEqual(0, guest.State.Rng.Seed);
            Assert.AreEqual(0, started.Seed);
            StringAssert.DoesNotContain("4242", NetJson.Serialize(host.State));
        }

        // ------------------------------------------------------------------
        // A guest that isn't playing fair
        // ------------------------------------------------------------------

        [Test]
        public void Guest_CannotUseCommandsThatArentTheirs()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            string before = Json(host.State);

            guest.Submit(new EndPhaseCommand(0));                                              // the host's turn
            guest.Submit(new StartGameCommand(1, null, false, TestMode: true) { PlayerId = 1 });   // restart with cheats on
            guest.Submit(new DevCommand(1, "gold", 999));
            guest.Submit(new ForceEndDraftCommand { PlayerId = 1 });
            guest.SendChat("done");
            Until(() => host.Room.Chat.Any(c => c.Text == "done"), "the host to read them all", host.Pump, guest.Pump);

            Assert.AreEqual(before, Json(host.State));
            Assert.IsFalse(host.State.TestMode);
            Assert.IsTrue(host.GuestConnected);
        }

        [Test]
        public void BeforeJoining_AConnectionCanDoNothing()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            ToGuestTurn(host, guest);

            var stranger = Track(new NetChannel(TcpLink.ConnectAsync("127.0.0.1", host.Port, TimeoutMs).Result));
            stranger.Send(new SubmitCommandMessage { Seq = 1, Command = new EndPhaseCommand(1) });
            stranger.Send(new ByeMessage());
            For(150, host.Pump, guest.Pump, stranger.Pump);

            Assert.AreEqual(1, host.State.SlotIndex);
            Assert.IsTrue(host.GuestConnected);
        }

        [Test]
        public void OversizedMessage_DropsTheSenderNotTheHost()
        {
            var host = Host();
            var (near, far) = MemoryLink.Pair();
            var listener = new MemoryListener();
            host.AddListener(listener);
            listener.Offer(far);
            string dropped = null;
            var big = Track(new NetChannel(near));
            big.OnDisconnected += reason => dropped = reason;
            // Repetitive, so it's tiny gzipped: the limit has to hold after unpacking.
            big.Send(new JoinRequestMessage { PlayerName = new string('x', NetworkHostServer.MaxGuestMessageBytes * 2) });

            Until(() => dropped != null, "the oversized sender to be cut off", host.Pump, big.Pump);
            Assert.IsFalse(host.GuestConnected);
            StartMatch(host, TcpGuest(host));   // the room is still fine
        }

        [Test]
        public void DifferentBuild_IsTurnedAwayWithTheReason()
        {
            var host = Host();
            var guest = TcpGuest(host, fingerprint: "other");
            string reason = null;
            bool deliberate = false;
            guest.OnDisconnected += (r, d) => { reason = r; deliberate = d; };
            Until(() => reason != null, "the rejection", host.Pump, guest.Pump);
            StringAssert.Contains("Different game version", reason);
            Assert.IsTrue(deliberate);
        }

        // ------------------------------------------------------------------
        // Dropping and coming back
        // ------------------------------------------------------------------

        [Test]
        public void Rejoin_BeforeTheHostNoticedTheDrop_Works()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            ToGuestTurn(host, guest);
            bool rejoined = false;
            host.OnGuestRejoined += () => rejoined = true;

            // The old connection just goes quiet; as far as the host knows it's alive.
            var back = TcpGuest(host, guest.SessionToken);
            Until(() => back.State != null, "the state after rejoining", host.Pump, back.Pump);

            Assert.IsTrue(back.Rejoined);
            Assert.IsTrue(rejoined);
            back.Submit(new EndPhaseCommand(1, 1, 0));   // command numbering starts over with the connection
            Until(() => host.State.SlotIndex == 2, "a move after rejoining", host.Pump, back.Pump);
        }

        [Test]
        public void Rejoin_WithoutTheToken_IsRefused()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            var thief = TcpGuest(host, "not the token");
            string reason = null;
            thief.OnDisconnected += (r, _) => reason = r;
            Until(() => reason != null, "the refusal", host.Pump, guest.Pump, thief.Pump);
            Assert.IsTrue(host.GuestConnected);
            Assert.IsNull(thief.State);
        }

        [Test]
        public void SilentGuest_IsNoticed_AndTheSeatWaits()
        {
            NetChannel.SilenceTimeoutMs = 400;
            var host = Host(-1);
            var (near, far) = MemoryLink.Pair();
            var listener = new MemoryListener();
            host.AddListener(listener);
            listener.Offer(far);
            var guest = Guest(Task.FromResult<INetLink>(near));
            StartMatch(host, guest);
            string dropped = null;
            host.OnGuestDropped += reason => dropped = reason;

            For(900, host.Pump, guest.Pump);
            Assert.IsNull(dropped, "heartbeats keep an idle connection alive");
            near.Stalled = true;
            Until(() => dropped != null, "the silence to be noticed", host.Pump);
            Assert.IsTrue(host.Room.MatchRunning);
            Assert.IsTrue(host.Room.Guest.Taken);
        }

        [Test]
        public void Leaving_IsReportedAsLeaving()
        {
            var host = Host();
            var guest = TcpGuest(host);
            StartMatch(host, guest);
            string reason = null;
            bool deliberate = false;
            host.OnGuestLeft += (r, d) => { reason = r; deliberate = d; };
            guest.Leave("Bye now.");
            Until(() => reason != null, "the goodbye", host.Pump);
            Assert.AreEqual("Bye now.", reason);
            Assert.IsTrue(deliberate);
        }

        // ------------------------------------------------------------------
        // Equipped arts and hero skins (PlayerLook)
        // ------------------------------------------------------------------

        private static PlayerLook Wearing(string skin, string cardId, string artId) =>
            new PlayerLook { HeroSkinId = skin, CardArts = { [cardId] = artId } };

        private static bool Same(PlayerLook a, PlayerLook b) => NetJson.Serialize(a) == NetJson.Serialize(b);

        /// <summary>A room where both players walked in with something equipped.</summary>
        private (NetworkHostServer, NetworkClientServer) DressedRoom(PlayerLook hosts, PlayerLook guests)
        {
            HeroRuntime.Configure(null);   // no roster: any hero id goes
            var host = Track(new NetworkHostServer(0, "Hana", "same", "a", look: hosts));
            var guest = Track(new NetworkClientServer(TcpLink.ConnectAsync("127.0.0.1", host.Port, TimeoutMs),
                                                      "Gus", "b", "same", look: guests));
            Until(() => guest.Room != null, "the guest in the room", host.Pump, guest.Pump);
            return (host, guest);
        }

        /// <summary>Waits until the guest's copy of the room shows these looks, and
        /// checks the host's says the same.</summary>
        private static void RoomShows(NetworkHostServer host, NetworkClientServer guest, PlayerLook hosts, PlayerLook guests)
        {
            Until(() => Same(guest.Room.Host.Look, hosts) && Same(guest.Room.Guest.Look, guests),
                  "both looks in the guest's room", host.Pump, guest.Pump);
            Assert.IsTrue(Same(host.Room.Host.Look, hosts) && Same(host.Room.Guest.Look, guests), "the host's own room");
        }

        private static void MatchShows(GameState state, PlayerLook hosts, PlayerLook guests)
        {
            Assert.AreEqual(NetJson.Serialize(hosts), NetJson.Serialize(state.Players[0].Look));
            Assert.AreEqual(NetJson.Serialize(guests), NetJson.Serialize(state.Players[1].Look));
        }

        [Test]
        public void Looks_AreTheSameOnBothSides_FromTheRoomToARejoin()
        {
            PlayerLook hosts = Wearing("frost", "knight", "alt"), guests = Wearing(null, "zap", "base");
            var (host, guest) = DressedRoom(hosts, guests);
            RoomShows(host, guest, hosts, guests);

            hosts = Wearing(null, "knight", "winter");
            host.SetHostHero("c", hosts);
            RoomShows(host, guest, hosts, guests);
            Assert.AreEqual("c", guest.Room.Host.HeroId);

            guests = Wearing("gold", "zap", "alt");
            guest.SendHero("d", guests);
            RoomShows(host, guest, hosts, guests);
            Assert.AreEqual("d", guest.Room.Guest.HeroId);

            StartMatch(host, guest);
            MatchShows(host.State, hosts, guests);
            MatchShows(guest.State, hosts, guests);

            // Changing hero is for between matches; coming back can't smuggle in a new look either.
            host.SetHostHero("e", Wearing("late", "knight", "late"));
            var back = Track(new NetworkClientServer(TcpLink.ConnectAsync("127.0.0.1", host.Port, TimeoutMs), "Gus", "d",
                                                     "same", guest.SessionToken, Wearing("late", "zap", "late")));
            Until(() => back.State != null && back.Room != null, "the state after rejoining", host.Pump, back.Pump);
            RoomShows(host, back, hosts, guests);
            MatchShows(back.State, hosts, guests);
            Assert.AreEqual(Json(host.State), Json(back.State));
        }

        [Test]
        public void ANewLookForTheSameHero_Arrives_AndNoLookChangesNothing()
        {
            var (host, guest) = DressedRoom(Wearing("frost", "knight", "alt"), Wearing("gold", "zap", "alt"));
            PlayerLook hosts = Wearing("moss", "knight", "winter"), guests = Wearing(null, "zap", "base");
            host.SetHostHero("a", hosts);
            guest.SendHero("b", guests);
            RoomShows(host, guest, hosts, guests);

            host.SetHostHero("a");
            guest.SendHero("b");
            guest.SendChat("done");
            Until(() => guest.Room.Chat.Any(c => c.Text == "done"), "the host to read them all", host.Pump, guest.Pump);
            RoomShows(host, guest, hosts, guests);
        }

        [Test]
        public void OversizedLook_IsTrimmedByTheHost()
        {
            string tooLong = new string('x', PlayerLook.MaxIdLength + 1);
            PlayerLook Huge()
            {
                var look = new PlayerLook { HeroSkinId = tooLong, CardArts = { [tooLong] = "alt", ["long"] = tooLong } };
                for (int i = 0; i < PlayerLook.MaxCardArts + 100; i++) look.CardArts["card" + i] = "alt";
                return look;
            }
            void Trimmed(PlayerLook look)
            {
                Assert.IsNull(look.HeroSkinId);
                Assert.AreEqual(PlayerLook.MaxCardArts, look.CardArts.Count);
                Assert.IsFalse(look.CardArts.ContainsKey(tooLong) || look.CardArts.ContainsKey("long"));
            }

            var (host, guest) = DressedRoom(null, Huge());   // on the way in
            Assert.IsNotNull(guest.Room.Host.Look);
            Trimmed(host.Room.Guest.Look);
            Trimmed(guest.Room.Guest.Look);

            guest.SendHero("c", Huge());                     // and when changing hero
            Until(() => guest.Room.Guest.HeroId == "c", "the new hero", host.Pump, guest.Pump);
            Trimmed(host.Room.Guest.Look);
            Trimmed(guest.Room.Guest.Look);

            StartMatch(host, guest);
            Trimmed(host.State.Players[1].Look);
            Trimmed(guest.State.Players[1].Look);
        }

        [Test]
        public void AReadyGuest_CannotChangeTheirLook()
        {
            PlayerLook hosts = Wearing("frost", "knight", "alt"), guests = Wearing("gold", "zap", "alt");
            var (host, guest) = DressedRoom(hosts, guests);
            guest.SendReady(true);
            guest.SendHero("b", Wearing("late", "zap", "late"));   // the same hero, and another one
            guest.SendHero("c", Wearing("late", "zap", "late"));
            guest.SendChat("done");
            Until(() => guest.Room.Chat.Any(c => c.Text == "done"), "the host to read them all", host.Pump, guest.Pump);
            RoomShows(host, guest, hosts, guests);
            Assert.AreEqual("b", host.Room.Guest.HeroId);

            guest.SendReady(false);
            guests = Wearing(null, "zap", "base");
            guest.SendHero("c", guests);
            RoomShows(host, guest, hosts, guests);
        }

        // ------------------------------------------------------------------
        // Slow and stuck lines
        // ------------------------------------------------------------------

        [Test]
        public void SlowLine_PlaysTheSameMatch()
        {
            var host = Host(-1);
            var (near, far) = MemoryLink.Pair();
            near.DelayMs = far.DelayMs = 15;
            var listener = new MemoryListener();
            host.AddListener(listener);
            listener.Offer(far);
            var guest = Guest(Task.FromResult<INetLink>(near));
            StartMatch(host, guest);
            PlayAFewRotations(host, guest);
            Assert.That(guest.PingMs, Is.InRange(20, 2000));
        }

        [Test]
        public void GuestThatStopsReading_NeverBlocksTheHost()
        {
            var host = Host();
            var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            var stuck = new TcpClient();   // never reads a byte
            stuck.Connect((System.Net.IPEndPoint)listener.LocalEndpoint);
            using (var link = new TcpLink(listener.AcceptTcpClient()))
            {
                string closed = null;
                link.OnClosed += reason => closed = reason;
                link.Start();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) link.Send(new byte[256 * 1024]);
                Assert.Less(clock.ElapsedMilliseconds, 1000, "Send must not wait for the other side");
                Assert.IsNotNull(closed, "a hopeless backlog gives up on the connection");
            }
            stuck.Close();
            listener.Stop();
        }

        // ------------------------------------------------------------------
        // The Relay driver (over plain local UDP; needs Unity's native code)
        // ------------------------------------------------------------------

        [Test]
        public void RelayDriver_PlaysTheSameMatch_AlongsideTheLan()
        {
            var host = Host();   // TCP and the relay driver feeding one room
            var listener = RelayDriver.Listen(null, NetworkHostServer.MaxGuestMessageBytes);
            host.AddListener(listener);
            var guest = Guest(RelayDriver.ConnectLocal(listener.LocalPort));
            Action pumpHost = () => { RelayTicker.TickAll(); host.Pump(); };

            Until(() => guest.Room != null, "the guest in the room", pumpHost, guest.Pump);
            guest.SendReady(true);
            Until(() => host.CanStart, "ready", pumpHost, guest.Pump);
            host.StartMatch(4242, false);
            Until(() => guest.State != null, "the match on the guest", pumpHost, guest.Pump);
            Assert.AreEqual(Json(host.State), Json(guest.State));

            host.Submit(new EndPhaseCommand(0));
            Until(() => guest.State.SlotIndex == 1, "the guest's turn", pumpHost, guest.Pump);
            guest.Submit(new EndPhaseCommand(1, 1, 0));
            Until(() => !guest.AwaitingHost, "the answer", pumpHost, guest.Pump);
            Assert.AreEqual(2, guest.State.SlotIndex);

            // Rejoin the same way, then leave politely.
            var back = Guest(RelayDriver.ConnectLocal(listener.LocalPort), guest.SessionToken);
            Until(() => back.State != null, "the state after rejoining", pumpHost, back.Pump);
            string left = null;
            host.OnGuestLeft += (reason, _) => left = reason;
            back.Leave("Bye now.");
            Until(() => left != null, "the goodbye", pumpHost);
            Assert.AreEqual("Bye now.", left);
        }

        [Test]
        public void RelayDriver_SplitsAndRebuildsLargeMessages()
        {
            var listener = Track(RelayDriver.Listen(null, NetChannel.DefaultMaxMessageBytes));
            var dial = RelayDriver.ConnectLocal(listener.LocalPort);
            INetLink hostEnd = null;
            Until(() => dial.IsCompleted && (hostEnd != null || listener.TryAccept(out hostEnd)), "a connection", RelayTicker.TickAll);
            var guestEnd = Track(dial.Result);
            var got = new List<byte[]>();
            guestEnd.OnMessage += got.Add;
            guestEnd.Start();
            hostEnd.Start();

            var random = new System.Random(1);
            var sizes = new[] { 1, RelayDriverChunk, RelayDriverChunk + 1, 300 * 1024 };
            var sent = sizes.Select(n => { var b = new byte[n]; random.NextBytes(b); return b; }).ToList();
            foreach (var message in sent) hostEnd.Send(message);
            Until(() => got.Count == sent.Count, "every message", RelayTicker.TickAll);
            for (int i = 0; i < sent.Count; i++) CollectionAssert.AreEqual(sent[i], got[i]);
        }

        private const int RelayDriverChunk = 1100;   // RelayDriver.ChunkBytes: the edge worth testing

        // ------------------------------------------------------------------
        // Small parts
        // ------------------------------------------------------------------

        [Test]
        public void Fingerprint_ChangesWhenAPackOrTheShopDoes()
        {
            string before = NetProtocol.Fingerprint(null);
            Assert.AreEqual(before, NetProtocol.Fingerprint(null));

            var pack = PackCatalog.All[0];
            float markup = pack.Markup;
            try { pack.Markup = markup + 0.5f; Assert.AreNotEqual(before, NetProtocol.Fingerprint(null)); }
            finally { pack.Markup = markup; }

            var slot = PackCatalog.ShopSlots[0];
            int rerolls = slot.Rerolls;
            try { slot.Rerolls = rerolls + 1; Assert.AreNotEqual(before, NetProtocol.Fingerprint(null)); }
            finally { slot.Rerolls = rerolls; }
            Assert.AreEqual(before, NetProtocol.Fingerprint(null));
        }

        [Test]
        public void RoomCodes_AreToldApartFromAddresses()
        {
            Assert.AreEqual("AB12CD", RelayRoom.CleanCode(" ab1-2cd "));
            Assert.IsNull(RelayRoom.CleanCode("192.168.1.12:7777"));
            Assert.IsNull(RelayRoom.CleanCode("192.168.1.12"));
            Assert.IsNull(RelayRoom.CleanCode("localhost"));
            Assert.IsNull(RelayRoom.CleanCode("my-pc:7777"));
            Assert.IsNull(RelayRoom.CleanCode(""));
        }

        // ------------------------------------------------------------------
        // The in-memory link
        // ------------------------------------------------------------------

        private sealed class MemoryListener : INetListener
        {
            private readonly Queue<INetLink> _waiting = new Queue<INetLink>();
            public void Offer(INetLink link) => _waiting.Enqueue(link);
            public void Pump() { }
            public bool TryAccept(out INetLink link)
            {
                link = _waiting.Count > 0 ? _waiting.Dequeue() : null;
                return link != null;
            }
            public void Dispose() { }
        }

        /// <summary>Two ends in one process. DelayMs = how late what THIS end sends
        /// arrives; Stalled = it never does (a dead line nobody hung up).</summary>
        private sealed class MemoryLink : INetLink
        {
            public int DelayMs;
            public volatile bool Stalled;
            private MemoryLink _other;
            private readonly Queue<(DateTime at, byte[] message)> _inbox = new Queue<(DateTime, byte[])>();
            private bool _closed;

            public event Action<byte[]> OnMessage;
            public event Action<string> OnClosed;

            public static (MemoryLink, MemoryLink) Pair()
            {
                var a = new MemoryLink();
                var b = new MemoryLink { _other = a };
                a._other = b;
                return (a, b);
            }

            public void Start() { }

            public void Send(byte[] message)
            {
                if (_closed || Stalled) return;
                lock (_other._inbox) _other._inbox.Enqueue((DateTime.UtcNow.AddMilliseconds(DelayMs), message));
            }

            public void Pump()
            {
                while (true)
                {
                    byte[] message;
                    lock (_inbox)
                    {
                        if (_inbox.Count == 0 || _inbox.Peek().at > DateTime.UtcNow) break;
                        message = _inbox.Dequeue().message;
                    }
                    OnMessage?.Invoke(message);
                }
                if (_other._closed && !_closed && !_other.Stalled) { _closed = true; OnClosed?.Invoke("the other side closed the connection"); }
            }

            public void CloseAfterSending() => _closed = true;
            public void Dispose() => _closed = true;
        }
    }
}
