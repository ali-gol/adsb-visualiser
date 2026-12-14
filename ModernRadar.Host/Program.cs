using ModernRadar.Core.Interfaces;
using ModernRadar.Host.Hubs;
using ModernRadar.Host.Serialization;
using ModernRadar.Host.Workers;
using ModernRadar.Infrastructure.ExternalServices;
using ModernRadar.Infrastructure.Networking;
using ModernRadar.Infrastructure.Parsers;
using ModernRadar.Infrastructure.Tracking;

string contentRoot = File.Exists(Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json"))
    ? Directory.GetCurrentDirectory()
    : File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json"))
        ? AppContext.BaseDirectory
        : Directory.GetCurrentDirectory();

string webRoot = Directory.Exists(Path.Combine(contentRoot, "wwwroot"))
    ? Path.Combine(contentRoot, "wwwroot")
    : Directory.Exists(Path.Combine(AppContext.BaseDirectory, "wwwroot"))
        ? Path.Combine(AppContext.BaseDirectory, "wwwroot")
        : Path.Combine(Directory.GetCurrentDirectory(), "ModernRadar.Host", "wwwroot");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    ContentRootPath = contentRoot,
    WebRootPath = webRoot
});

builder.Logging.ClearProviders();
builder.Logging.AddConsole();

string[] allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()
    ?? ["http://localhost:4200", "http://localhost:5000", "http://127.0.0.1:4200", "http://127.0.0.1:5000"];

builder.Services.AddCors(options =>
{
    options.AddPolicy("RadarCors", policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyMethod()
                  .AllowAnyHeader()
                  .AllowCredentials();
        }
    });
});

builder.Services.AddSignalR()
    .AddJsonProtocol(options =>
    {
        options.PayloadSerializerOptions.TypeInfoResolverChain.Insert(0, RadarJsonContext.Default);
    });

builder.Services.AddMemoryCache();

int onlineTimeoutSeconds = Math.Clamp(builder.Configuration.GetValue("Enrichment:OnlineTimeoutSeconds", 4), 1, 30);
TimeSpan onlineTimeout = TimeSpan.FromSeconds(onlineTimeoutSeconds);

builder.Services.AddHttpClient<IAdsbDbClient, AdsbDbClient>(client =>
{
    client.Timeout = onlineTimeout;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ModernRadar/1.1 (+https://github.com/ali-gol/adsb-visualiser)");
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(10)
})
.SetHandlerLifetime(Timeout.InfiniteTimeSpan);

builder.Services.AddHttpClient<IAircraftImageProvider, PlanespottersImageProvider>(client =>
{
    client.Timeout = onlineTimeout;
    client.DefaultRequestHeaders.UserAgent.ParseAdd("ModernRadar/1.1 (+https://github.com/ali-gol/adsb-visualiser)");
})
.ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    PooledConnectionLifetime = TimeSpan.FromMinutes(10)
})
.SetHandlerLifetime(Timeout.InfiniteTimeSpan);

builder.Services.AddSingleton<IExternalAircraftDataProvider, BaseStationSqbProvider>();
builder.Services.AddSingleton<IFlightRouteProvider, StandingDataSqbRouteProvider>();

builder.Services.AddSingleton<IRadarTcpClient, Dump1090TcpClient>();
builder.Services.AddSingleton<IMessageParser, BaseStationParser>();
builder.Services.AddSingleton<IAircraftTracker, InMemoryTracker>();

builder.Services.AddHostedService<RadarWorker>();

var port = builder.Configuration.GetValue<int>("port", 5000);
builder.WebHost.UseUrls($"http://*:{port}");

var app = builder.Build();

app.UseCors("RadarCors");

// Serve Angular statically
app.UseDefaultFiles();
app.UseStaticFiles();

app.MapHub<RadarHub>("/radarhub");

// Fallback for Angular routing
app.MapFallbackToFile("index.html");

app.Run();
