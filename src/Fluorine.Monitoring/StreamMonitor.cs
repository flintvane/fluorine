using System;
using System.IO;
using Fluorine.Monitoring.Protocol;

namespace Fluorine.Monitoring;

/// <summary>
/// Writes length-delimited <see cref="Envelope"/> protobuf messages to any <see cref="Stream"/>
/// (such as a file, <see cref="MemoryStream"/>, or named pipe).
/// </summary>
public sealed class StreamMonitor : ProtobufMonitorBase
{
    readonly Stream _stream;
    readonly bool _leaveOpen;
    bool _helloWritten;

    /// <summary>
    /// Creates a stream monitor writing to <paramref name="stream"/>.
    /// </summary>
    public StreamMonitor(Stream stream, MonitorOptions options = null, bool leaveOpen = true)
        : base(options)
    {
        _stream = stream ?? throw new ArgumentNullException(nameof(stream));
        _leaveOpen = leaveOpen;
        WriteHello();
    }

    void WriteHello()
    {
        if (_helloWritten) return;
        _helloWritten = true;
        var bytes = EncodeDelimited(CreateHelloEnvelope());
        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush();
    }

    /// <inheritdoc/>
    protected override void OnEncodedEvent(ulong sequence, byte[] delimitedBytes)
    {
        _stream.Write(delimitedBytes, 0, delimitedBytes.Length);
        _stream.Flush();
    }

    /// <inheritdoc/>
    protected override void OnWriterStopping(byte[] sessionEndBytes)
    {
        try
        {
            _stream.Write(sessionEndBytes, 0, sessionEndBytes.Length);
            _stream.Flush();
        }
        catch
        {
            // Ignore stream errors on shutdown.
        }
        finally
        {
            if (!_leaveOpen)
            {
                try { _stream.Dispose(); }
                catch { }
            }
        }
    }
}
