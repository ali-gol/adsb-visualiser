using Microsoft.Extensions.Logging.Abstractions;
using ModernRadar.Core.Models;
using ModernRadar.Infrastructure.Tracking;
using Xunit;

namespace ModernRadar.Tests;

public class InMemoryTrackerTests
{
    private static BaseStationMessage CreateMsg(
        string hex,
        string? callsign = null,
        int? altitude = null,
        int? speed = null,
        int? track = null,
        double? lat = null,
        double? lon = null) =>
        new("MSG", "3", "1", "1", hex, "1",
            DateTime.UtcNow.Date, TimeSpan.Zero, DateTime.UtcNow.Date, TimeSpan.Zero,
            callsign, altitude, speed, track, lat, lon, null, null, null, null, null, null);

    [Fact]
    public void ProcessMessage_ReportsIsNewStrictlyOncePerHex()
    {
        var tracker = new InMemoryTracker(NullLogger<InMemoryTracker>.Instance);

        bool ok1 = tracker.ProcessMessage(CreateMsg("4b8429", altitude: 15000), out var ac1, out bool isNew1);
        bool ok2 = tracker.ProcessMessage(CreateMsg("4B8429", callsign: "PGT2816"), out var ac2, out bool isNew2);
        bool ok3 = tracker.ProcessMessage(CreateMsg("4B8429", speed: 340, track: 45), out var ac3, out bool isNew3);

        Assert.True(ok1 && ok2 && ok3);
        Assert.True(isNew1);
        Assert.False(isNew2);
        Assert.False(isNew3);

        Assert.NotNull(ac3);
        Assert.Equal("4B8429", ac3.Hex);
        Assert.Equal("PGT2816", ac3.Callsign);
        Assert.Equal(15000, ac3.Altitude);
        Assert.Equal(340, ac3.Speed);
        Assert.Equal(45, ac3.Track);
    }

    [Fact]
    public void GetAircraft_IsCaseInsensitiveAndReturnsIsolatedSnapshot()
    {
        var tracker = new InMemoryTracker(NullLogger<InMemoryTracker>.Instance);
        tracker.ProcessMessage(CreateMsg("4B8429", altitude: 10000), out _, out _);
        tracker.UpdateEnrichment("4b8429", ac =>
        {
            ac.Registration = "TC-AAI";
            ac.ImageUrls = ["https://example.com/1.jpg"];
        });

        var snapshot = tracker.GetAircraft("4b8429");
        Assert.NotNull(snapshot);
        Assert.Equal("TC-AAI", snapshot.Registration);

        // Mutating the snapshot must NOT mutate tracked state
        snapshot.Registration = "MUTATED";
        snapshot.ImageUrls.Add("https://example.com/2.jpg");

        var fresh = tracker.GetAircraft("4B8429");
        Assert.Equal("TC-AAI", fresh!.Registration);
        Assert.Single(fresh.ImageUrls);
    }

    [Fact]
    public void CleanupStaleAircraft_RemovesExpiredEntries()
    {
        var tracker = new InMemoryTracker(NullLogger<InMemoryTracker>.Instance);
        tracker.ProcessMessage(CreateMsg("4B8429"), out _, out _);
        tracker.UpdateEnrichment("4B8429", ac => ac.LastSeen = DateTime.UtcNow.AddMinutes(-5));

        tracker.CleanupStaleAircraft(TimeSpan.FromSeconds(60));
        Assert.Equal(0, tracker.ActiveCount);
    }
}
