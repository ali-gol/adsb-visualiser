namespace ModernRadar.Core.Interfaces;

public interface IAircraftImageProvider
{
    Task<IReadOnlyList<string>> GetImagesAsync(string hex, string? registration, CancellationToken cancellationToken = default);
}
