using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ModernRadar.Simulator;

class Program
{
    private const double MockMinLat = 36.8;
    private const double MockMaxLat = 40.6;
    private const double MockMinLon = 24.8;
    private const double MockMaxLon = 29.6;

    static async Task Main(string[] args)
    {
        var config = SimulatorConfig.Load(args);

        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };

        var clients = new ConcurrentDictionary<int, ConnectedTcpClient>();
        int nextClientId = 0;

        var listener = new TcpListener(IPAddress.Loopback, config.TcpPort);
        listener.Start();

        if (config.IsLiveMode)
        {
            await RunLiveBridgeModeAsync(config, listener, clients, () => Interlocked.Increment(ref nextClientId), cts.Token);
        }
        else
        {
            await RunMockModeAsync(config, listener, clients, () => Interlocked.Increment(ref nextClientId), cts.Token);
        }

        listener.Stop();
        foreach (var client in clients.Values)
        {
            client.Dispose();
        }
    }

    private static async Task RunLiveBridgeModeAsync(
        SimulatorConfig config,
        TcpListener listener,
        ConcurrentDictionary<int, ConnectedTcpClient> clients,
        Func<int> nextId,
        CancellationToken cancellationToken)
    {
        string zonesDesc = string.Join(", ", config.Zones.Select(z => $"{z.Name} ({z.Lat:F1},{z.Lon:F1} {z.RadiusNm}NM)"));
        Console.WriteLine($"Starting ModernRadar Live ADS-B Bridge on 127.0.0.1:{config.TcpPort}...");
        Console.WriteLine($"Provider: {config.PrimaryProvider} (Fallback: {config.EnableFallbackProvider}) | Interval: {config.PollIntervalSeconds}s | Bounds filter: {config.FilterToBounds}");
        Console.WriteLine($"Zones: {zonesDesc}");

        using var bridge = new AdsbLiveBridge(config);

        Task acceptTask = AcceptClientsLoopAsync(listener, clients, nextId, async client =>
        {
            var snapshot = bridge.GetSnapshot();
            if (snapshot.Count > 0)
            {
                var lines = AdsbLiveBridge.BuildSbsLines(snapshot);
                await client.WriteLinesAsync(lines, cancellationToken);
            }
        }, cancellationToken);

        Task pollTask = bridge.RunPollingLoopAsync(
            lines => BroadcastToAllClientsAsync(clients, lines, cancellationToken),
            cancellationToken);

        await Task.WhenAll(acceptTask, pollTask);
    }

    private static async Task RunMockModeAsync(
        SimulatorConfig config,
        TcpListener listener,
        ConcurrentDictionary<int, ConnectedTcpClient> clients,
        Func<int> nextId,
        CancellationToken cancellationToken)
    {
        Console.WriteLine($"Starting ModernRadar Mock Dump1090 Simulator (Izmir / Aegean Airspace) on 127.0.0.1:{config.TcpPort}...");
        var aircraft = CreateIzmirMockFlights();
        var stateLock = new object();
        Console.WriteLine($"Streaming {aircraft.Count} simulated flights around Izmir (ADB / LTBJ). Waiting for connections...");

        Task acceptTask = AcceptClientsLoopAsync(listener, clients, nextId, _ => Task.CompletedTask, cancellationToken);

        Task physicsTask = Task.Run(async () =>
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                List<LiveAircraftFrame> frames;
                var now = DateTime.UtcNow;

                lock (stateLock)
                {
                    frames = new List<LiveAircraftFrame>(aircraft.Count);
                    foreach (var ac in aircraft)
                    {
                        ac.AdvanceOneSecond(MockMinLat, MockMaxLat, MockMinLon, MockMaxLon);
                        frames.Add(ac.ToFrame(now));
                    }
                }

                if (!clients.IsEmpty)
                {
                    var lines = AdsbLiveBridge.BuildSbsLines(frames);
                    await BroadcastToAllClientsAsync(clients, lines, cancellationToken);
                }

                try
                {
                    await Task.Delay(1000, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, cancellationToken);

        await Task.WhenAll(acceptTask, physicsTask);
    }

    private static async Task AcceptClientsLoopAsync(
        TcpListener listener,
        ConcurrentDictionary<int, ConnectedTcpClient> clients,
        Func<int> nextId,
        Func<ConnectedTcpClient, Task> onConnectedAsync,
        CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                TcpClient rawClient = await listener.AcceptTcpClientAsync(cancellationToken);
                int id = nextId();
                var wrapped = new ConnectedTcpClient(id, rawClient);
                clients[id] = wrapped;
                Console.WriteLine($"Client #{id} connected: {rawClient.Client.RemoteEndPoint}");

                _ = Task.Run(async () =>
                {
                    try
                    {
                        await onConnectedAsync(wrapped);
                    }
                    catch
                    {
                        if (clients.TryRemove(id, out var removed))
                        {
                            removed.Dispose();
                        }
                    }
                }, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Clean shutdown
        }
    }

    private static async Task BroadcastToAllClientsAsync(
        ConcurrentDictionary<int, ConnectedTcpClient> clients,
        IReadOnlyList<string> lines,
        CancellationToken cancellationToken)
    {
        foreach (var kvp in clients)
        {
            bool ok = await kvp.Value.WriteLinesAsync(lines, cancellationToken);
            if (!ok && clients.TryRemove(kvp.Key, out var removed))
            {
                Console.WriteLine($"Client #{kvp.Key} disconnected.");
                removed.Dispose();
            }
        }
    }

    private static List<SimulatedAircraft> CreateIzmirMockFlights()
    {
        return
        [
            new("4BA8CC", "THY1547", 38.4400, 27.1400, 11200, 36000, 315.4, 325.2, 1850),
            new("4B8429", "PGT2816", 38.7200, 27.3800, 19400, 34000, 365.8, 12.5, 1200),
            new("4BC841", "PGT309", 38.7800, 26.7500, 27800, 36000, 435.2, 315.0, 900),
            new("4BCC2A", "SXS2E", 38.0500, 27.5500, 22500, 35000, 405.6, 142.4, 1100),
            new("4BA8C3", "TKJ3GE", 39.2500, 27.8200, 31000, 31000, 448.1, 20.3, 0),
            new("4690E2", "AEE996", 38.2800, 26.3500, 9800, 3000, 275.5, 82.0, -1400),
            new("4080AD", "EZY8571", 38.6800, 26.1800, 16500, 4000, 340.3, 118.6, -1600),
            new("4D2007", "WMT5KU", 39.1500, 26.6500, 26400, 36000, 425.0, 350.4, 1400),
            new("4BB0E1", "THY001", 39.7000, 27.1000, 38000, 38000, 492.7, 295.1, 0),
            new("3C6444", "DLH1781", 39.0200, 26.2500, 34000, 34000, 455.9, 308.0, 0)
        ];
    }
}

sealed class ConnectedTcpClient : IDisposable
{
    private readonly TcpClient _client;
    private readonly StreamWriter _writer;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public int Id { get; }

    public ConnectedTcpClient(int id, TcpClient client)
    {
        Id = id;
        _client = client;
        _writer = new StreamWriter(client.GetStream(), new UTF8Encoding(false))
        {
            AutoFlush = false,
            NewLine = "\r\n"
        };
    }

    public async Task<bool> WriteLinesAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        if (!_client.Connected) return false;

        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            foreach (string line in lines)
            {
                await _writer.WriteLineAsync(line.AsMemory(), cancellationToken);
            }
            await _writer.FlushAsync(cancellationToken);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public void Dispose()
    {
        _writeLock.Dispose();
        _writer.Dispose();
        _client.Dispose();
    }
}

sealed class SimulatedAircraft
{
    private readonly double _startLat;
    private readonly double _startLon;
    private readonly double _startAlt;
    private readonly double _targetAlt;
    private readonly int _initialVerticalSpeed;

    public string Hex { get; }
    public string Callsign { get; }
    public double Latitude { get; private set; }
    public double Longitude { get; private set; }
    public double Altitude { get; private set; }
    public double SpeedKts { get; }
    public double TrackDeg { get; }
    public int VerticalSpeedFpm { get; private set; }

    public SimulatedAircraft(
        string hex,
        string callsign,
        double startLat,
        double startLon,
        double startAlt,
        double targetAlt,
        double speedKts,
        double trackDeg,
        int verticalSpeedFpm)
    {
        Hex = hex;
        Callsign = callsign;
        _startLat = startLat;
        _startLon = startLon;
        _startAlt = startAlt;
        _targetAlt = targetAlt;
        SpeedKts = speedKts;
        TrackDeg = trackDeg;
        _initialVerticalSpeed = verticalSpeedFpm;
        Reset();
    }

    public void AdvanceOneSecond(double minLat, double maxLat, double minLon, double maxLon)
    {
        const double kmPerKnotPerSecond = 1.852 / 3600.0;
        const double speedScale = 1.5;
        double distanceKm = SpeedKts * kmPerKnotPerSecond * speedScale;

        double headingRad = TrackDeg * Math.PI / 180.0;
        double dLat = (distanceKm * Math.Cos(headingRad)) / 111.32;
        double cosLat = Math.Max(0.1, Math.Cos(Latitude * Math.PI / 180.0));
        double dLon = (distanceKm * Math.Sin(headingRad)) / (111.32 * cosLat);

        Latitude += dLat;
        Longitude += dLon;

        if (VerticalSpeedFpm != 0)
        {
            double nextAlt = Altitude + (VerticalSpeedFpm / 60.0);
            if ((VerticalSpeedFpm > 0 && nextAlt >= _targetAlt) || (VerticalSpeedFpm < 0 && nextAlt <= _targetAlt))
            {
                Altitude = _targetAlt;
                VerticalSpeedFpm = 0;
            }
            else
            {
                Altitude = nextAlt;
            }
        }

        if (Latitude < minLat || Latitude > maxLat || Longitude < minLon || Longitude > maxLon)
        {
            Reset();
        }
    }

    public LiveAircraftFrame ToFrame(DateTime nowUtc) => new(
        Hex: Hex,
        Callsign: Callsign,
        Latitude: Latitude,
        Longitude: Longitude,
        Altitude: (int)Math.Round(Altitude),
        SpeedKts: SpeedKts,
        TrackDeg: TrackDeg,
        VerticalSpeedFpm: VerticalSpeedFpm,
        Squawk: null,
        IsOnGround: false,
        LastSeenUtc: nowUtc);

    private void Reset()
    {
        Latitude = _startLat;
        Longitude = _startLon;
        Altitude = _startAlt;
        VerticalSpeedFpm = _initialVerticalSpeed;
    }
}
