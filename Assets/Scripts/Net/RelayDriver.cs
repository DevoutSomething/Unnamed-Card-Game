using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Networking.Transport;
using Unity.Networking.Transport.Relay;
using UnityEngine;

namespace Game.Net
{
    /// <summary>
    /// One end of a Unity Transport connection — normally through Unity Relay, so
    /// neither player needs an open port and neither learns the other's address
    /// (the relay is a server both dial OUT to). RelayService does the signing in
    /// and codes; this only moves bytes. Without relay data it runs over plain
    /// UDP, which is how the tests exercise it with no internet.
    ///
    /// Not an INetListener/INetLink itself: the host's end hands out a
    /// RelayListener with a RelayLink per guest, the guest's end is one RelayLink.
    ///
    /// Everything native happens in Tick, on the main thread. Links only set flags
    /// and queue bytes, so they can be used (and dropped) from any thread.
    /// </summary>
    public sealed class RelayDriver
    {
        // ---- knobs (easily changeable) ----
        private const int ConnectAttemptMs = 500;
        private const int ConnectAttempts = 20;      // 10 s in all
        /// <summary>After our goodbye, how long to keep going so it can be resent if lost.</summary>
        private const float LingerSeconds = 1f;
        /// <summary>Message bytes per packet; with every header added it stays
        /// clear of the ~1400 bytes an internet packet can hold.</summary>
        internal const int ChunkBytes = 1100;

        private NetworkDriver _driver;
        private readonly NetworkPipeline _reliable;
        private readonly bool _usesRelay;
        private readonly int _maxMessageBytes;
        private readonly Dictionary<NetworkConnection, RelayLink> _links = new Dictionary<NetworkConnection, RelayLink>();
        private readonly List<NetworkConnection> _finished = new List<NetworkConnection>();
        private TaskCompletionSource<INetLink> _dialling;   // guest: until the host answers
        private RelayListener _listener;                    // host only
        private bool _ticking, _retired, _freed;
        private float _freeAt = -1f;

        private RelayDriver(RelayServerData? relay, int maxMessageBytes)
        {
            _maxMessageBytes = maxMessageBytes;
            _usesRelay = relay.HasValue;
            var settings = new NetworkSettings();
            settings.WithNetworkConfigParameters(
                connectTimeoutMS: ConnectAttemptMs,
                maxConnectAttempts: ConnectAttempts,
                disconnectTimeoutMS: NetChannel.SilenceTimeoutMs);
            if (relay.HasValue)
            {
                var data = relay.Value;
                settings.WithRelayParameters(ref data);
            }
            _driver = NetworkDriver.Create(settings);
            settings.Dispose();
            _reliable = _driver.CreatePipeline(typeof(ReliableSequencedPipelineStage));
            RelayTicker.Add(this);
        }

        /// <summary>The host's end. Null relay = plain UDP on a free local port (tests).</summary>
        public static RelayListener Listen(RelayServerData? relay, int maxMessageBytes)
        {
            var self = new RelayDriver(relay, maxMessageBytes);
            if (self._driver.Bind(relay.HasValue ? NetworkEndpoint.AnyIpv4 : NetworkEndpoint.LoopbackIpv4) != 0 ||
                self._driver.Listen() != 0)
            {
                self._retired = true;
                throw new IOException("couldn't open a network connection");
            }
            return self._listener = new RelayListener(self);
        }

        /// <summary>The guest's end; completes once the host answers.</summary>
        public static Task<INetLink> Connect(RelayServerData relay) => Dial(relay, relay.Endpoint);

        /// <summary>Tests: straight to a local Listen(null) with no relay between.</summary>
        public static Task<INetLink> ConnectLocal(ushort port) => Dial(null, NetworkEndpoint.LoopbackIpv4.WithPort(port));

        private static Task<INetLink> Dial(RelayServerData? relay, NetworkEndpoint endpoint)
        {
            var self = new RelayDriver(relay, NetChannel.DefaultMaxMessageBytes);
            self._dialling = new TaskCompletionSource<INetLink>();
            var connection = self._driver.Connect(endpoint);
            if (connection == default)
            {
                self._retired = true;
                throw new IOException("couldn't open a network connection");
            }
            self._links[connection] = new RelayLink(self);
            return self._dialling.Task;
        }

        internal ushort LocalPort => _driver.GetLocalEndpoint().Port;

        /// <summary>No new guests; free everything once the current links have said goodbye.</summary>
        internal void Retire()
        {
            _retired = true;
            foreach (var link in _links.Values) link.CloseAfterSending();
        }

