using System.Security.Cryptography;

namespace HongChuangLink.Host;

/// <summary>
/// A single event recorded for a device. <c>V</c> is the envelope version, <c>Seq</c> is the device-local
/// monotonic sequence number, <c>Id</c> identifies the event across devices, <c>Type</c> classifies it,
/// <c>Ts</c> is the Unix timestamp in milliseconds, and <c>Payload</c> carries the event body.
/// </summary>
public sealed record DeviceEventEnvelope(int V, long Seq, string Id, string Type, long Ts, object Payload);

/// <summary>
/// The result of a cursor-based event query for one device. <c>AfterSeq</c> echoes the requested cursor,
/// <c>LatestSeq</c> is the newest assigned sequence number, <c>Truncated</c> indicates that events between
/// the cursor and the retained window were evicted, and <c>Events</c> holds the matching events in
/// ascending sequence order.
/// </summary>
public sealed record EventQueryResult(string DeviceId, long AfterSeq, long LatestSeq, bool Truncated,
    IReadOnlyList<DeviceEventEnvelope> Events);

/// <summary>
/// A thread-safe, in-memory event log that keeps a bounded, per-device window of events with monotonic
/// sequence numbers. Each device has its own cursor, so events appended to many devices at once share an
/// event identifier while receiving independent sequence numbers. Eviction is recorded so that clients
/// can detect that a gap in their cursor has been dropped.
/// </summary>
public sealed class EventLogStore
{
    /// <summary>
    /// The default maximum number of events retained per device when no explicit capacity is supplied.
    /// </summary>
    public const int DefaultMaxEventsPerDevice = 256;

    /// <summary>
    /// The maximum number of events a single query may return.
    /// </summary>
    public const int MaxQueryLimit = 256;

    private readonly object _gate = new();
    private readonly int _maxEventsPerDevice;
    private readonly Dictionary<string, DeviceState> _devices = new(StringComparer.Ordinal);

