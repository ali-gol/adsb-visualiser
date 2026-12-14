using System.Text.Json.Serialization;
using ModernRadar.Core.Entities;
using ModernRadar.Core.Models;

namespace ModernRadar.Host.Serialization;

[JsonSerializable(typeof(Aircraft))]
[JsonSerializable(typeof(IEnumerable<Aircraft>))]
[JsonSerializable(typeof(List<Aircraft>))]
[JsonSerializable(typeof(AircraftDetailsDto))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(IReadOnlyList<string>))]
public partial class RadarJsonContext : JsonSerializerContext
{
}
