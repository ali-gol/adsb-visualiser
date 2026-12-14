using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ModernRadar.Core.Interfaces;

namespace ModernRadar.Infrastructure.ExternalServices;

public record AdsbDbAircraftInfo(
    string? Registration,
    string? IcaoTypeCode,
    string? Model,
    string? ManufacturerName,
    string? Owner,
    string? CountryName,
    string? CountryIsoCode
);

public interface IAdsbDbClient
{
    bool IsEnabled { get; }
    Task<AdsbDbAircraftInfo?> GetAircraftAsync(string hex, CancellationToken cancellationToken = default);
    Task<FlightRouteDto?> GetRouteAsync(string callsign, CancellationToken cancellationToken = default);
}

/// <summary>
/// Free, no-API-key online enrichment fallback using ADSBDB (https://api.adsbdb.com/v0/).
/// Uses System.Text.Json JsonDocument directly for full trimming/AOT compatibility.
/// Controlled by configuration key Enrichment:EnableOnlineFallback (default: true).
/// </summary>
public class AdsbDbClient : IAdsbDbClient
{
    private const string BaseUrl = "https://api.adsbdb.com/v0";
    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _cache;
    private readonly ILogger<AdsbDbClient> _logger;

    public bool IsEnabled { get; }

    public AdsbDbClient(
        HttpClient httpClient,
        IConfiguration configuration,
        IMemoryCache cache,
        ILogger<AdsbDbClient> logger)
    {
        _httpClient = httpClient;
        _cache = cache;
        _logger = logger;
        string? enabledRaw = configuration["Enrichment:EnableOnlineFallback"];
        IsEnabled = string.IsNullOrWhiteSpace(enabledRaw) || !bool.TryParse(enabledRaw, out bool parsed) || parsed;
    }

    public async Task<AdsbDbAircraftInfo?> GetAircraftAsync(string hex, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(hex)) return null;

        string cleanHex = hex.Trim().ToUpperInvariant();
        string cacheKey = $"adsbdb_ac_{cleanHex}";

        if (_cache.TryGetValue(cacheKey, out AdsbDbAircraftInfo? cached))
        {
            return cached;
        }

        try
        {
            using var response = await _httpClient.GetAsync(
                $"{BaseUrl}/aircraft/{Uri.EscapeDataString(cleanHex)}",
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _cache.Set<AdsbDbAircraftInfo?>(cacheKey, null, TimeSpan.FromHours(1));
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("ADSBDB aircraft lookup returned {Status} for {Hex}", response.StatusCode, cleanHex);
                _cache.Set<AdsbDbAircraftInfo?>(cacheKey, null, TimeSpan.FromMinutes(2));
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("response", out var resp)
                || resp.ValueKind != JsonValueKind.Object
                || !resp.TryGetProperty("aircraft", out var ac)
                || ac.ValueKind != JsonValueKind.Object)
            {
                _cache.Set<AdsbDbAircraftInfo?>(cacheKey, null, TimeSpan.FromHours(1));
                return null;
            }

            string? registration = GetString(ac, "registration");
            string? icaoType = GetString(ac, "icao_type");
            string? typeName = GetString(ac, "type");
            string? manufacturer = GetString(ac, "manufacturer");
            string? owner = GetString(ac, "registered_owner");
            string? countryName = GetString(ac, "registered_owner_country_name");
            string? countryIso = GetString(ac, "registered_owner_country_iso_name")?.ToLowerInvariant();

            string? fullModel = null;
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                fullModel = !string.IsNullOrWhiteSpace(manufacturer)
                    && !typeName.StartsWith(manufacturer, StringComparison.OrdinalIgnoreCase)
                    ? $"{manufacturer} {typeName}"
                    : typeName;
            }
            else if (!string.IsNullOrWhiteSpace(icaoType))
            {
                fullModel = !string.IsNullOrWhiteSpace(manufacturer)
                    ? $"{manufacturer} {icaoType}"
                    : icaoType;
            }

