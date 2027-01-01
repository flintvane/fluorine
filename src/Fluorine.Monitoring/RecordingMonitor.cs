using System.Collections.Generic;
using System.IO;
using Fluorine.Monitoring.Protocol;

namespace Fluorine.Monitoring;

/// <summary>
/// In-memory monitor that records encoded protobuf bytes in its ring buffer (never holding
/// references to Fluorine objects) and decodes them on demand. Ideal for tests and diagnostics.
/// </summary>
public sealed class RecordingMonitor : ProtobufMonitorBase
{
    /// <summary>Creates a recording monitor with the given options.</summary>
    public RecordingMonitor(MonitorOptions options = null)
        : base(options ?? new MonitorOptions { RingBufferCapacity = 10_000 })
    {
    }

    /// <inheritdoc/>
    protected override void OnEncodedEvent(ulong sequence, byte[] delimitedBytes)
    {
        // Events are already stored in the base class ring buffer as encoded bytes.
    }

    /// <summary>
    /// Flushes pending events and returns the decoded <see cref="Envelope"/> list currently in the ring buffer.
    /// </summary>
    public IReadOnlyList<Envelope> GetEvents(bool flush = true)
    {
        if (flush)
            Flush();

        var buffered = SnapshotRingLocked();
        var list = new List<Envelope>(buffered.Length);
        foreach (var item in buffered)
        {
            using var ms = new MemoryStream(item.DelimitedBytes, writable: false);
            list.Add(Envelope.Parser.ParseDelimitedFrom(ms));
        }
        return list;
    }
}