        /// <summary>Main thread, once per frame. False = finished and freed.</summary>
        public bool Tick()
        {
            if (_freed) return false;
            if (_ticking) return true;   // a handler sent a goodbye from inside a tick
            _ticking = true;
            try
            {
                _driver.ScheduleUpdate().Complete();
                AcceptGuests();
                ReadEvents();
                CheckRelay();
                foreach (var pair in _links) WriteLink(pair.Key, pair.Value);
                foreach (var connection in _finished)
                {
                    _driver.Disconnect(connection);
                    _links.Remove(connection);
                }
                _finished.Clear();
                _driver.ScheduleFlushSend().Complete();
            }
            finally
            {
                _ticking = false;
            }

            if (_links.Count > 0 || (_listener != null && !_retired)) return true;
            // Nothing left to do. A moment longer, so the hang-up itself gets out.
            if (_freeAt < 0f) _freeAt = Time.realtimeSinceStartup + 0.2f;
            if (Time.realtimeSinceStartup < _freeAt) return true;
            Free();
            return false;
        }

        private void AcceptGuests()
        {
            if (_listener == null) return;
            NetworkConnection connection;
            while ((connection = _driver.Accept()) != default)
            {
                if (_retired) { _driver.Disconnect(connection); continue; }
                var link = new RelayLink(this);
                _links[connection] = link;
                _listener.Arrived.Enqueue(link);
            }
        }

        private void ReadEvents()
        {
            NetworkEvent.Type kind;
            while ((kind = _driver.PopEvent(out var connection, out var reader)) != NetworkEvent.Type.Empty)
            {
                if (!_links.TryGetValue(connection, out var link)) continue;
                switch (kind)
                {
                    case NetworkEvent.Type.Connect:
                        _dialling?.TrySetResult(link);
                        break;

                    case NetworkEvent.Type.Data:
                        using (var bytes = new NativeArray<byte>(reader.Length, Allocator.Temp))
                        {
                            reader.ReadBytes(bytes);
                            if (link.Receive(bytes.ToArray(), _maxMessageBytes)) break;
                        }
                        link.RaiseClosed("the other side sent something unreadable");
                        _finished.Add(connection);
                        break;

                    case NetworkEvent.Type.Disconnect:
                        _links.Remove(connection);
                        _dialling?.TrySetException(new IOException("the host didn't answer"));
                        link.RaiseClosed("the other side closed the connection");
                        break;
                }
            }
        }

        /// <summary>The relay forgets a host it hasn't heard from for a while (a
        /// long sleep, the internet down): the code is dead and can't be revived.</summary>
        private void CheckRelay()
        {
            if (!_usesRelay || _driver.GetRelayConnectionStatus() != RelayConnectionStatus.AllocationInvalid) return;
            const string reason = "lost contact with the relay service";
            _dialling?.TrySetException(new IOException(reason));
            if (_listener != null) _listener.Lost = true;
            foreach (var link in _links.Values) link.RaiseClosed(reason);
            _links.Clear();
            _retired = true;
        }

        private void WriteLink(NetworkConnection connection, RelayLink link)
        {
            if (link.Dropped) { _finished.Add(connection); return; }
            if (_driver.GetConnectionState(connection) != NetworkConnection.State.Connected) return;

            while (link.PeekChunk(out var chunk))
            {
                if (_driver.BeginSend(_reliable, connection, out var writer, chunk.Length) != 0) break;
                using (var bytes = new NativeArray<byte>(chunk, Allocator.Temp)) writer.WriteBytes(bytes);
                // Negative = the window of unacknowledged packets is full: same chunk again next frame.
                if (_driver.EndSend(writer) < 0) break;
                link.ChunkSent();
            }
            if (link.SaidGoodbye(Time.realtimeSinceStartup, LingerSeconds)) _finished.Add(connection);
        }

        /// <summary>Releases the native driver. Safe to call twice.</summary>
        internal void Free()
        {
            if (_freed) return;
            _freed = true;
            _dialling?.TrySetException(new IOException("cancelled"));
            if (_driver.IsCreated) _driver.Dispose();
        }
    }

    /// <summary>The host's end: guests arriving through the relay.</summary>
    public sealed class RelayListener : INetListener
    {
        private readonly RelayDriver _driver;
        internal readonly Queue<RelayLink> Arrived = new Queue<RelayLink>();

        internal RelayListener(RelayDriver driver) => _driver = driver;

        /// <summary>The relay dropped this room: its code no longer works.</summary>
        public bool Lost { get; internal set; }

        public ushort LocalPort => _driver.LocalPort;