            var info = new AdsbDbAircraftInfo(
                Registration: registration,
                IcaoTypeCode: icaoType,
                Model: fullModel,
                ManufacturerName: manufacturer,
                Owner: owner,
                CountryName: countryName,
                CountryIsoCode: string.IsNullOrWhiteSpace(countryIso)
                    ? CountryIsoMapper.ToIsoCode(countryName)
                    : countryIso
            );

            _cache.Set(cacheKey, info, TimeSpan.FromHours(24));
            return info;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ADSBDB aircraft lookup failed for {Hex} (offline or unreachable)", cleanHex);
            _cache.Set<AdsbDbAircraftInfo?>(cacheKey, null, TimeSpan.FromMinutes(2));
            return null;
        }
    }

    public async Task<FlightRouteDto?> GetRouteAsync(string callsign, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled || string.IsNullOrWhiteSpace(callsign)) return null;

        string cleanCallsign = callsign.Trim().ToUpperInvariant();
        string cacheKey = $"adsbdb_route_{cleanCallsign}";

        if (_cache.TryGetValue(cacheKey, out FlightRouteDto? cached))
        {
            return cached;
        }

        try
        {
            using var response = await _httpClient.GetAsync(
                $"{BaseUrl}/callsign/{Uri.EscapeDataString(cleanCallsign)}",
                cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                _cache.Set<FlightRouteDto?>(cacheKey, null, TimeSpan.FromMinutes(30));
                return null;
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("ADSBDB route lookup returned {Status} for {Callsign}", response.StatusCode, cleanCallsign);
                _cache.Set<FlightRouteDto?>(cacheKey, null, TimeSpan.FromMinutes(2));
                return null;
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("response", out var resp)
                || resp.ValueKind != JsonValueKind.Object
                || !resp.TryGetProperty("flightroute", out var fr)
                || fr.ValueKind != JsonValueKind.Object)
            {
                _cache.Set<FlightRouteDto?>(cacheKey, null, TimeSpan.FromMinutes(30));
                return null;
            }

            string? originIata = null, originName = null, originCity = null;
            if (fr.TryGetProperty("origin", out var origin) && origin.ValueKind == JsonValueKind.Object)
            {
                originIata = GetString(origin, "iata_code") ?? GetString(origin, "icao_code");
                originName = GetString(origin, "name");
                originCity = GetString(origin, "municipality") ?? GetString(origin, "city") ?? originName;
            }

            string? destIata = null, destName = null, destCity = null;
            if (fr.TryGetProperty("destination", out var dest) && dest.ValueKind == JsonValueKind.Object)
            {
                destIata = GetString(dest, "iata_code") ?? GetString(dest, "icao_code");
                destName = GetString(dest, "name");
                destCity = GetString(dest, "municipality") ?? GetString(dest, "city") ?? destName;
            }

            string? airlineName = null, airlineIata = null, airlineIcao = null;
            if (fr.TryGetProperty("airline", out var airline) && airline.ValueKind == JsonValueKind.Object)
            {
                airlineName = GetString(airline, "name");
                airlineIata = GetString(airline, "iata");
                airlineIcao = GetString(airline, "icao");
            }

            if (originIata == null && destIata == null && airlineName == null)
            {
                _cache.Set<FlightRouteDto?>(cacheKey, null, TimeSpan.FromMinutes(30));
                return null;
            }

            string? logo = StandingDataSqbRouteProvider.BuildLogoUrl(airlineIata, airlineIcao, cleanCallsign);
            var route = new FlightRouteDto(
                OriginIata: originIata,
                OriginName: originName,
                DestinationIata: destIata,
                DestinationName: destName,
                AirlineName: airlineName,
                AirlineIata: airlineIata,
                AirlineLogo: logo,
                OriginCity: originCity,
                DestinationCity: destCity
            );

            _cache.Set(cacheKey, route, TimeSpan.FromHours(6));
            return route;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "ADSBDB route lookup failed for {Callsign} (offline or unreachable)", cleanCallsign);
            _cache.Set<FlightRouteDto?>(cacheKey, null, TimeSpan.FromMinutes(2));
            return null;
        }
    }

    private static string? GetString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? value = prop.GetString()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}
