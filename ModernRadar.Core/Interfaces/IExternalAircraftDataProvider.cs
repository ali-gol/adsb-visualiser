using ModernRadar.Core.Entities;

namespace ModernRadar.Core.Interfaces;

public interface IExternalAircraftDataProvider
{
    Task EnrichAircraftAsync(Aircraft aircraft, bool allowOnlineFallback = false, CancellationToken cancellationToken = default);
}
