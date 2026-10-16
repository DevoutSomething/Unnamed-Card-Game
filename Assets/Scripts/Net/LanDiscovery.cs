using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;

namespace Game.Net
{
    /// <summary>
    /// "Games on your network": a hosting game shouts a small UDP beacon once a
    /// second (LanBeacon), and the Play Online screen listens for them
    /// (LanBrowser) and lists what it hears — so on the same Wi-Fi/LAN, joining
    /// is one click, with no address to type. Nothing leaves the local network:
    /// beacons are broadcasts, which routers don't forward to the internet.
    /// </summary>
    public static class LanDiscovery
    {
        /// <summary>The UDP port beacons are sent to. Easily changeable — but
        /// every player's build must agree on it.</summary>
        public const int Port = 47777;

        /// <summary>How often a host repeats itself, and how long a game stays in
        /// the list after its last beacon.</summary>
        public const int BeaconIntervalMs = 1000;
        public const double ForgetAfterSeconds = 3.5;

        internal const string Magic = "UCG-LAN-1";

        /// <summary>Where a beacon goes: the general broadcast address, each
        /// network adapter's own subnet broadcast (a PC with VPN/VM adapters
        /// would otherwise only shout on one of them), and loopback (a second
        /// copy of the game on this same PC).</summary>
        internal static List<IPEndPoint> BroadcastTargets()
        {
            var targets = new List<IPEndPoint>
            {
                new IPEndPoint(IPAddress.Broadcast, Port),
                new IPEndPoint(IPAddress.Loopback, Port),
            };
            try
            {
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (nic.OperationalStatus != OperationalStatus.Up ||
                        nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var unicast in nic.GetIPProperties().UnicastAddresses)
                    {
                        if (unicast.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        byte[] mask = unicast.IPv4Mask?.GetAddressBytes();
                        if (mask == null || mask.Length != 4) continue;
                        byte[] ip = unicast.Address.GetAddressBytes();
                        var broadcast = new byte[4];
                        for (int i = 0; i < 4; i++) broadcast[i] = (byte)(ip[i] | ~mask[i]);
                        var endpoint = new IPEndPoint(new IPAddress(broadcast), Port);
                        if (!targets.Any(t => t.Equals(endpoint))) targets.Add(endpoint);
                    }
                }
            }
            catch { /* adapter listing isn't available everywhere: the general broadcast still goes out */ }
            return targets;
        }
    }

    /// <summary>What a beacon says (JSON in one UDP datagram).</summary>
    public class LanBeaconInfo
    {
        public string Magic;
        public string Id;            // per hosting session, so two copies of one beacon are one game
        public string HostName;
        public int Port;             // the game's TCP port
        public string Status;        // "open" | "full" | "playing" | "rejoin"
        public string Fingerprint;   // the host's build; the list flags a mismatch before you try
    }

    /// <summary>One game the browser can currently hear.</summary>
    public class LanGame
    {
        public string Id;
        public string HostName;
        public string Address;
        public int Port;
        public string Status;
        public bool SameVersion;
        public DateTime LastSeenUtc;

        public bool Joinable => SameVersion && Status == "open";
    }

    /// <summary>The host side: repeats this room's beacon every second until disposed.</summary>
    public sealed class LanBeacon : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly Timer _timer;
        private readonly LanBeaconInfo _info;
        private readonly object _lock = new object();
        private List<IPEndPoint> _targets;
        private DateTime _targetsRefreshedUtc;
        private volatile bool _disposed;

        public LanBeacon(string hostName, int gamePort, string fingerprint)
        {
            _info = new LanBeaconInfo
            {
                Magic = LanDiscovery.Magic,
                Id = Guid.NewGuid().ToString("N"),
                HostName = hostName,
                Port = gamePort,
                Status = "open",
                Fingerprint = fingerprint,
            };
            _udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
            _timer = new Timer(_ => Shout(), null, 0, LanDiscovery.BeaconIntervalMs);
        }

        /// <summary>What the room currently is — see LanBeaconInfo.Status.</summary>
        public void SetStatus(string status)
        {
            lock (_lock) _info.Status = status;
        }

        /// <summary>The host renamed themselves: the list shows the new name.</summary>
        public void SetHostName(string hostName)
        {
            lock (_lock) _info.HostName = hostName;
        }

        private void Shout()
        {
            if (_disposed) return;
            byte[] bytes;
            lock (_lock) bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(_info));