    /// <summary>
    /// Creates a store that retains at most <paramref name="maxEventsPerDevice"/> events per device.
    /// </summary>
    /// <param name="maxEventsPerDevice">The per-device retention capacity, which must be at least one.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="maxEventsPerDevice"/> is less than one.
    /// </exception>
    public EventLogStore(int maxEventsPerDevice = DefaultMaxEventsPerDevice)
    {
        if (maxEventsPerDevice < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEventsPerDevice));
        }

        _maxEventsPerDevice = maxEventsPerDevice;
    }

    /// <summary>
    /// Appends an event to a single device's log, assigning the next sequence number for that device and
    /// evicting the oldest event when the per-device capacity is exceeded.
    /// </summary>
    /// <param name="deviceId">The device identifier; must not be empty.</param>
    /// <param name="type">The event type; must not be empty.</param>
    /// <param name="payload">The event body; must not be null.</param>
    /// <param name="eventId">
    /// An optional event identifier. When empty, a new 32-character hexadecimal identifier is generated.
    /// </param>
    /// <param name="tsMs">
    /// An optional Unix timestamp in milliseconds. Defaults to the current UTC time.
    /// </param>
    /// <returns>The recorded envelope.</returns>
    /// <exception cref="ArgumentException">Thrown when <paramref name="deviceId"/> or <paramref name="type"/> is empty.</exception>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="payload"/> is null.</exception>
    public DeviceEventEnvelope Append(string deviceId, string type, object payload, string? eventId = null,
        long? tsMs = null)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
        {
            throw new ArgumentException("A device identifier is required.", nameof(deviceId));
        }

        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException("An event type is required.", nameof(type));
        }

        ArgumentNullException.ThrowIfNull(payload);

        var id = string.IsNullOrWhiteSpace(eventId) ? NewEventId() : eventId;
        var timestamp = tsMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

        lock (_gate)
        {
            var state = GetOrCreateLocked(deviceId);
            return AppendLocked(state, id, type, timestamp, payload);
        }
    }

    /// <summary>
    /// Appends the same logical event to multiple devices. Every device shares the supplied event
    /// identifier and timestamp but receives its own sequence number. Duplicate and blank identifiers are
    /// ignored.
    /// </summary>
    /// <param name="deviceIds">The device identifiers to append to; duplicates are ignored.</param>
    /// <param name="type">The event type; must not be empty.</param>
    /// <param name="payload">The event body; must not be null.</param>
    /// <param name="sharedEventId">
    /// An optional event identifier shared by every device. When empty, a new 32-character hexadecimal
    /// identifier is generated.
    /// </param>
    /// <param name="tsMs">
    /// An optional Unix timestamp in milliseconds shared by every device. Defaults to the current UTC time.
    /// </param>
    /// <returns>A case-sensitive map from device identifier to the envelope recorded for that device.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="deviceIds"/> or <paramref name="payload"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="type"/> is empty.</exception>
    public IReadOnlyDictionary<string, DeviceEventEnvelope> AppendToDevices(IEnumerable<string> deviceIds,
        string type, object payload, string? sharedEventId = null, long? tsMs = null)
    {
        ArgumentNullException.ThrowIfNull(deviceIds);

        if (string.IsNullOrWhiteSpace(type))
        {
            throw new ArgumentException("An event type is required.", nameof(type));
        }

        ArgumentNullException.ThrowIfNull(payload);

        var id = string.IsNullOrWhiteSpace(sharedEventId) ? NewEventId() : sharedEventId;
        var timestamp = tsMs ?? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var results = new Dictionary<string, DeviceEventEnvelope>(StringComparer.Ordinal);

        lock (_gate)
        {
            foreach (var deviceId in deviceIds)
            {
                if (string.IsNullOrWhiteSpace(deviceId) || results.ContainsKey(deviceId))
                {
                    continue;
                }

                var state = GetOrCreateLocked(deviceId);
                results[deviceId] = AppendLocked(state, id, type, timestamp, payload);
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the events for a device whose sequence number is greater than <paramref name="afterSeq"/>,
    /// in ascending order and limited to at most <paramref name="limit"/> entries. The result reports the
    /// device's latest sequence number and whether any requested events were already evicted.
    /// </summary>
    /// <param name="deviceId">The device identifier to query.</param>
    /// <param name="afterSeq">The exclusive cursor; must be zero or greater.</param>
    /// <param name="limit">The maximum number of events to return, clamped to the valid range.</param>
    /// <returns>The query result for the device, or an empty result when the device has no state.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="afterSeq"/> is negative.</exception>
    public EventQueryResult QueryAfter(string deviceId, long afterSeq, int limit = 100)
    {
        if (afterSeq < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(afterSeq));
        }

        var effectiveLimit = Math.Clamp(limit, 1, MaxQueryLimit);

        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceId, out var state))
            {
                return new EventQueryResult(deviceId, afterSeq, 0, false, Array.Empty<DeviceEventEnvelope>());
            }

            var latestSeq = state.NextSeq - 1;
            var truncated = state.TotalEvictedHighestSeq > afterSeq;
            var events = new List<DeviceEventEnvelope>(Math.Min(effectiveLimit, state.Events.Count));
            foreach (var envelope in state.Events)
            {
                if (envelope.Seq <= afterSeq)
                {
                    continue;
                }

                events.Add(envelope);
                if (events.Count >= effectiveLimit)
                {
                    break;
                }
            }

            return new EventQueryResult(deviceId, afterSeq, latestSeq, truncated, events);
        }
    }

    /// <summary>
    /// Returns the highest sequence number assigned to a device, or zero when the device is unknown or the
    /// identifier is empty.
    /// </summary>
    /// <param name="deviceId">The device identifier to inspect.</param>
    /// <returns>The device's latest sequence number, or zero when none exists.</returns>
    public long GetLatestSeq(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return 0;
        }

        lock (_gate)
        {
            return _devices.TryGetValue(deviceId, out var state) ? state.NextSeq - 1 : 0;
        }
    }

    /// <summary>
    /// Removes a device's event queue and sequence state. Use this when a device is revoked or replaced.
    /// </summary>
    /// <param name="deviceId">The device identifier to remove; empty identifiers are ignored.</param>
    public void PurgeDevice(string? deviceId)
    {
        if (string.IsNullOrEmpty(deviceId))
        {
            return;
        }

        lock (_gate)
        {
            _devices.Remove(deviceId);
        }
    }

    /// <summary>
    /// Clears every device's event queue and sequence state.
    /// </summary>
    public void Clear()
    {
        lock (_gate)
        {
            _devices.Clear();
        }
    }

    private DeviceState GetOrCreateLocked(string deviceId)
    {
        if (!_devices.TryGetValue(deviceId, out var state))
        {
            state = new DeviceState();
            _devices[deviceId] = state;
        }

        return state;
    }

    private DeviceEventEnvelope AppendLocked(DeviceState state, string id, string type, long timestamp, object payload)
    {
        var seq = state.NextSeq++;
        var envelope = new DeviceEventEnvelope(1, seq, id, type, timestamp, payload);
        state.Events.Enqueue(envelope);
        while (state.Events.Count > _maxEventsPerDevice)
        {
            var evicted = state.Events.Dequeue();
            if (evicted.Seq > state.TotalEvictedHighestSeq)
            {
                state.TotalEvictedHighestSeq = evicted.Seq;
            }
        }

        return envelope;
    }

    private static string NewEventId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    private sealed class DeviceState
    {
        public long NextSeq { get; set; } = 1;
        public long TotalEvictedHighestSeq { get; set; }
        public Queue<DeviceEventEnvelope> Events { get; } = new();
    }
}
