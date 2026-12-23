using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Game.Net
{
    /// <summary>
    /// An INetLink over TCP: the LAN, or an address typed by hand (a VPN such as
    /// Tailscale). Each message is framed as [4-byte little-endian length][bytes].
    ///
    /// One background thread reads, another writes. The writer is why Send can't
    /// block: a socket write waits when the other side has stopped reading, and
    /// on the host's main thread that wait would freeze the match for both.
    /// </summary>
    public sealed class TcpLink : INetLink
    {
        // ---- knobs (easily changeable) ----
        private const int MaxFrameBytes = 16 * 1024 * 1024;
        /// <summary>Unsent bytes that may pile up before the other side is given up on.</summary>
        private const int MaxQueuedBytes = 8 * 1024 * 1024;
        /// <summary>After our goodbye, how long the other side gets to hang up too.</summary>
        private const int LingerMs = 3000;
        /// <summary>How long a goodbye may hold up the caller. It normally takes
        /// under a millisecond; it matters when the game is quitting, because the
        /// process would otherwise end before the writer thread sent it.</summary>
        private const int GoodbyeFlushMs = 250;

        private readonly TcpClient _tcp;
        private readonly NetworkStream _stream;
        private readonly int _maxFrameBytes;
        private readonly Queue<byte[]> _outbox = new Queue<byte[]>();   // also the lock for everything below it
        private int _queuedBytes;
        private bool _finishing;          // no more sends: hang up once the outbox is empty
        private readonly ManualResetEventSlim _flushed = new ManualResetEventSlim(false);
        private Timer _linger;
        private volatile bool _disposed;
        private int _closedRaised;

        public event Action<byte[]> OnMessage;
        public event Action<string> OnClosed;

        /// <param name="maxFrameBytes">Largest message accepted from the other side.</param>
        public TcpLink(TcpClient tcp, int maxFrameBytes = MaxFrameBytes)
        {
            _tcp = tcp;
            _tcp.NoDelay = true;
            _stream = tcp.GetStream();
            _maxFrameBytes = maxFrameBytes;
        }

        /// <summary>Dials an address. The task fails with a readable message.</summary>
        public static Task<INetLink> ConnectAsync(string address, int port, int timeoutMs) => Task.Run<INetLink>(() =>
        {
            var tcp = new TcpClient();
            try
            {
                if (!tcp.ConnectAsync(address, port).Wait(timeoutMs))
                    throw new TimeoutException("no answer from that address — check it, and that the game there is hosting");
                return new TcpLink(tcp);
            }
            catch
            {
                tcp.Close();
                throw;
            }
        });

        public void Start()
        {
            new Thread(ReadLoop) { IsBackground = true, Name = "TcpLink-Read" }.Start();
            new Thread(WriteLoop) { IsBackground = true, Name = "TcpLink-Write" }.Start();
        }

        public void Pump() { }   // its own threads do the work

        public void Send(byte[] message)
        {
            bool stuck = false;
            lock (_outbox)
            {
                if (_disposed || _finishing) return;
                if (_queuedBytes + message.Length > MaxQueuedBytes) stuck = true;
                else
                {
                    _queuedBytes += message.Length;
                    _outbox.Enqueue(message);
                    Monitor.PulseAll(_outbox);
                }
            }
            if (stuck) Closed("the other side stopped responding");
        }

        public void CloseAfterSending()
        {
            lock (_outbox)
            {
                if (_disposed || _finishing) return;
                _finishing = true;
                Monitor.PulseAll(_outbox);
            }
            _linger = new Timer(_ => Dispose(), null, LingerMs, Timeout.Infinite);
            _flushed.Wait(GoodbyeFlushMs);
        }

        private void WriteLoop()
        {
            try
            {
                while (true)
                {
                    byte[] message;
                    lock (_outbox)
                    {
                        while (_outbox.Count == 0 && !_finishing && !_disposed) Monitor.Wait(_outbox);
                        if (_disposed) return;
                        if (_outbox.Count == 0) break;   // finishing, and everything is out
                        message = _outbox.Dequeue();
                    }
                    byte[] header = BitConverter.GetBytes(message.Length);
                    _stream.Write(header, 0, header.Length);
                    _stream.Write(message, 0, message.Length);
                    lock (_outbox) _queuedBytes -= message.Length;
                }
                // Stop sending but keep reading (ReadLoop drains) until the peer
                // hangs up too: closing with unread data would reset the connection
                // and could wipe our last message before the peer reads it.
                _tcp.Client.Shutdown(SocketShutdown.Send);
            }
            catch (Exception e)
            {
                Closed(NetChannel.Describe(e));
            }
            finally
            {
                _flushed.Set();
            }
        }

        private void ReadLoop()
        {
            string reason = "the other side closed the connection";
            try
            {
                byte[] header = new byte[4];
                while (!_disposed && ReadExact(header, 4))
                {
                    int length = BitConverter.ToInt32(header, 0);
                    if (length <= 0 || length > _maxFrameBytes) throw new IOException($"invalid message size {length}");
                    byte[] body = new byte[length];
                    if (!ReadExact(body, length)) break;
                    if (!_finishing) OnMessage?.Invoke(body);
                }
            }
            catch (Exception e)
            {
                reason = NetChannel.Describe(e);
            }
            Closed(reason);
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

        /// <summary>The connection is over; reported unless we were the ones leaving.</summary>
        private void Closed(string reason)
        {
            bool ours = _disposed || _finishing;
            Dispose();
            if (!ours && Interlocked.Exchange(ref _closedRaised, 1) == 0) OnClosed?.Invoke(reason);
        }

        public void Dispose()
        {
            lock (_outbox)
            {
                if (_disposed) return;
                _disposed = true;
                _outbox.Clear();
                Monitor.PulseAll(_outbox);
            }
            _linger?.Dispose();
            try { _stream.Close(); } catch { /* already gone */ }
            try { _tcp.Close(); } catch { /* already gone */ }
            _flushed.Set();
        }
    }

    /// <summary>Accepts TCP connections on a port (the LAN side of a room).</summary>
    public sealed class TcpLinkListener : INetListener
    {
        private readonly TcpListener _listener;
        private readonly int _maxFrameBytes;
        private readonly ConcurrentQueue<TcpClient> _accepted = new ConcurrentQueue<TcpClient>();
        private volatile bool _disposed;

        /// <summary>The port actually listened on (useful when 0 = any was asked for).</summary>
        public int Port { get; }

        public TcpLinkListener(int port, int maxFrameBytes)
        {
            _maxFrameBytes = maxFrameBytes;
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            new Thread(AcceptLoop) { IsBackground = true, Name = "TcpLinkListener-Accept" }.Start();
        }

        private void AcceptLoop()
        {
            try
            {
                while (!_disposed) _accepted.Enqueue(_listener.AcceptTcpClient());
            }
            catch { /* listener stopped — exit quietly */ }
        }

        public void Pump() { }

        public bool TryAccept(out INetLink link)
        {
            link = null;
            while (_accepted.TryDequeue(out var tcp))
            {
                try { link = new TcpLink(tcp, _maxFrameBytes); return true; }
                catch { tcp.Close(); /* hung up before we got to them: next */ }
            }
            return false;
        }

        public void Dispose()
        {
            _disposed = true;
            try { _listener.Stop(); } catch { /* already gone */ }
            while (_accepted.TryDequeue(out var tcp)) tcp.Close();
        }
    }
}
