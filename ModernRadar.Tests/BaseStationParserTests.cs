using ModernRadar.Infrastructure.Parsers;
using Xunit;

namespace ModernRadar.Tests;

public class BaseStationParserTests
{
    private readonly BaseStationParser _parser = new();

    [Fact]
    public void TryParse_ParsesMsg4WithDecimalSpeedAndTrackAndNegativeVerticalRate()
    {
        const string line = "MSG,4,1,1,4ba8cc,1,2026/12/14,01:20:30.123,2026/12/14,01:20:30.123,,,452.6,184.4,,,-1400,,,,,";

        bool ok = _parser.TryParse(line, out var msg);

        Assert.True(ok);
        Assert.NotNull(msg);
        Assert.Equal("4BA8CC", msg.Hex);
        Assert.Equal(453, msg.GroundSpeed);
        Assert.Equal(184, msg.Track);
        Assert.Equal(-1400, msg.VerticalRate);
    }

    [Fact]
    public void TryParse_ParsesMsg1AndMsg3Correctly()
    {
        const string msg1 = "MSG,1,1,1,4B8429,1,2026/12/14,01:20:30.123,2026/12/14,01:20:30.123,  pgt2816  ,,,,,,,,,,,";
        const string msg3 = "MSG,3,1,1,4B8429,1,2026/12/14,01:20:30.123,2026/12/14,01:20:30.123,,19400,,,38.7200,27.3800,,,0,0,0,0";

        Assert.True(_parser.TryParse(msg1, out var parsed1));
        Assert.Equal("PGT2816", parsed1!.Callsign);

        Assert.True(_parser.TryParse(msg3, out var parsed3));
        Assert.Equal(19400, parsed3!.Altitude);
        Assert.Equal(38.72, parsed3.Latitude);
        Assert.Equal(27.38, parsed3.Longitude);
        Assert.False(parsed3.IsOnGround);
    }

    [Fact]
    public void TryParse_RejectsNonMsgAndEmptyHex()
    {
        Assert.False(_parser.TryParse("STA,1,1,1,4B8429,1,2026/12/14,01:20:30.123", out _));
        Assert.False(_parser.TryParse("MSG,3,1,1,,1,2026/12/14,01:20:30.123", out _));
        Assert.False(_parser.TryParse("", out _));
    }

    [Fact]
    public void TryParse_RejectsOutOfRangeCoordinatesWithoutDroppingValidFields()
    {
        const string line = "MSG,3,1,1,4B8429,1,2026/12/14,01:20:30.123,2026/12/14,01:20:30.123,,15000,,,99.9,250.0,,,0,0,0,0";

        Assert.True(_parser.TryParse(line, out var parsed));
        Assert.Equal(15000, parsed!.Altitude);
        Assert.Null(parsed.Latitude);
        Assert.Null(parsed.Longitude);
    }
}
