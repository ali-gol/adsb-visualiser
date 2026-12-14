using Microsoft.AspNetCore.SignalR;
using ModernRadar.Core.Entities;
using ModernRadar.Core.Interfaces;
using ModernRadar.Core.Models;
using ModernRadar.Host.Hubs;

namespace ModernRadar.Host.Workers;

public class RadarWorker : BackgroundService
{
    private readonly ILogger<RadarWorker> _logger;
    private readonly IRadarTcpClient _tcpClient;
    private readonly IMessageParser _parser;
    private readonly IAircraftTracker _tracker;
    private readonly IExternalAircraftDataProvider _dataProvider;
    private readonly IHubContext<RadarHub> _hubContext;
    private readonly TimeSpan _staleTimeout;
    private CancellationToken _stoppingToken;

    public RadarWorker(
        ILogger<RadarWorker> logger,
        IRadarTcpClient tcpClient,
        IMessageParser parser,
        IAircraftTracker tracker,
        IExternalAircraftDataProvider dataProvider,
        IConfiguration configuration,
        IHubContext<RadarHub> hubContext)
    {
        _logger = logger;
        _tcpClient = tcpClient;
        _parser = parser;
        _tracker = tracker;
        _dataProvider = dataProvider;
        _hubContext = hubContext;

        int timeoutSeconds = int.TryParse(configuration["Dump1090:StaleTimeoutSeconds"], out var t) ? t : 60;
        _staleTimeout = TimeSpan.FromSeconds(Math.Max(5, timeoutSeconds));

        _tcpClient.OnMessageReceived += HandleMessage;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stoppingToken = stoppingToken;
        _logger.LogInformation("RadarWorker started. Connecting to stream...");

        Task cleanupTask = CleanupLoopAsync(stoppingToken);
        Task tcpTask = _tcpClient.ConnectAndReadAsync(stoppingToken);

        await Task.WhenAll(tcpTask, cleanupTask);
    }

    private void HandleMessage(string rawMessage)
    {
        if (!_parser.TryParse(rawMessage, out BaseStationMessage? message) || message == null)
        {
            return;
        }

        if (!_tracker.ProcessMessage(message, out Aircraft? snapshot, out bool isNew))
        {
            return;
        }

        if (!isNew)
        {
            return;
        }

        _logger.LogInformation("New Aircraft Spotted: {Hex}", snapshot.Hex);
        _ = EnrichNewAircraftAsync(snapshot, _stoppingToken);
    }

    private async Task EnrichNewAircraftAsync(Aircraft snapshot, CancellationToken cancellationToken)
    {
        try
        {
            // Background discovery uses local SQLite only (no online API bursts on startup/high traffic)
            await _dataProvider.EnrichAircraftAsync(snapshot, allowOnlineFallback: false, cancellationToken);

            _tracker.UpdateEnrichment(snapshot.Hex, tracked =>
            {
                if (!string.IsNullOrWhiteSpace(snapshot.Registration)) tracked.Registration = snapshot.Registration;
                if (!string.IsNullOrWhiteSpace(snapshot.IcaoTypeCode)) tracked.IcaoTypeCode = snapshot.IcaoTypeCode;
                if (!string.IsNullOrWhiteSpace(snapshot.Model)) tracked.Model = snapshot.Model;
                if (!string.IsNullOrWhiteSpace(snapshot.ManufacturerName)) tracked.ManufacturerName = snapshot.ManufacturerName;
                if (!string.IsNullOrWhiteSpace(snapshot.Owner)) tracked.Owner = snapshot.Owner;
                if (!string.IsNullOrWhiteSpace(snapshot.RegistrationCountry)) tracked.RegistrationCountry = snapshot.RegistrationCountry;
                if (!string.IsNullOrWhiteSpace(snapshot.CountryName)) tracked.CountryName = snapshot.CountryName;
                if (!string.IsNullOrWhiteSpace(snapshot.CountryIsoCode)) tracked.CountryIsoCode = snapshot.CountryIsoCode;
                if (!string.IsNullOrWhiteSpace(snapshot.CountryCode)) tracked.CountryCode = snapshot.CountryCode;
            });

            _logger.LogInformation(
                "Enriched {Hex} -> Reg: {Reg}, Model: {Model}, Country: {Country}",
                snapshot.Hex,
                snapshot.Registration ?? "-",
                snapshot.Model ?? "-",
                snapshot.RegistrationCountry ?? "-");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown requested
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error enriching aircraft {Hex}", snapshot.Hex);
        }
    }

    private async Task CleanupLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                _tracker.CleanupStaleAircraft(_staleTimeout);

                var activeAircraft = _tracker.GetActiveAircraft();
                await _hubContext.Clients.All.SendAsync("UpdateAircraftList", activeAircraft, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Never allow a transient serialization or SignalR failure to kill the broadcast & cleanup loop.
                _logger.LogError(ex, "Error in RadarWorker broadcast/cleanup loop.");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public override void Dispose()
    {
        _tcpClient.OnMessageReceived -= HandleMessage;
        base.Dispose();
    }
}
