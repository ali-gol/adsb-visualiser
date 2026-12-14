using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using ModernRadar.Core.Interfaces;

namespace ModernRadar.Infrastructure.ExternalServices;

/// <summary>
/// Fetches aircraft photos online from the free, no-API-key Planespotters.net public API.
/// Queries by 24-bit ICAO Mode-S hex first (works even without BaseStation.sqb registration),
/// then falls back to sanitized registration lookup. Caches both positive and negative results.
/// </summary>
public class PlanespottersImageProvider : IAircraftImageProvider
{
    private const string BaseUrl = "https://api.planespotters.net/pub/photos";
    private readonly HttpClient _httpClient;
    private readonly IMemoryCache _cache;
    private readonly ILogger<PlanespottersImageProvider> _logger;

    public PlanespottersImageProvider(
        HttpClient httpClient,
        IMemoryCache cache,
        ILogger<PlanespottersImageProvider> logger)
    {
        _httpClient = httpClient;
        _cache = cache;
        _logger = logger;
    }

    public async Task<IReadOnlyList<string>> GetImagesAsync(
        string hex,
        string? registration,
        CancellationToken cancellationToken = default)
    {
        string? cleanHex = SqliteConnectionHelper.SanitizeDbField(hex)?.ToUpperInvariant();
        string? cleanReg = SqliteConnectionHelper.SanitizeDbField(registration)?.ToUpperInvariant();

        if (string.IsNullOrEmpty(cleanHex) && string.IsNullOrEmpty(cleanReg))
        {
            return Array.Empty<string>();
        }

        string cacheKey = !string.IsNullOrEmpty(cleanHex)
            ? $"ps_images_hex_{cleanHex}"
            : $"ps_images_reg_{cleanReg}";

        if (_cache.TryGetValue(cacheKey, out IReadOnlyList<string>? cached) && cached != null)
        {
            return cached;
        }

        bool encounteredTransientError = false;
        var urls = new List<string>();

        // 1. Primary lookup by ICAO 24-bit Hex (most reliable, works without BaseStation.sqb entry)
        if (!string.IsNullOrEmpty(cleanHex))
        {
            var (hexUrls, hexError) = await FetchEndpointAsync($"{BaseUrl}/hex/{Uri.EscapeDataString(cleanHex)}", cancellationToken);
            urls.AddRange(hexUrls);
            encounteredTransientError |= hexError;
        }

        // 2. Fallback lookup by sanitized Registration if hex returned no photos (and we weren't rate-limited/offline)
        if (urls.Count == 0 && !encounteredTransientError && !string.IsNullOrEmpty(cleanReg))
        {
            var (regUrls, regError) = await FetchEndpointAsync($"{BaseUrl}/reg/{Uri.EscapeDataString(cleanReg)}", cancellationToken);
            urls.AddRange(regUrls);
            encounteredTransientError |= regError;
        }

        IReadOnlyList<string> result = urls.Count > 0 ? urls : Array.Empty<string>();

        TimeSpan ttl = result.Count > 0
            ? TimeSpan.FromHours(6)
            : encounteredTransientError
                ? TimeSpan.FromMinutes(2)
                : TimeSpan.FromMinutes(15);

        _cache.Set(cacheKey, result, ttl);
        return result;
    }

    private async Task<(List<string> Urls, bool TransientError)> FetchEndpointAsync(string url, CancellationToken cancellationToken)
    {
        var urls = new List<string>();

        try
        {
            using var response = await _httpClient.GetAsync(url, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return (urls, false);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                _logger.LogWarning("Planespotters API rate limit (429) hit for {Url}", url);
                return (urls, true);
            }

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogDebug("Planespotters returned HTTP {Status} for {Url}", response.StatusCode, url);
                return (urls, true);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (doc.RootElement.TryGetProperty("photos", out var photos) && photos.ValueKind == JsonValueKind.Array)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                foreach (var photo in photos.EnumerateArray())
                {
                    string? src = ExtractPhotoSrc(photo);
                    if (!string.IsNullOrWhiteSpace(src) && seen.Add(src))
                    {
                        urls.Add(src);
                    }
                }
            }

            return (urls, false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Timeouts, DNS failures, offline networks, malformed JSON -> degrade gracefully without crashing caller.
            _logger.LogDebug(ex, "Planespotters photo fetch failed for {Url}", url);
            return (urls, true);
        }
    }

    private static string? ExtractPhotoSrc(JsonElement photo)
    {
        if (photo.TryGetProperty("thumbnail_large", out var large)
            && large.ValueKind == JsonValueKind.Object
            && large.TryGetProperty("src", out var largeSrc)
            && largeSrc.ValueKind == JsonValueKind.String)
        {
            string? value = largeSrc.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        if (photo.TryGetProperty("thumbnail", out var thumb)
            && thumb.ValueKind == JsonValueKind.Object
            && thumb.TryGetProperty("src", out var thumbSrc)
            && thumbSrc.ValueKind == JsonValueKind.String)
        {
            string? value = thumbSrc.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(value)) return value;
        }

        return null;
    }
}
