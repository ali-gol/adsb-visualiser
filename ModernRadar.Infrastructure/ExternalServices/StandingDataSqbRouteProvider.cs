using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using ModernRadar.Core.Interfaces;

namespace ModernRadar.Infrastructure.ExternalServices;

/// <summary>
/// Resolves flight route and airline information using pure ADO.NET against local StandingData.sqb,
/// with leading-zero callsign normalization, optional free ADSBDB online fallback, and Operator airline fallback.
/// Zero ORM / Dapper dependencies (100% trim/AOT-safe).
/// </summary>
public partial class StandingDataSqbRouteProvider : IFlightRouteProvider
{
    private readonly string _connectionString;
    private readonly IMemoryCache _cache;
    private readonly ILogger<StandingDataSqbRouteProvider> _logger;
    private readonly IAdsbDbClient? _adsbDbClient;

    [GeneratedRegex(@"^([A-Z]{2,3})0+([1-9][0-9A-Z]*)$", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingZeroCallsignRegex();

    [GeneratedRegex(@"^([A-Z]{3})", RegexOptions.CultureInvariant)]
    private static partial Regex IcaoPrefixRegex();

    public StandingDataSqbRouteProvider(
        IConfiguration configuration,
        IMemoryCache cache,
        ILogger<StandingDataSqbRouteProvider> logger,
        IAdsbDbClient? adsbDbClient = null)
    {
        string rawConn = configuration.GetConnectionString("StandingDataDb")
            ?? throw new InvalidOperationException("Missing 'ConnectionStrings:StandingDataDb' in configuration.");

        _connectionString = SqliteConnectionHelper.ResolveConnectionString(rawConn);
        _cache = cache;
        _logger = logger;
        _adsbDbClient = adsbDbClient;
    }

    public async Task<FlightRouteDto?> GetRouteAsync(string callsign, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return null;

        string normalized = callsign.Trim().ToUpperInvariant();
        string cacheKey = $"sdsqb_{normalized}";

        if (_cache.TryGetValue(cacheKey, out FlightRouteDto? cached))
        {
            return cached;
        }

        var candidates = BuildCallsignCandidates(normalized);
        bool localDbFailed = false;

        // 1. Local StandingData.sqb Route lookup (exact match + leading-zero stripped match)
        FlightRouteDto? result = null;
        try
        {
            result = await QueryLocalRouteAsync(candidates, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            localDbFailed = true;
            _logger.LogError(ex, "StandingData.sqb route query failed for callsign {Callsign}", normalized);
        }

        // 2. Optional free no-API-key ADSBDB online fallback on local miss
        if (result == null && _adsbDbClient is { IsEnabled: true })
        {
            foreach (string candidate in candidates)
            {
                result = await _adsbDbClient.GetRouteAsync(candidate, cancellationToken);
                if (result != null) break;
            }
        }

        // 3. Airline-only fallback from StandingData.sqb Operator table (e.g., charter/dynamic callsigns)
        if (result == null && !localDbFailed)
        {
            try
            {
                result = await QueryLocalOperatorFallbackAsync(normalized, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                localDbFailed = true;
                _logger.LogError(ex, "StandingData.sqb operator fallback query failed for callsign {Callsign}", normalized);
            }
        }

        // Never cache when local SQLite threw an exception (prevents 12h cache poisoning on transient/CWD issues).
        if (!localDbFailed)
        {
            TimeSpan ttl = result switch
            {
                { OriginIata: not null } or { DestinationIata: not null } => TimeSpan.FromHours(12),
                not null => TimeSpan.FromMinutes(30), // Airline-only fallback; re-check sooner if route appears online
                null => TimeSpan.FromMinutes(15)
            };
            _cache.Set(cacheKey, result, ttl);
        }

        return result;
    }

    internal static IReadOnlyList<string> BuildCallsignCandidates(string normalizedCallsign)
    {
        var list = new List<string>(2) { normalizedCallsign };
        var match = LeadingZeroCallsignRegex().Match(normalizedCallsign);
        if (match.Success)
        {
            string stripped = match.Groups[1].Value + match.Groups[2].Value;
            if (!stripped.Equals(normalizedCallsign, StringComparison.Ordinal))
            {
                list.Add(stripped);
            }
        }
        return list;
    }

    private async Task<FlightRouteDto?> QueryLocalRouteAsync(IReadOnlyList<string> candidates, CancellationToken cancellationToken)
    {
        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        foreach (string candidate in candidates)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT
                    origin.Iata AS OriginIata,
                    origin.Icao AS OriginIcao,
                    origin.Name AS OriginName,
                    origin.Location AS OriginLocation,
                    dest.Iata AS DestinationIata,
                    dest.Icao AS DestinationIcao,
                    dest.Name AS DestinationName,
                    dest.Location AS DestinationLocation,
                    op.Name AS AirlineName,
                    op.Icao AS AirlineIcao,
                    op.Iata AS AirlineIata
                FROM Route r
                INNER JOIN Airport origin ON origin.AirportId = r.FromAirportId
                INNER JOIN Airport dest ON dest.AirportId = r.ToAirportId
                LEFT JOIN Operator op ON op.OperatorId = r.OperatorId
                WHERE r.Callsign = @Callsign
                LIMIT 1
                """;
            cmd.Parameters.AddWithValue("@Callsign", candidate);

            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                string? originIata = GetClean(reader, 0);
                string? originIcao = GetClean(reader, 1);
                string? originName = GetClean(reader, 2);
                string? originLocation = GetClean(reader, 3);
                string? destIata = GetClean(reader, 4);
                string? destIcao = GetClean(reader, 5);
                string? destName = GetClean(reader, 6);
                string? destLocation = GetClean(reader, 7);
                string? airlineName = GetClean(reader, 8);
                string? airlineIcao = GetClean(reader, 9);
                string? airlineIata = GetClean(reader, 10);

                string? logo = BuildLogoUrl(airlineIata, airlineIcao, candidate);
                return new FlightRouteDto(
                    OriginIata: originIata ?? originIcao,
                    OriginName: originName,
                    DestinationIata: destIata ?? destIcao,
                    DestinationName: destName,
                    AirlineName: airlineName,
                    AirlineIata: airlineIata,
                    AirlineLogo: logo,
                    OriginCity: originLocation ?? originName,
                    DestinationCity: destLocation ?? destName
                );
            }
        }

        return null;
    }

    private async Task<FlightRouteDto?> QueryLocalOperatorFallbackAsync(string normalizedCallsign, CancellationToken cancellationToken)
    {
        var prefixMatch = IcaoPrefixRegex().Match(normalizedCallsign);
        if (!prefixMatch.Success) return null;

        string icaoPrefix = prefixMatch.Groups[1].Value;

        await using var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(cancellationToken);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Name, Icao, Iata
            FROM Operator
            WHERE Icao = @Icao
            LIMIT 1
            """;
        cmd.Parameters.AddWithValue("@Icao", icaoPrefix);

        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken)) return null;

        string? airlineName = GetClean(reader, 0);
        string? airlineIcao = GetClean(reader, 1);
        string? airlineIata = GetClean(reader, 2);
        if (airlineName == null) return null;

        return new FlightRouteDto(
            OriginIata: null,
            OriginName: null,
            DestinationIata: null,
            DestinationName: null,
            AirlineName: airlineName,
            AirlineIata: airlineIata,
            AirlineLogo: BuildLogoUrl(airlineIata, airlineIcao, normalizedCallsign),
            OriginCity: null,
            DestinationCity: null
        );
    }

    private static string? GetClean(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return null;
        string? value = reader.GetString(ordinal)?.Trim();
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static string? BuildLogoUrl(string? iata, string? icao, string callsign)
    {
        if (!string.IsNullOrWhiteSpace(iata) && iata.Length == 2)
        {
            return $"https://pics.avs.io/200/200/{Uri.EscapeDataString(iata.ToUpperInvariant())}.png";
        }

        string? code = !string.IsNullOrWhiteSpace(icao) ? icao.Trim().ToUpperInvariant()
                     : callsign.Length >= 3 ? callsign[..3].ToUpperInvariant()
                     : null;

        return code is { Length: 3 }
            ? $"https://pics.avs.io/200/200/{Uri.EscapeDataString(code)}.png"
            : null;
    }
}
