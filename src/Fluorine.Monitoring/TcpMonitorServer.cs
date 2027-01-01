using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using Fluorine.Monitoring.Protocol;
using Google.Protobuf;

namespace Fluorine.Monitoring;

/// <summary>
/// Listens on a TCP port for viewers. When a viewer connects, it sends <see cref="Hello"/>,
/// replays the ring buffer framed by <see cref="ReplayBegin"/> and <see cref="ReplayEnd"/>,
/// and then streams live events. Viewers may send length-delimited <see cref="Command"/> messages
/// on the same connection.
/// </summary>
public sealed class TcpMonitorServer : ProtobufMonitorBase
{
    sealed class ClientConnection : IDisposable
    {
        readonly TcpMonitorServer _server;
        readonly TcpClient _client;
        readonly NetworkStream _stream;
        readonly ConcurrentQueue<byte[]> _sendQueue = new();
        readonly SemaphoreSlim _sendSignal = new(0);
        int _sendCount;
        volatile bool _closed;

        public ClientConnection(TcpMonitorServer server, TcpClient client)
        {
            _server = server;
            _client = client;
            _stream = client.GetStream();
        }

        public void Start(BufferedEvent[] replay)
        {
            var writer = new Thread(() => WriteLoop(replay))
            {
                IsBackground = true,
                Name = "Fluorine.Monitor.ClientWriter"
            };
            var reader = new Thread(ReadLoop)
            {
                IsBackground = true,
                Name = "Fluorine.Monitor.ClientReader"
            };
            writer.Start();
            reader.Start();
        }

        public void EnqueueBytes(byte[] bytes)
        {
            if (_closed) return;
            if (Volatile.Read(ref _sendCount) >= _server.Options.QueueCapacity)
                return;
            _sendQueue.Enqueue(bytes);
            Interlocked.Increment(ref _sendCount);
            _sendSignal.Release();
        }

        void WriteLoop(BufferedEvent[] replay)
        {
            try
            {
                var hello = EncodeDelimited(_server.CreateHelloEnvelope());
                _stream.Write(hello, 0, hello.Length);

                if (replay.Length > 0)
                {
                    var begin = EncodeDelimited(new Envelope
                    {
                        ReplayBegin = new ReplayBegin
                        {
                            Count = (ulong)replay.Length,
                            OldestSequence = replay[0].Sequence
                        }
                    });
                    _stream.Write(begin, 0, begin.Length);

                    foreach (var item in replay)
                        _stream.Write(item.DelimitedBytes, 0, item.DelimitedBytes.Length);

                    var end = EncodeDelimited(new Envelope { ReplayEnd = new ReplayEnd() });
                    _stream.Write(end, 0, end.Length);
                }

                _stream.Flush();

                while (!_closed)
                {
                    _sendSignal.Wait();
                    while (_sendQueue.TryDequeue(out var bytes))
                    {
                        Interlocked.Decrement(ref _sendCount);
                        _stream.Write(bytes, 0, bytes.Length);
                    }
                    _stream.Flush();
                }
            }
            catch
            {
                // Client disconnected or stream closed.
            }
            finally
            {
                Close();
            }
        }

        void ReadLoop()
        {
            try
            {
                while (!_closed)
                {
                    var cmd = Command.Parser.ParseDelimitedFrom(_stream);
                    if (cmd == null)
                        break;

                    // Execute triggers off the reader thread so we never hold monitor locks.
                    ThreadPool.QueueUserWorkItem(state =>
                    {
                        var c = (Command)state;
                        var result = _server.ExecuteCommand(c);
                        var env = _server.CreateCommandResultEnvelope(result);
                        EnqueueBytes(EncodeDelimited(env));
                    }, cmd);
                }
            }
            catch
            {
                // Client disconnected.
            }
            finally
            {
                Close();
            }
        }

        public void Close()
        {
            if (_closed) return;
            _closed = true;
            _server.RemoveClient(this);
            try { _sendSignal.Release(); } catch { }
            try { _stream.Dispose(); } catch { }
            try { _client.Close(); } catch { }
        }

        public void Dispose() => Close();
    }

    readonly TcpListener _listener;
    readonly List<ClientConnection> _clients = new();
    readonly Thread _acceptThread;
    volatile bool _stopped;

    /// <summary>The TCP port the server is listening on (useful when port 0 was requested).</summary>
    public int Port { get; }

    /// <summary>
    /// Creates and starts a TCP monitoring server on <paramref name="port"/> (0 for an ephemeral port).
    /// </summary>
    public TcpMonitorServer(int port = 5999, MonitorOptions options = null, IPAddress bindAddress = null)
        : base(options)
    {
        _listener = new TcpListener(bindAddress ?? IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _acceptThread = new Thread(AcceptLoop)
        {
            IsBackground = true,
            Name = "Fluorine.Monitor.Accept"
        };
        _acceptThread.Start();
    }

    void AcceptLoop()
    {
        try
        {
            while (!_stopped)
            {
                var tcpClient = _listener.AcceptTcpClient();
                tcpClient.NoDelay = true;
                var conn = new ClientConnection(this, tcpClient);
                var replay = SnapshotRingLocked(() => _clients.Add(conn));
                conn.Start(replay);
            }
        }
        catch
        {
            // Listener stopped.
        }
    }

    void RemoveClient(ClientConnection conn)
    {
        SnapshotRingLocked(() => _clients.Remove(conn));
    }

    /// <inheritdoc/>
    protected override void OnEncodedEvent(ulong sequence, byte[] delimitedBytes)
    {
        // Called under _ringLock when ring buffer is enabled; lock when disabled.
        if (Options.RingBufferCapacity > 0)
        {
            for (var i = 0; i < _clients.Count; i++)
                _clients[i].EnqueueBytes(delimitedBytes);
        }
        else
        {
            SnapshotRingLocked(() =>
            {
                for (var i = 0; i < _clients.Count; i++)
                    _clients[i].EnqueueBytes(delimitedBytes);
            });
        }
    }

    /// <inheritdoc/>
    protected override void OnWriterStopping(byte[] sessionEndBytes)
    {
        ClientConnection[] snapshot = null;
        SnapshotRingLocked(() =>
        {
            snapshot = _clients.ToArray();
            _clients.Clear();
        });
        if (snapshot == null) return;
        foreach (var c in snapshot)
        {
            c.EnqueueBytes(sessionEndBytes);
            c.Close();
        }
    }

    /// <inheritdoc/>
    public override void Dispose()
    {
        _stopped = true;
        try { _listener.Stop(); } catch { }
        base.Dispose();
    }
}
