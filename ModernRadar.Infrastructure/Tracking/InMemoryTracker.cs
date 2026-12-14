using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using ModernRadar.Core.Entities;
using ModernRadar.Core.Interfaces;
using ModernRadar.Core.Models;

namespace ModernRadar.Infrastructure.Tracking;

public class InMemoryTracker : IAircraftTracker
{
    private sealed class TrackedAircraft
    {
        public object SyncRoot { get; } = new();
        public Aircraft State { get; }

        public TrackedAircraft(Aircraft state)
        {
            State = state;
        }
    }

    private readonly ConcurrentDictionary<string, TrackedAircraft> _tracker = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<InMemoryTracker> _logger;

    public InMemoryTracker(ILogger<InMemoryTracker> logger)
    {
        _logger = logger;
    }

    public int ActiveCount => _tracker.Count;

    public bool ProcessMessage(BaseStationMessage message, [NotNullWhen(true)] out Aircraft? updatedAircraft, out bool isNew)
    {
        updatedAircraft = null;
        isNew = false;

        if (string.IsNullOrWhiteSpace(message.Hex)) return false;

        string hex = message.Hex.Trim().ToUpperInvariant();
        bool created = false;

        if (!_tracker.TryGetValue(hex, out var entry))
        {
            var candidate = new TrackedAircraft(new Aircraft { Hex = hex });
            if (_tracker.TryAdd(hex, candidate))
            {
                entry = candidate;
                created = true;
            }
            else
            {
                entry = _tracker.GetOrAdd(hex, h => new TrackedAircraft(new Aircraft { Hex = h }));
            }
        }

        lock (entry.SyncRoot)
        {
            UpdateAircraftState(entry.State, message);
            updatedAircraft = entry.State.Clone();
        }

        isNew = created;
        return true;
    }

    public Aircraft? GetAircraft(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex)) return null;
        if (!_tracker.TryGetValue(hex.Trim(), out var entry)) return null;

        lock (entry.SyncRoot)
        {
            return entry.State.Clone();
        }
    }

    public void UpdateEnrichment(string hex, Action<Aircraft> updateAction)
    {
        if (string.IsNullOrWhiteSpace(hex)) return;
        if (!_tracker.TryGetValue(hex.Trim(), out var entry)) return;

        lock (entry.SyncRoot)
        {
            updateAction(entry.State);
        }
    }

    private static void UpdateAircraftState(Aircraft aircraft, BaseStationMessage msg)
    {
        if (!string.IsNullOrWhiteSpace(msg.Callsign)) aircraft.Callsign = msg.Callsign;
        if (msg.Altitude.HasValue) aircraft.Altitude = msg.Altitude.Value;
        if (msg.GroundSpeed.HasValue) aircraft.Speed = msg.GroundSpeed.Value;
        if (msg.Track.HasValue) aircraft.Track = msg.Track.Value;
        if (msg.Latitude.HasValue) aircraft.Latitude = msg.Latitude.Value;
        if (msg.Longitude.HasValue) aircraft.Longitude = msg.Longitude.Value;
        if (msg.VerticalRate.HasValue) aircraft.VerticalSpeed = msg.VerticalRate.Value;

        aircraft.UpdateLastSeen();
    }

    public IEnumerable<Aircraft> GetActiveAircraft()
    {
        var snapshot = new List<Aircraft>(_tracker.Count);
        foreach (var entry in _tracker.Values)
        {
            lock (entry.SyncRoot)
            {
                snapshot.Add(entry.State.Clone());
            }
        }
        return snapshot;
    }

    public void CleanupStaleAircraft(TimeSpan timeout)
    {
        var now = DateTime.UtcNow;

        foreach (var kvp in _tracker)
        {
            DateTime lastSeen;
            lock (kvp.Value.SyncRoot)
            {
                lastSeen = kvp.Value.State.LastSeen;
            }

            if (now - lastSeen > timeout)
            {
                if (_tracker.TryRemove(kvp.Key, out _))
                {
                    _logger.LogDebug("Removed stale aircraft {Hex}", kvp.Key);
                }
            }
        }
    }
}