        public void Pump() { }   // RelayTicker does

        public bool TryAccept(out INetLink link)
        {
            link = Arrived.Count > 0 ? Arrived.Dequeue() : null;
            return link != null;
        }

        public void Dispose() => _driver.Retire();
    }

    /// <summary>
    /// One connection inside a RelayDriver. Packets are small, messages aren't, so
    /// each message goes out as chunks of [1 byte: 1 = more to come, 0 = last]
    /// [bytes] and is put back together on arrival — the reliable pipeline
    /// already keeps them complete and in order.
    /// </summary>
    public sealed class RelayLink : INetLink
    {
        /// <summary>Unsent bytes that may pile up before the other side is given up on.</summary>
        private const int MaxQueuedBytes = 8 * 1024 * 1024;

        private readonly RelayDriver _driver;
        private readonly object _lock = new object();
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();
        private int _queuedBytes;
        private int _sentOfFirst;       // how much of the message at the head is already out
        private bool _finishing;
        private float _goodbyeAt = -1f;
        private MemoryStream _partial = new MemoryStream();
        private List<byte[]> _early = new List<byte[]>();   // arrived before Start()
        private string _earlyClose;
        private bool _closedRaised;
        private volatile bool _dropped;

        public event Action<byte[]> OnMessage;
        public event Action<string> OnClosed;

        internal RelayLink(RelayDriver driver) => _driver = driver;

        internal bool Dropped => _dropped;

        public void Start()
        {
            var early = _early;
            _early = null;
            foreach (var message in early) OnMessage?.Invoke(message);
            if (_earlyClose != null) OnClosed?.Invoke(_earlyClose);
        }

        public void Pump() { }   // RelayTicker does

        public void Send(byte[] message)
        {
            lock (_lock)
            {
                if (_dropped || _finishing || _closedRaised) return;
                if (_queuedBytes + message.Length <= MaxQueuedBytes)
                {
                    _queuedBytes += message.Length;
                    _outbox.Enqueue(message);
                    return;
                }
            }
            RaiseClosed("the other side stopped responding");
            _dropped = true;
        }

        public void CloseAfterSending()
        {
            lock (_lock)
            {
                if (_dropped || _finishing) return;
                _finishing = true;
            }
            _driver.Tick();   // out now: if the game is quitting there is no next frame
        }

        public void Dispose() => _dropped = true;

        // ---- called by RelayDriver ----

        /// <summary>One packet in. False = nonsense, or a message over the limit.</summary>
        internal bool Receive(byte[] packet, int maxMessageBytes)
        {
            if (_finishing || _dropped) return true;   // leaving: no longer listening
            if (packet.Length < 2 || packet[0] > 1 || _partial.Length + packet.Length - 1 > maxMessageBytes) return false;
            _partial.Write(packet, 1, packet.Length - 1);
            if (packet[0] == 1) return true;

            byte[] message = _partial.ToArray();
            _partial.SetLength(0);
            if (_early != null) _early.Add(message);
            else OnMessage?.Invoke(message);
            return true;
        }

        internal bool PeekChunk(out byte[] chunk)
        {
            lock (_lock)
            {
                chunk = null;
                if (_outbox.Count == 0) return false;
                byte[] message = _outbox.Peek();
                int size = Math.Min(RelayDriver.ChunkBytes, message.Length - _sentOfFirst);
                chunk = new byte[size + 1];
                chunk[0] = (byte)(_sentOfFirst + size < message.Length ? 1 : 0);
                Buffer.BlockCopy(message, _sentOfFirst, chunk, 1, size);
                return true;
            }
        }

        internal void ChunkSent()
        {
            lock (_lock)
            {
                _sentOfFirst += RelayDriver.ChunkBytes;
                if (_sentOfFirst < _outbox.Peek().Length) return;
                _queuedBytes -= _outbox.Dequeue().Length;
                _sentOfFirst = 0;
            }
        }

        /// <summary>We're leaving, everything is out, and it has had time to arrive.</summary>
        internal bool SaidGoodbye(float now, float linger)
        {
            lock (_lock)
            {
                if (!_finishing || _outbox.Count > 0) return false;
                if (_goodbyeAt < 0f) _goodbyeAt = now;
                return now - _goodbyeAt >= linger;
            }
        }

        internal void RaiseClosed(string reason)
        {
            lock (_lock)
            {
                if (_closedRaised || _finishing || _dropped) return;
                _closedRaised = true;
            }
            if (_early != null) _earlyClose = reason;
            else OnClosed?.Invoke(reason);
        }
    }
}
