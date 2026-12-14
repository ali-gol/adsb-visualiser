using System.Net;
using System.Text;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ModernRadar.Infrastructure.ExternalServices;
using Xunit;

namespace ModernRadar.Tests;

public class OnlineEnrichmentTests
{
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
        public List<string> RequestedUrls { get; } = [];

        public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestedUrls.Add(request.RequestUri!.ToString());
            return Task.FromResult(_handler(request));
        }
    }

    [Fact]
    public async Task PlanespottersImageProvider_QueriesHexFirstAndFallsBackToRegAndThumbnail()
    {
        var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.EndsWith("/hex/4B8429"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"photos":[]}""", Encoding.UTF8, "application/json")
                };
            }
            if (url.EndsWith("/reg/TC-AAI"))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"photos":[{"thumbnail":{"src":"https://t.plnspttrs.net/thumb.jpg"}},{"thumbnail_large":{"src":"https://t.plnspttrs.net/large.jpg"}}]}""",
                        Encoding.UTF8,
                        "application/json")
                };
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var httpClient = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new PlanespottersImageProvider(httpClient, cache, NullLogger<PlanespottersImageProvider>.Instance);

        // Pass dirty single-quoted registration to verify sanitization too
        var urls = await provider.GetImagesAsync("4b8429", "'TC-AAI'");

        Assert.Equal(2, urls.Count);
        Assert.Equal("https://t.plnspttrs.net/thumb.jpg", urls[0]);
        Assert.Equal("https://t.plnspttrs.net/large.jpg", urls[1]);
        Assert.Equal(2, handler.RequestedUrls.Count);
        Assert.EndsWith("/hex/4B8429", handler.RequestedUrls[0]);
        Assert.EndsWith("/reg/TC-AAI", handler.RequestedUrls[1]);

        // Second call hits cache with zero extra HTTP requests
        var cached = await provider.GetImagesAsync("4B8429", "TC-AAI");
        Assert.Equal(2, cached.Count);
        Assert.Equal(2, handler.RequestedUrls.Count);
    }

    [Fact]
    public async Task PlanespottersImageProvider_CachesRateLimit429ToPreventHammering()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        using var httpClient = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new PlanespottersImageProvider(httpClient, cache, NullLogger<PlanespottersImageProvider>.Instance);

        var first = await provider.GetImagesAsync("3C6444", "D-AIDD");
        var second = await provider.GetImagesAsync("3C6444", "D-AIDD");

        Assert.Empty(first);
        Assert.Empty(second);
        Assert.Single(handler.RequestedUrls); // Did NOT fall back to /reg or repeat after 429
    }

    [Fact]
    public async Task AdsbDbClient_ParsesCallsignRouteAndRespectsEnableOnlineFallbackFlag()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {
                  "response": {
                    "flightroute": {
                      "callsign": "THY4XK",
                      "airline": { "name": "Turkish Airlines", "icao": "THY", "iata": "TK" },
                      "origin": { "name": "Istanbul Airport", "municipality": "Istanbul", "iata_code": "IST", "icao_code": "LTFM" },
                      "destination": { "name": "Adnan Menderes", "municipality": "Izmir", "iata_code": "ADB", "icao_code": "LTBJ" }
                    }
                  }
                }
                """, Encoding.UTF8, "application/json")
        });

        using var httpClient = new HttpClient(handler);
        using var cache = new MemoryCache(new MemoryCacheOptions());

        // Disabled mode -> zero network calls
        var disabledConfig = new TestConfiguration(new Dictionary<string, string?>
        {
            ["Enrichment:EnableOnlineFallback"] = "false"
        });
        var disabledClient = new AdsbDbClient(httpClient, disabledConfig, cache, NullLogger<AdsbDbClient>.Instance);
        Assert.Null(await disabledClient.GetRouteAsync("THY4XK"));
        Assert.Empty(handler.RequestedUrls);

        // Enabled mode -> parses route
        var enabledConfig = new TestConfiguration(new Dictionary<string, string?>
        {
            ["Enrichment:EnableOnlineFallback"] = "true"
        });
        var enabledClient = new AdsbDbClient(httpClient, enabledConfig, cache, NullLogger<AdsbDbClient>.Instance);
        var route = await enabledClient.GetRouteAsync("THY4XK");

        Assert.NotNull(route);
        Assert.Equal("IST", route.OriginIata);
        Assert.Equal("ADB", route.DestinationIata);
        Assert.Equal("Istanbul", route.OriginCity);
        Assert.Equal("Izmir", route.DestinationCity);
        Assert.Equal("Turkish Airlines", route.AirlineName);
        Assert.Equal("https://pics.avs.io/200/200/TK.png", route.AirlineLogo);
    }

    private sealed class CountingAdsbDbClient : IAdsbDbClient
    {
        public bool IsEnabled => true;
        public int AircraftCallCount { get; private set; }

        public Task<AdsbDbAircraftInfo?> GetAircraftAsync(string hex, CancellationToken cancellationToken = default)
        {
            AircraftCallCount++;
            return Task.FromResult<AdsbDbAircraftInfo?>(new AdsbDbAircraftInfo(
                Registration: "D-AIBD",
                IcaoTypeCode: "A319",
                Model: "Airbus A319 112",
                ManufacturerName: "Airbus",
                Owner: "Lufthansa",
                CountryName: "Germany",
                CountryIsoCode: "de"));
        }

        public Task<ModernRadar.Core.Interfaces.FlightRouteDto?> GetRouteAsync(string callsign, CancellationToken cancellationToken = default)
            => Task.FromResult<ModernRadar.Core.Interfaces.FlightRouteDto?>(null);
    }

    [Fact]
    public async Task BaseStationSqbProvider_OnlyCallsOnlineFallbackWhenAllowed()
    {
        // Locate committed SQLite DBs
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? hostDir = null;
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ModernRadar.Host", "BaseStation.sqb")))
            {
                hostDir = Path.Combine(dir.FullName, "ModernRadar.Host");
                break;
            }
            dir = dir.Parent;
        }
        Assert.NotNull(hostDir);

        var config = new TestConfiguration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:BaseStationDb"] = $"Data Source={Path.Combine(hostDir!, "BaseStation.sqb")};Mode=ReadOnly",
            ["ConnectionStrings:StandingDataDb"] = $"Data Source={Path.Combine(hostDir!, "StandingData.sqb")};Mode=ReadOnly"
        });

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var stubOnline = new CountingAdsbDbClient();
        var provider = new BaseStationSqbProvider(config, cache, NullLogger<BaseStationSqbProvider>.Instance, stubOnline);

        // Background discovery (allowOnlineFallback: false) must NOT call ADSBDB even for missing hex 3C6444
        var bgAc = new ModernRadar.Core.Entities.Aircraft { Hex = "3C6444" };
        await provider.EnrichAircraftAsync(bgAc, allowOnlineFallback: false);
        Assert.Equal(0, stubOnline.AircraftCallCount);
        Assert.Equal("Germany", bgAc.RegistrationCountry);
        Assert.Null(bgAc.Registration);

        // On-click inspection (allowOnlineFallback: true) DOES call ADSBDB and fills missing fields
        var clickedAc = new ModernRadar.Core.Entities.Aircraft { Hex = "3C6444" };
        await provider.EnrichAircraftAsync(clickedAc, allowOnlineFallback: true);
        Assert.Equal(1, stubOnline.AircraftCallCount);
        Assert.Equal("D-AIBD", clickedAc.Registration);
        Assert.Equal("Airbus A319 112", clickedAc.Model);
    }
}