            // Adapters come and go (VPN up, Wi-Fi switched): re-list them now and then.
            if (_targets == null || (DateTime.UtcNow - _targetsRefreshedUtc).TotalSeconds > 10)
            {
                _targets = LanDiscovery.BroadcastTargets();
                _targetsRefreshedUtc = DateTime.UtcNow;
            }
            foreach (var target in _targets)
            {
                try { _udp.Send(bytes, bytes.Length, target); }
                catch { /* that adapter can't broadcast right now: the others still can */ }
            }
        }

        public void Dispose()
        {
            _disposed = true;
            try { _timer.Dispose(); } catch { /* already gone */ }
            try { _udp.Close(); } catch { /* already gone */ }
        }
    }

    /// <summary>
    /// The joining side: listens for beacons and keeps the list of games heard
    /// in the last few seconds. Call Pump() once per frame (main thread); it
    /// returns true when the list changed.
    /// </summary>
    public sealed class LanBrowser : IDisposable
    {
        private readonly UdpClient _udp;
        private readonly Thread _thread;
        private readonly ConcurrentQueue<(IPAddress from, LanBeaconInfo info)> _inbox =
            new ConcurrentQueue<(IPAddress, LanBeaconInfo)>();
        private readonly Dictionary<string, LanGame> _games = new Dictionary<string, LanGame>();
        private readonly string _fingerprint;
        private volatile bool _disposed;

        /// <summary>Why listening failed (port taken, blocked) — the list just
        /// stays empty and joining by code still works. Null when listening.</summary>
        public string Problem { get; }

        public IReadOnlyList<LanGame> Games =>
            _games.Values.OrderBy(g => g.HostName, StringComparer.OrdinalIgnoreCase).ToList();

        public LanBrowser(string fingerprint)
        {
            _fingerprint = fingerprint;
            try
            {
                _udp = new UdpClient(AddressFamily.InterNetwork);
                // Several copies of the game on one PC can all listen: broadcasts
                // reach every socket bound with address reuse.
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, LanDiscovery.Port));
            }
            catch (Exception e)
            {
                Problem = $"Can't look for games on your network ({e.Message}). Joining with a code still works.";
                try { _udp?.Close(); } catch { /* never opened */ }
                _udp = null;
                return;
            }
            _thread = new Thread(Listen) { IsBackground = true, Name = "LanBrowser" };
            _thread.Start();
        }

        private void Listen()
        {
            while (!_disposed)
            {
                try
                {
                    var from = new IPEndPoint(IPAddress.Any, 0);
                    byte[] data = _udp.Receive(ref from);
                    var info = JsonConvert.DeserializeObject<LanBeaconInfo>(Encoding.UTF8.GetString(data));
                    if (info?.Magic == LanDiscovery.Magic && !string.IsNullOrEmpty(info.Id) && info.Port > 0)
                        _inbox.Enqueue((from.Address, info));
                }
                catch (SocketException) when (!_disposed)
                {
                    Thread.Sleep(50);   // e.g. a reset from a closed port: keep listening, without spinning
                }
                catch (Exception) when (_disposed) { return; }
                catch { /* not one of ours, or garbled: ignore it */ }
            }
        }

        public bool Pump()
        {
            bool changed = false;
            var now = DateTime.UtcNow;
            while (_inbox.TryDequeue(out var beacon))
            {
                var info = beacon.info;
                if (!_games.TryGetValue(info.Id, out var game))
                {
                    game = new LanGame { Id = info.Id };
                    _games[info.Id] = game;
                    changed = true;
                }

                // Heard over loopback AND the LAN (same PC): the LAN address works for both.
                string address = beacon.from.ToString();
                if (game.Address == null || IPAddress.IsLoopback(IPAddress.Parse(game.Address)) && !IPAddress.IsLoopback(beacon.from))
                {
                    changed |= game.Address != address;
                    game.Address = address;
                }

                bool sameVersion = info.Fingerprint == _fingerprint;
                changed |= game.HostName != info.HostName || game.Port != info.Port ||
                           game.Status != info.Status || game.SameVersion != sameVersion;
                game.HostName = string.IsNullOrWhiteSpace(info.HostName) ? "Someone" : info.HostName;
                game.Port = info.Port;
                game.Status = info.Status;
                game.SameVersion = sameVersion;
                game.LastSeenUtc = now;
            }

            foreach (var stale in _games.Values.Where(g => (now - g.LastSeenUtc).TotalSeconds > LanDiscovery.ForgetAfterSeconds).ToList())
            {
                _games.Remove(stale.Id);
                changed = true;
            }
            return changed;
        }

        public void Dispose()
        {
            _disposed = true;
            try { _udp?.Close(); } catch { /* already gone */ }
        }
    }
}
