using System.Globalization;
using ModernRadar.Core.Interfaces;
using ModernRadar.Core.Models;

namespace ModernRadar.Infrastructure.Parsers;

public class BaseStationParser : IMessageParser
{
    public bool TryParse(string rawData, out BaseStationMessage? message)
    {
        message = null;
        if (string.IsNullOrWhiteSpace(rawData)) return false;

        ReadOnlySpan<char> span = rawData.AsSpan();

        // Expected SBS-1 format:
        // MSG,3,111,11111,4CA606,111111,2024/02/09,10:20:30.123,2024/02/09,10:20:30.123,,10000,,,50.1234,-1.2345,,,,,,0
        string messageType = ReadNext(ref span).Trim();
        if (!string.Equals(messageType, "MSG", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string transmissionType = ReadNext(ref span).Trim();
        string sessionId = ReadNext(ref span).Trim();
        string aircraftId = ReadNext(ref span).Trim();
        string hex = ReadNext(ref span).Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(hex))
        {
            return false;
        }

        string flightId = ReadNext(ref span).Trim();
        string dateGenStr = ReadNext(ref span).Trim();
        string timeGenStr = ReadNext(ref span).Trim();
        string dateLogStr = ReadNext(ref span).Trim();
        string timeLogStr = ReadNext(ref span).Trim();
        string callsign = ReadNext(ref span).Trim();
        string altitudeStr = ReadNext(ref span).Trim();
        string groundSpeedStr = ReadNext(ref span).Trim();
        string trackStr = ReadNext(ref span).Trim();
        string latStr = ReadNext(ref span).Trim();
        string lonStr = ReadNext(ref span).Trim();
        string verticalRateStr = ReadNext(ref span).Trim();
        string squawk = ReadNext(ref span).Trim();
        string alertStr = ReadNext(ref span).Trim();
        string emergencyStr = ReadNext(ref span).Trim();
        string spiStr = ReadNext(ref span).Trim();
        string isOnGroundStr = ReadNext(ref span).Trim();

        DateTime.TryParse(dateGenStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateGen);
        TimeSpan.TryParse(timeGenStr, CultureInfo.InvariantCulture, out TimeSpan timeGen);
        DateTime.TryParse(dateLogStr, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dateLog);
        TimeSpan.TryParse(timeLogStr, CultureInfo.InvariantCulture, out TimeSpan timeLog);

        // Real dump1090-fa / readsb feeds often emit decimal ground speed, track, or altitude (e.g., 452.3, 184.5).
        int? altitude = TryParseRoundedInt(altitudeStr);
        int? groundSpeed = TryParseRoundedInt(groundSpeedStr);
        int? track = TryParseTrack(trackStr);
        double? lat = TryParseDoubleInRange(latStr, -90.0, 90.0);
        double? lon = TryParseDoubleInRange(lonStr, -180.0, 180.0);
        int? verticalRate = TryParseRoundedInt(verticalRateStr);

        bool? alert = TryParseFlag(alertStr);
        bool? emergency = TryParseFlag(emergencyStr);
        bool? spi = TryParseFlag(spiStr);
        bool? isOnGround = TryParseFlag(isOnGroundStr);

        message = new BaseStationMessage(
            messageType.ToUpperInvariant(),
            transmissionType,
            sessionId,
            aircraftId,
            hex,
            flightId,
            dateGen,
            timeGen,
            dateLog,
            timeLog,
            string.IsNullOrEmpty(callsign) ? null : callsign.ToUpperInvariant(),
            altitude,
            groundSpeed,
            track,
            lat,
            lon,
            verticalRate,
            string.IsNullOrEmpty(squawk) ? null : squawk,
            alert,
            emergency,
            spi,
            isOnGround
        );

        return true;
    }

    private static int? TryParseRoundedInt(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int intVal))
        {
            return intVal;
        }
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double doubleVal)
            && !double.IsNaN(doubleVal)
            && !double.IsInfinity(doubleVal))
        {
            return (int)Math.Round(doubleVal, MidpointRounding.AwayFromZero);
        }
        return null;
    }

    private static int? TryParseTrack(string value)
    {
        int? parsed = TryParseRoundedInt(value);
        if (!parsed.HasValue) return null;
        int normalized = parsed.Value % 360;
        return normalized < 0 ? normalized + 360 : normalized;
    }

    private static double? TryParseDoubleInRange(string value, double min, double max)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double result)
            && !double.IsNaN(result)
            && result >= min
            && result <= max)
        {
            return result;
        }
        return null;
    }

    private static bool? TryParseFlag(string value)
    {
        if (string.IsNullOrEmpty(value)) return null;
        if (value == "1" || value.Equals("true", StringComparison.OrdinalIgnoreCase)) return true;
        if (value == "0" || value.Equals("false", StringComparison.OrdinalIgnoreCase)) return false;
        return null;
    }

    private static string ReadNext(ref ReadOnlySpan<char> span)
    {
        int commaIndex = span.IndexOf(',');
        if (commaIndex == -1)
        {
            string result = span.ToString();
            span = ReadOnlySpan<char>.Empty;
            return result;
        }

        string token = span.Slice(0, commaIndex).ToString();
        span = span.Slice(commaIndex + 1);
        return token;
    }
}
