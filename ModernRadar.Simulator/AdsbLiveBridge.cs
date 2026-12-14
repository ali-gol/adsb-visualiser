using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace ModernRadar.Simulator;

public sealed record LiveAircraftFrame(
    string Hex,
    string? Callsign,
    double Latitude,
    double Longitude,
    int? Altitude,
    double? SpeedKts,
    double? TrackDeg,
    int? VerticalSpeedFpm,
    string? Squawk,
    bool IsOnGround,
    DateTime LastSeenUtc);

/// <summary>
/// Polls free, no-API-key community ADS-B APIs (primary: opendata.adsb.fi, fallback: api.adsb.lol)
/// round-robin across configured zones (default: West & East Turkey at 5s interval) and emits standard SBS-1 lines.
/// </summary>
public sealed class AdsbLiveBridge : IDisposable
{
    private readonly SimulatorConfig _config;
    private readonly HttpClient _httpClient;
    private readonly ConcurrentDictionary<string, LiveAircraftFrame> _active = new(StringComparer.OrdinalIgnoreCase);

    public AdsbLiveBridge(SimulatorConfig config)
    {
        _config = config;
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(10)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("ModernRadar-Bridge/1.1 (+https://github.com/ali-gol/adsb-visualiser)");
    }

    public IReadOnlyList<LiveAircraftFrame> GetSnapshot()
    {
        EvictStale();
        return _active.Values.ToList();
    }

