using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using ModernRadar.Core.Entities;
using ModernRadar.Infrastructure.ExternalServices;
using Xunit;

namespace ModernRadar.Tests;

public class SqliteEnrichmentTests
{
    private static string FindHostDirectory()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "ModernRadar.Host", "BaseStation.sqb");
            if (File.Exists(candidate))
            {
                return Path.Combine(dir.FullName, "ModernRadar.Host");
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate ModernRadar.Host directory with .sqb databases.");
    }

    private static IConfiguration BuildRealDbConfiguration()
    {
        string hostDir = FindHostDirectory();
        return new TestConfiguration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:BaseStationDb"] = $"Data Source={Path.Combine(hostDir, "BaseStation.sqb")};Mode=ReadOnly",
            ["ConnectionStrings:StandingDataDb"] = $"Data Source={Path.Combine(hostDir, "StandingData.sqb")};Mode=ReadOnly",
            ["Enrichment:EnableOnlineFallback"] = "false"
        });
    }

    [Theory]
    [InlineData("'58-0110'", "58-0110")]
    [InlineData("'9H-WNK'", "9H-WNK")]
    [InlineData("''", null)]
    [InlineData("``", null)]
    [InlineData("  `737NG 8F2/W`  ", "737NG 8F2/W")]
    [InlineData(null, null)]
    public void SanitizeDbField_StripsQuotesAndEmptyPlaceholders(string? input, string? expected)
    {
        Assert.Equal(expected, SqliteConnectionHelper.SanitizeDbField(input));
    }

    [Theory]
    [InlineData("Turkey", "tr")]
    [InlineData("Malta", "mt")]
    [InlineData("Hungary", "hu")]
    [InlineData("Czech Republic", "cz")]
    [InlineData("Cyprus", "cy")]
    [InlineData("Greece", "gr")]
    [InlineData("NATO", "")]
    public void CountryIsoMapper_MapsAviationRegistriesAccurately(string country, string expectedIso)
    {
        Assert.Equal(expectedIso, CountryIsoMapper.ToIsoCode(country));
    }

    [Fact]
    public async Task BaseStationSqbProvider_ResolvesQuotedModeSAndCanonicalCommercialModel()
    {
        var config = BuildRealDbConfiguration();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new BaseStationSqbProvider(config, cache, NullLogger<BaseStationSqbProvider>.Instance);

        var ac = new Aircraft { Hex = "4B8429" };
        await provider.EnrichAircraftAsync(ac);

        Assert.Equal("TC-AAI", ac.Registration);
        Assert.Equal("B738", ac.IcaoTypeCode);
        Assert.Equal("Boeing 737-800", ac.Model); // Not "Boeing 737-800 BBJ2"
        Assert.Equal("Pegasus Airlines", ac.Owner);
        Assert.Equal("Turkey", ac.RegistrationCountry);
        Assert.Equal("tr", ac.CountryIsoCode);
    }

    [Fact]
    public async Task BaseStationSqbProvider_SanitizesQuotedRegistrationAndMapsMaltaFlag()
    {
        var config = BuildRealDbConfiguration();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new BaseStationSqbProvider(config, cache, NullLogger<BaseStationSqbProvider>.Instance);

        var ac = new Aircraft { Hex = "4D2007" };
        await provider.EnrichAircraftAsync(ac);

        Assert.Equal("9H-WNK", ac.Registration); // Stripped from "'9H-WNK'"
        Assert.Equal("A21N", ac.IcaoTypeCode);
        Assert.Equal("Airbus A-321neo", ac.Model);
        Assert.Equal("Malta", ac.RegistrationCountry);
        Assert.Equal("mt", ac.CountryIsoCode);
    }

    [Fact]
    public async Task StandingDataSqbRouteProvider_ResolvesExactLeadingZeroAndOperatorFallback()
    {
        var config = BuildRealDbConfiguration();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new StandingDataSqbRouteProvider(config, cache, NullLogger<StandingDataSqbRouteProvider>.Instance);

        // 1. Exact match
        var exact = await provider.GetRouteAsync("PGT2816");
        Assert.NotNull(exact);
        Assert.Equal("ADB", exact.OriginIata);
        Assert.Equal("ISL", exact.DestinationIata);
        Assert.Equal("İzmir", exact.OriginCity);
        Assert.Equal("Pegasus Airlines", exact.AirlineName);
        Assert.Equal("https://pics.avs.io/200/200/PC.png", exact.AirlineLogo);

        // 2. Leading-zero normalization (THY001 -> THY1)
        var padded = await provider.GetRouteAsync("THY001");
        Assert.NotNull(padded);
        Assert.Equal("IST", padded.OriginIata);
        Assert.Equal("JFK", padded.DestinationIata);
        Assert.Equal("Turkish Airlines", padded.AirlineName);

        // 3. Operator airline-only fallback for unlisted flight number
        var fallback = await provider.GetRouteAsync("PGT99999");
        Assert.NotNull(fallback);
        Assert.Null(fallback.OriginIata);
        Assert.Null(fallback.DestinationIata);
        Assert.Equal("Pegasus Airlines", fallback.AirlineName);
        Assert.Equal("https://pics.avs.io/200/200/PC.png", fallback.AirlineLogo);
    }

    [Fact]
    public async Task StandingDataSqbRouteProvider_DoesNotCacheSqliteExceptions()
    {
        var badConfig = new TestConfiguration(new Dictionary<string, string?>
        {
            ["ConnectionStrings:StandingDataDb"] = "Data Source=nonexistent_missing_db_12345.sqb;Mode=ReadOnly"
        });

        using var cache = new MemoryCache(new MemoryCacheOptions());
        var provider = new StandingDataSqbRouteProvider(badConfig, cache, NullLogger<StandingDataSqbRouteProvider>.Instance);

        var result = await provider.GetRouteAsync("PGT2816");
        Assert.Null(result);
        Assert.False(cache.TryGetValue("sdsqb_PGT2816", out _));
    }
}
