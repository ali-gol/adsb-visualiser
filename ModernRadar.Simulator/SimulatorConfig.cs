using System.Globalization;
using System.Text.Json;

namespace ModernRadar.Simulator;

public sealed record PollingZone(string Name, double Lat, double Lon, int RadiusNm);

public sealed record GeoBounds(double MinLat, double MaxLat, double MinLon, double MaxLon)
{
    public bool Contains(double lat, double lon) =>
        lat >= MinLat && lat <= MaxLat && lon >= MinLon && lon <= MaxLon;
}

public sealed class SimulatorConfig
{
    public string Mode { get; set; } = "Live";
    public int TcpPort { get; set; } = 30003;
    public int PollIntervalSeconds { get; set; } = 5;
    public string PrimaryProvider { get; set; } = "adsb.fi";
    public bool EnableFallbackProvider { get; set; } = true;
    public bool FilterToBounds { get; set; } = true;
    public GeoBounds Bounds { get; set; } = new(35.6, 42.3, 25.4, 45.0);
    public List<PollingZone> Zones { get; set; } =
    [
        new("West Turkey", 39.0, 30.2, 250),
        new("East Turkey", 39.0, 39.8, 250)
    ];

    public bool IsLiveMode => Mode.Equals("Live", StringComparison.OrdinalIgnoreCase);

    public static SimulatorConfig Load(string[] args)
    {
        var config = new SimulatorConfig();
        LoadFromAppSettings(config);
        ApplyCliOverrides(config, args);

        config.PollIntervalSeconds = Math.Max(1, config.PollIntervalSeconds);
        if (config.Zones.Count == 0)
        {
            config.Zones.Add(new PollingZone("West Turkey", 39.0, 30.2, 250));
            config.Zones.Add(new PollingZone("East Turkey", 39.0, 39.8, 250));
        }

        return config;
    }

    private static void LoadFromAppSettings(SimulatorConfig config)
    {
        string? path = FindConfigFile();
        if (path == null) return;

        try
        {
            using var stream = File.OpenRead(path);
            using var doc = JsonDocument.Parse(stream);
            if (!doc.RootElement.TryGetProperty("Simulator", out var sim) || sim.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (TryGetString(sim, "Mode", out var mode)) config.Mode = mode;
            if (TryGetInt(sim, "TcpPort", out var port)) config.TcpPort = port;
            if (TryGetInt(sim, "PollIntervalSeconds", out var interval)) config.PollIntervalSeconds = interval;
            if (TryGetString(sim, "PrimaryProvider", out var provider)) config.PrimaryProvider = provider;
            if (TryGetBool(sim, "EnableFallbackProvider", out var fallback)) config.EnableFallbackProvider = fallback;
            if (TryGetBool(sim, "FilterToBounds", out var filter)) config.FilterToBounds = filter;

            if (sim.TryGetProperty("Bounds", out var bounds) && bounds.ValueKind == JsonValueKind.Object)
            {
                double minLat = TryGetDouble(bounds, "MinLat", out var v1) ? v1 : config.Bounds.MinLat;
                double maxLat = TryGetDouble(bounds, "MaxLat", out var v2) ? v2 : config.Bounds.MaxLat;
                double minLon = TryGetDouble(bounds, "MinLon", out var v3) ? v3 : config.Bounds.MinLon;
                double maxLon = TryGetDouble(bounds, "MaxLon", out var v4) ? v4 : config.Bounds.MaxLon;
                config.Bounds = new GeoBounds(minLat, maxLat, minLon, maxLon);
            }

            if (sim.TryGetProperty("Zones", out var zonesEl) && zonesEl.ValueKind == JsonValueKind.Array)
            {
                var loadedZones = new List<PollingZone>();
                foreach (var z in zonesEl.EnumerateArray())
                {
                    if (z.ValueKind != JsonValueKind.Object) continue;
                    string name = TryGetString(z, "Name", out var n) ? n : $"Zone-{loadedZones.Count + 1}";
                    if (TryGetDouble(z, "Lat", out var lat) && TryGetDouble(z, "Lon", out var lon))
                    {
                        int radius = TryGetInt(z, "RadiusNm", out var r) ? Math.Clamp(r, 1, 250) : 250;
                        loadedZones.Add(new PollingZone(name, lat, lon, radius));
                    }
                }
                if (loadedZones.Count > 0)
                {
                    config.Zones = loadedZones;
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Warning: Could not parse {path} ({ex.Message}). Using defaults.");
        }
    }

    private static void ApplyCliOverrides(SimulatorConfig config, string[] args)
    {
        double? customLat = null;
        double? customLon = null;
        int customRadius = 250;

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string? next = i + 1 < args.Length ? args[i + 1] : null;

            if (arg.Equals("--mode", StringComparison.OrdinalIgnoreCase) && next != null)
            {
                config.Mode = next;
                i++;
            }
            else if (arg.Equals("--mock", StringComparison.OrdinalIgnoreCase))
            {
                config.Mode = "Mock";
            }
            else if (arg.Equals("--live", StringComparison.OrdinalIgnoreCase))
            {
                config.Mode = "Live";
            }
            else if (arg.Equals("--port", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int p))
            {
                config.TcpPort = p;
                i++;
            }
            else if (arg.Equals("--interval", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int sec))
            {
                config.PollIntervalSeconds = sec;
                i++;
            }
            else if (arg.Equals("--no-bounds-filter", StringComparison.OrdinalIgnoreCase))
            {
                config.FilterToBounds = false;
            }
            else if (arg.Equals("--lat", StringComparison.OrdinalIgnoreCase)
                     && double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
            {
                customLat = lat;
                i++;
            }
            else if (arg.Equals("--lon", StringComparison.OrdinalIgnoreCase)
                     && double.TryParse(next, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
            {
                customLon = lon;
                i++;
            }
            else if (arg.Equals("--radius", StringComparison.OrdinalIgnoreCase) && int.TryParse(next, out int r))
            {
                customRadius = Math.Clamp(r, 1, 250);
                i++;
            }
        }

        if (customLat.HasValue && customLon.HasValue)
        {
            config.Zones = [new PollingZone("Custom CLI Zone", customLat.Value, customLon.Value, customRadius)];
        }
    }

    private static string? FindConfigFile()
    {
        string[] candidates =
        [
            Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"),
            Path.Combine(AppContext.BaseDirectory, "appsettings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "ModernRadar.Simulator", "appsettings.json")
        ];

        foreach (string c in candidates)
        {
            if (File.Exists(c)) return c;
        }
        return null;
    }

    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            string? s = prop.GetString()?.Trim();
            if (!string.IsNullOrEmpty(s))
            {
                value = s;
                return true;
            }
        }
        value = string.Empty;
        return false;
    }

    private static bool TryGetInt(JsonElement obj, string name, out int value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value))
        {
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryGetDouble(JsonElement obj, string name, out double value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out value))
        {
            return true;
        }
        value = 0;
        return false;
    }

    private static bool TryGetBool(JsonElement obj, string name, out bool value)
    {
        if (obj.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
        {
            value = prop.GetBoolean();
            return true;
        }
        value = false;
        return false;
    }
}