    public async Task RunPollingLoopAsync(
        Func<IReadOnlyList<string>, Task> broadcastLinesAsync,
        CancellationToken cancellationToken)
    {
        int zoneIndex = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var zone = _config.Zones[zoneIndex];
            zoneIndex = (zoneIndex + 1) % _config.Zones.Count;

            var frames = await FetchZoneAsync(zone, cancellationToken);
            if (frames != null)
            {
                foreach (var frame in frames)
                {
                    _active[frame.Hex] = frame;
                }

                EvictStale();

                if (frames.Count > 0)
                {
                    var lines = BuildSbsLines(frames);
                    await broadcastLinesAsync(lines);
                }

                Console.WriteLine(
                    $"[{DateTime.Now:HH:mm:ss}] Polled '{zone.Name}' ({zone.Lat:F2}, {zone.Lon:F2}, {zone.RadiusNm}NM) -> {frames.Count} flights in zone | {_active.Count} total active");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(_config.PollIntervalSeconds), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public static List<string> BuildSbsLines(IEnumerable<LiveAircraftFrame> frames)
    {
        var lines = new List<string>();
        var now = DateTime.UtcNow;
        string dateStr = now.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);
        string timeStr = now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

        foreach (var ac in frames)
        {
            if (!string.IsNullOrWhiteSpace(ac.Callsign))
            {
                lines.Add($"MSG,1,1,1,{ac.Hex},1,{dateStr},{timeStr},{dateStr},{timeStr},{ac.Callsign},,,,,,,,,,,");
            }

            string alt = ac.Altitude.HasValue ? ac.Altitude.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
            string lat = ac.Latitude.ToString("F5", CultureInfo.InvariantCulture);
            string lon = ac.Longitude.ToString("F5", CultureInfo.InvariantCulture);
            string squawk = ac.Squawk ?? string.Empty;
            string gnd = ac.IsOnGround ? "1" : "0";

            lines.Add($"MSG,3,1,1,{ac.Hex},1,{dateStr},{timeStr},{dateStr},{timeStr},,{alt},,,{lat},{lon},,{squawk},0,0,0,{gnd}");

            if (ac.SpeedKts.HasValue || ac.TrackDeg.HasValue || ac.VerticalSpeedFpm.HasValue)
            {
                string spd = ac.SpeedKts.HasValue ? ac.SpeedKts.Value.ToString("F1", CultureInfo.InvariantCulture) : string.Empty;
                string trk = ac.TrackDeg.HasValue ? ac.TrackDeg.Value.ToString("F1", CultureInfo.InvariantCulture) : string.Empty;
                string vs = ac.VerticalSpeedFpm.HasValue ? ac.VerticalSpeedFpm.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;
                lines.Add($"MSG,4,1,1,{ac.Hex},1,{dateStr},{timeStr},{dateStr},{timeStr},,,{spd},{trk},,,{vs},,,,,");
            }
        }

        return lines;
    }

    private async Task<List<LiveAircraftFrame>?> FetchZoneAsync(PollingZone zone, CancellationToken cancellationToken)
    {
        string latStr = zone.Lat.ToString("F4", CultureInfo.InvariantCulture);
        string lonStr = zone.Lon.ToString("F4", CultureInfo.InvariantCulture);

        string primaryUrl = _config.PrimaryProvider.Equals("adsb.lol", StringComparison.OrdinalIgnoreCase)
            ? $"https://api.adsb.lol/v2/point/{latStr}/{lonStr}/{zone.RadiusNm}"
            : $"https://opendata.adsb.fi/api/v3/lat/{latStr}/lon/{lonStr}/dist/{zone.RadiusNm}";

        var result = await TryFetchEndpointAsync(primaryUrl, cancellationToken);
        if (result != null) return result;

        if (_config.EnableFallbackProvider)
        {
            string fallbackUrl = _config.PrimaryProvider.Equals("adsb.lol", StringComparison.OrdinalIgnoreCase)
                ? $"https://opendata.adsb.fi/api/v3/lat/{latStr}/lon/{lonStr}/dist/{zone.RadiusNm}"
                : $"https://api.adsb.lol/v2/point/{latStr}/{lonStr}/{zone.RadiusNm}";

            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Primary feed unavailable for '{zone.Name}', trying fallback {fallbackUrl}...");
            return await TryFetchEndpointAsync(fallbackUrl, cancellationToken);
        }

        return null;
    }

    private async Task<List<LiveAircraftFrame>?> TryFetchEndpointAsync(string url, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] HTTP {(int)response.StatusCode} from {url}");
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            return ParseAdsbJson(doc.RootElement, _config.FilterToBounds ? _config.Bounds : null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] Feed error ({url}): {ex.Message}");
            return null;
        }
    }

    public static List<LiveAircraftFrame> ParseAdsbJson(JsonElement root, GeoBounds? bounds)
    {
        var results = new List<LiveAircraftFrame>();
        var now = DateTime.UtcNow;

        JsonElement array;
        if (root.TryGetProperty("ac", out var acProp) && acProp.ValueKind == JsonValueKind.Array)
        {
            array = acProp;
        }
        else if (root.TryGetProperty("aircraft", out var aircraftProp) && aircraftProp.ValueKind == JsonValueKind.Array)
        {
            array = aircraftProp;
        }
        else
        {
            return results;
        }

        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            if (!item.TryGetProperty("hex", out var hexProp) || hexProp.ValueKind != JsonValueKind.String) continue;
            string hex = (hexProp.GetString() ?? string.Empty).Trim().ToUpperInvariant();
            if (!IsValidIcaoHex(hex)) continue;

            if (!TryReadDouble(item, "lat", out double lat) || !TryReadDouble(item, "lon", out double lon)) continue;
            if (bounds != null && !bounds.Contains(lat, lon)) continue;

            string? callsign = null;
            if (item.TryGetProperty("flight", out var flightProp) && flightProp.ValueKind == JsonValueKind.String)
            {
                string trimmed = (flightProp.GetString() ?? string.Empty).Trim().ToUpperInvariant();
                if (!string.IsNullOrEmpty(trimmed)) callsign = trimmed;
            }

            int? altitude = null;
            bool isOnGround = false;
            if (item.TryGetProperty("alt_baro", out var altBaro))
            {
                if (altBaro.ValueKind == JsonValueKind.String
                    && string.Equals(altBaro.GetString(), "ground", StringComparison.OrdinalIgnoreCase))
                {
                    isOnGround = true;
                    altitude = 0;
                }
                else if (altBaro.ValueKind == JsonValueKind.Number && altBaro.TryGetDouble(out double altD))
                {
                    altitude = (int)Math.Round(altD);
                }
            }
            if (!altitude.HasValue && TryReadDouble(item, "alt_geom", out double altGeom))
            {
                altitude = (int)Math.Round(altGeom);
            }

            double? gs = TryReadDouble(item, "gs", out double gsVal) ? gsVal : null;
            double? track = TryReadDouble(item, "track", out double trkVal) ? trkVal : null;

            int? vs = null;
            if (TryReadDouble(item, "baro_rate", out double br)) vs = (int)Math.Round(br);
            else if (TryReadDouble(item, "geom_rate", out double gr)) vs = (int)Math.Round(gr);

            string? squawk = null;
            if (item.TryGetProperty("squawk", out var sqProp) && sqProp.ValueKind == JsonValueKind.String)
            {
                string sq = (sqProp.GetString() ?? string.Empty).Trim();
                if (!string.IsNullOrEmpty(sq)) squawk = sq;
            }

            results.Add(new LiveAircraftFrame(
                Hex: hex,
                Callsign: callsign,
                Latitude: lat,
                Longitude: lon,
                Altitude: altitude,
                SpeedKts: gs,
                TrackDeg: track,
                VerticalSpeedFpm: vs,
                Squawk: squawk,
                IsOnGround: isOnGround,
                LastSeenUtc: now));
        }

        return results;
    }

    private static bool IsValidIcaoHex(string hex)
    {
        if (hex.Length != 6) return false;
        foreach (char c in hex)
        {
            if (!Uri.IsHexDigit(c)) return false;
        }
        return true;
    }

    private static bool TryReadDouble(JsonElement obj, string propName, out double value)
    {
        if (obj.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value)
            && !double.IsNaN(value) && !double.IsInfinity(value))
        {
            return true;
        }
        value = 0;
        return false;
    }

    private void EvictStale()
    {
        int staleSeconds = Math.Max(45, _config.Zones.Count * _config.PollIntervalSeconds * 3);
        DateTime cutoff = DateTime.UtcNow.AddSeconds(-staleSeconds);

        foreach (var kvp in _active)
        {
            if (kvp.Value.LastSeenUtc < cutoff)
            {
                _active.TryRemove(kvp.Key, out _);
            }
        }
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
