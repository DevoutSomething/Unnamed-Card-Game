using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Game.Net
{
    /// <summary>
    /// One TCP connection, framed as [4-byte little-endian length][UTF8 JSON].
    /// Reads happen on a dedicated background thread and land in a thread-safe
    /// queue; call Pump() from a MonoBehaviour's Update() to dispatch OnMessage/
    /// OnDisconnected on the main thread, where it's safe to touch GameState,
    /// UI, etc. Sends can be called from any thread.
    ///
    /// LIVENESS: a peer that disappears without hanging up (crash, sleep, Wi-Fi
    /// gone) leaves a TCP connection that looks open forever. So every read has
    /// a timeout (SilenceTimeoutMs), and once the handshake is done each side
    /// sends a HeartbeatMessage every HeartbeatMs from a background timer — a
    /// live peer is never silent that long, even with its main thread busy or
    /// its window in the background. Heartbeats are swallowed here; the game
    /// never sees them.
    /// </summary>
    public class NetChannel : IDisposable
    {
        private const int MaxFrameBytes = 16 * 1024 * 1024;

        /// <summary>How long a connection may be silent before it's declared
        /// dead. Before the handshake this is also how long a new connection gets
        /// to introduce itself. A tuning knob (the headless tests shorten it).</summary>
        public static int SilenceTimeoutMs { get; set; } = 10000;

        /// <summary>Heartbeats come five times per timeout, so a couple of late
        /// ones never trip it.</summary>
        public static int HeartbeatMs => Math.Max(100, SilenceTimeoutMs / 5);

        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly Thread _readThread;
        private readonly ConcurrentQueue<NetMessage> _inbox = new ConcurrentQueue<NetMessage>();
        private readonly object _writeLock = new object();
        private Timer _heartbeat;
        private volatile bool _closed;
        private volatile bool _closing;   // SendAndClose: hanging up on purpose, nothing to report
        private volatile string _pendingDisconnectReason;
        private bool _disconnectReported;

        public event Action<NetMessage> OnMessage;
        public event Action<string> OnDisconnected;

        public NetChannel(TcpClient tcp)
        {
            _tcp = tcp;
            _tcp.NoDelay = true;
            _tcp.ReceiveTimeout = SilenceTimeoutMs;   // a silent peer is noticed (see class doc)
            _stream = tcp.GetStream();
            _readThread = new Thread(ReadLoop) { IsBackground = true, Name = "NetChannel-Read" };
            _readThread.Start();
        }

        /// <summary>
        /// Starts the "still here" pings. Call once the handshake is done — not
        /// before: a build too old to know the message would hang up on it
        /// instead of answering "version mismatch".
        /// </summary>
        public void StartHeartbeat()
        {
            if (_heartbeat != null || _closed) return;
            _heartbeat = new Timer(_ => Send(new HeartbeatMessage()), null, HeartbeatMs, HeartbeatMs);
        }

        public void Send(NetMessage msg)
        {
            if (_closed || _closing) return;
            byte[] body = Encoding.UTF8.GetBytes(NetJson.Serialize(msg));
            byte[] header = BitConverter.GetBytes(body.Length);
            try
            {
                lock (_writeLock)
                {
                    _stream.Write(header, 0, header.Length);
                    _stream.Write(body, 0, body.Length);
                }
            }
            catch (Exception e)
            {
                QueueDisconnect(Describe(e));
            }
        }

        /// <summary>
        /// Sends one last message (a rejection, a goodbye) and hangs up
        /// gracefully: our side stops sending, the read thread keeps draining
        /// until the peer closes too (or the silence timeout passes), then the
        /// socket closes. Closing straight away with unread data would reset the
        /// connection — and could wipe the message before the peer reads it.
        /// Raises no OnDisconnected: this side chose to leave.
        /// </summary>
        public void SendAndClose(NetMessage msg)
        {
            if (_closed || _closing) return;
            Send(msg);
            _closing = true;
            StopHeartbeat();
            try { _tcp.Client.Shutdown(SocketShutdown.Send); }
            catch { Dispose(); }
        }

        /// <summary>Call once per frame from the main thread.</summary>
        public void Pump()
        {
            while (_inbox.TryDequeue(out var msg))
                OnMessage?.Invoke(msg);

            if (_pendingDisconnectReason != null && !_disconnectReported)
            {
                _disconnectReported = true;
                OnDisconnected?.Invoke(_pendingDisconnectReason);
            }
        }

        private void ReadLoop()
        {
            string reason = null;
            try
            {
                byte[] header = new byte[4];
                while (!_closed)
                {
                    if (!ReadExact(header, 4)) { reason = "the other side closed the connection"; break; }
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > MaxFrameBytes)
                        throw new IOException($"invalid frame length {length}");

                    byte[] body = new byte[length];
                    if (!ReadExact(body, length)) { reason = "the other side closed the connection"; break; }

                    var msg = NetJson.Deserialize<NetMessage>(Encoding.UTF8.GetString(body));
                    if (msg is HeartbeatMessage || _closing) continue;   // liveness only / draining before close
                    _inbox.Enqueue(msg);
                }
            }
            catch (Exception e)
            {
                reason = Describe(e);
            }

            if (_closing) { Dispose(); return; }   // our own goodbye finished: nothing to report
            if (!_closed) QueueDisconnect(reason ?? "connection closed");
        }

        private bool ReadExact(byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int read = _stream.Read(buffer, offset, count - offset);
                if (read <= 0) return false;
                offset += read;
            }
            return true;
        }

        private void QueueDisconnect(string reason)
        {
            if (_closing) return;
            _closed = true;
            StopHeartbeat();
            if (_pendingDisconnectReason == null) _pendingDisconnectReason = reason;
        }

        private void StopHeartbeat()
        {
            var timer = _heartbeat;
            _heartbeat = null;
            try { timer?.Dispose(); } catch { /* already gone */ }
        }

        /// <summary>A socket failure in words a player understands.</summary>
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
            return e.Message;
        }

        public void Dispose()
        {
            _closed = true;
            StopHeartbeat();
            try { _stream?.Close(); } catch { /* already gone */ }
            try { _tcp?.Close(); } catch { /* already gone */ }
        }
    }
}
