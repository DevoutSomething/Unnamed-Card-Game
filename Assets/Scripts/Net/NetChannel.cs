using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Game.Net
{
    /// <summary>
    /// The game's messages over one INetLink: NetMessage objects in and out as
    /// UTF-8 JSON, gzipped when large. Messages arrive on whatever thread the
    /// link uses and wait in a queue; call Pump() from a MonoBehaviour's Update()
    /// to dispatch OnMessage / OnDisconnected on the main thread, where it's safe
    /// to touch GameState, UI, etc. Sends can be called from any thread.
    ///
    /// LIVENESS: a peer that disappears without hanging up (crash, sleep, Wi-Fi
    /// gone) can leave a connection that looks open forever. So a link that has
    /// been silent for SilenceTimeoutMs is declared dead, and once the handshake
    /// is done each side sends a HeartbeatMessage every HeartbeatMs from a
    /// background timer — a live peer is never silent that long, even with its
    /// main thread busy. The answers also measure PingMs. The game never sees any
    /// of them.
    /// </summary>
    public class NetChannel : IDisposable
    {
        // ---- knobs (easily changeable) ----
        public const int DefaultMaxMessageBytes = 16 * 1024 * 1024;
        /// <summary>Messages longer than this are gzipped (a full state shrinks ~10x).</summary>
        private const int CompressAboveBytes = 1024;
        /// <summary>Unread messages that may pile up before the sender is cut off.</summary>
        private const int MaxInbox = 2000;

        /// <summary>How long a connection may be silent before it's declared
        /// dead. Before the handshake this is also how long a new connection gets
        /// to introduce itself. A tuning knob (the tests shorten it).</summary>
        public static int SilenceTimeoutMs { get; set; } = 10000;

        /// <summary>Heartbeats come five times per timeout, so a couple of late
        /// ones never trip it.</summary>
        public static int HeartbeatMs => Math.Max(100, SilenceTimeoutMs / 5);

        private readonly INetLink _link;
        private readonly int _maxMessageBytes;
        private readonly ConcurrentQueue<NetMessage> _inbox = new ConcurrentQueue<NetMessage>();
        private Timer _heartbeat;
        private volatile bool _closed;      // over: nothing more goes in or out
        private volatile string _pendingDisconnectReason;
        private bool _disconnectReported;
        private long _lastHeard = Stopwatch.GetTimestamp();
        private int _pingMs = -1;

        public event Action<NetMessage> OnMessage;
        public event Action<string> OnDisconnected;

        /// <summary>Round trip to the other side, in ms (-1 = not measured yet).</summary>
        public int PingMs => _pingMs;

        /// <param name="maxMessageBytes">Largest message accepted, AFTER
        /// unpacking — so a small gzip can't unfold into gigabytes.</param>
        public NetChannel(INetLink link, int maxMessageBytes = DefaultMaxMessageBytes)
        {
            _link = link;
            _maxMessageBytes = maxMessageBytes;
            _link.OnMessage += HandleBytes;
            _link.OnClosed += QueueDisconnect;
            _link.Start();
        }

        /// <summary>
        /// Starts the "still here" pings. Call once the handshake is done — not
        /// before: a build too old to know the message would hang up on it
        /// instead of answering "version mismatch".
        /// </summary>
        public void StartHeartbeat()
        {
            if (_heartbeat != null || _closed) return;
            _heartbeat = new Timer(_ => Send(new HeartbeatMessage { Ping = Stopwatch.GetTimestamp() }), null, 0, HeartbeatMs);
        }

        public void Send(NetMessage msg)
        {
            if (!_closed) _link.Send(Pack(msg));
        }

        /// <summary>Sends one last message (a rejection, a goodbye) and hangs up
        /// once it's out. Raises no OnDisconnected: this side chose to leave.</summary>
        public void SendAndClose(NetMessage msg)
        {
            if (_closed) return;
            Send(msg);
            _closed = true;
            StopHeartbeat();
            _link.CloseAfterSending();
        }

        /// <summary>Call once per frame from the main thread.</summary>
        public void Pump()
        {
            _link.Pump();

            // _closed inside the loop too: a handler may hang up half way through the queue.
            while (!_disconnectReported && _inbox.TryDequeue(out var msg))
                OnMessage?.Invoke(msg);

            if (!_closed && ElapsedMs(Interlocked.Read(ref _lastHeard)) > SilenceTimeoutMs)
                QueueDisconnect("lost contact (no word from the other side for a while)");

            if (_pendingDisconnectReason != null && !_disconnectReported)
            {
                _disconnectReported = true;
                _link.Dispose();
                OnDisconnected?.Invoke(_pendingDisconnectReason);
            }
        }

        private static double ElapsedMs(long since) =>
            (Stopwatch.GetTimestamp() - since) * 1000.0 / Stopwatch.Frequency;

        /// <summary>Any thread: one message off the link.</summary>
        private void HandleBytes(byte[] bytes)
        {
            if (_closed) return;
            Interlocked.Exchange(ref _lastHeard, Stopwatch.GetTimestamp());
            try
            {
                var msg = Unpack(bytes, _maxMessageBytes);
                if (msg is HeartbeatMessage beat)
                {
                    if (beat.Ping != 0) Send(new HeartbeatMessage { Pong = beat.Ping });
                    if (beat.Pong != 0) _pingMs = (int)Math.Max(0, Math.Min(int.MaxValue, ElapsedMs(beat.Pong)));
                    return;
                }
                if (msg == null || _inbox.Count >= MaxInbox) throw new IOException("too many or empty messages");
                _inbox.Enqueue(msg);
            }
            catch (Exception e)
            {
                QueueDisconnect($"the other side sent something unreadable ({e.Message})");
            }
        }

        // ------------------------------------------------------------------
        // Bytes. JSON starts with '{', gzip with 1F 8B, so the two need no marker —
        // and a build from before compression can still read a (short) rejection.
        // ------------------------------------------------------------------

        internal static byte[] Pack(NetMessage msg)
        {
            byte[] json = Encoding.UTF8.GetBytes(NetJson.Serialize(msg));
            if (json.Length <= CompressAboveBytes) return json;
            using (var packed = new MemoryStream())
            {
                using (var gzip = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
                    gzip.Write(json, 0, json.Length);
                return packed.ToArray();
            }
        }

        internal static NetMessage Unpack(byte[] bytes, int maxBytes)
        {
            if (bytes.Length > maxBytes) throw new IOException("message too large");
            if (bytes.Length > 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                using (var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress))
                using (var plain = new MemoryStream())
                {
                    var buffer = new byte[16 * 1024];
                    int read;
                    while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        if (plain.Length + read > maxBytes) throw new IOException("message too large");
                        plain.Write(buffer, 0, read);
                    }
                    bytes = plain.ToArray();
                }
            }
            return NetJson.Deserialize<NetMessage>(Encoding.UTF8.GetString(bytes));
        }

        private void QueueDisconnect(string reason)
        {
            if (_closed) return;   // already over, or our own goodbye
            _pendingDisconnectReason = reason ?? "connection closed";
            _closed = true;
            StopHeartbeat();
        }

        private void StopHeartbeat()
        {
            var timer = _heartbeat;
            _heartbeat = null;
            try { timer?.Dispose(); } catch { /* already gone */ }
        }

        /// <summary>A connection failure in words a player understands.</summary>
        public static string Describe(Exception e)
        {
            for (var x = e; x != null; x = x.InnerException)
            {
                if (x is TimeoutException) return x.Message;
                if (x is SocketException se)
                {
                    switch (se.SocketErrorCode)
                    {
                        case SocketError.TimedOut:
                            return "lost contact (no word from the other side for a while)";
                        case SocketError.ConnectionRefused:
                            return "nobody is hosting at that address";
                        case SocketError.HostNotFound:
                        case SocketError.NoData:
                            return "couldn't find that address";
                        case SocketError.HostUnreachable:
                        case SocketError.NetworkUnreachable:
                            return "that address can't be reached from this network";
                        case SocketError.ConnectionReset:
                            return "the connection was reset";
                        case SocketError.ConnectionAborted:
                            return "the connection was dropped";
                    }
                }
            }
            return (e is AggregateException a ? a.GetBaseException() : e).Message;
        }

        public void Dispose()
        {
            _closed = true;
            StopHeartbeat();
            _link.Dispose();
        }
    }
}
