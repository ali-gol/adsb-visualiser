# Architecture & Data Flow

ModernRadar follows a clean **Core → Infrastructure → Host** layered architecture for the .NET 10 backend, paired with a single-process hosted Angular 21 SPA (`ModernRadar.WebUI`) compiled into `ModernRadar.Host/wwwroot`, plus `ModernRadar.Simulator`, `ModernRadar.ConsoleClient`, and `ModernRadar.Tests`.

---

## Project Dependency Graph

```mermaid
flowchart TD
    Core["ModernRadar.Core (Entities, DTOs, Interfaces)"]
    Infra["ModernRadar.Infrastructure (TCP, Parser, Tracker, SQLite, HTTP)"]
    Host["ModernRadar.Host (ASP.NET Core, SignalR Hub, Worker, wwwroot)"]
    WebUI["ModernRadar.WebUI (Angular 21 SPA)"]
    Console["ModernRadar.ConsoleClient (Spectre.Console + SignalR Client)"]
    Sim["ModernRadar.Simulator (Mock SBS-1 TCP Server :30003)"]
    Tests["ModernRadar.Tests (xUnit)"]

    Infra --> Core
    Host --> Infra
    Console --> Core
    Tests --> Core
    Tests --> Infra
    WebUI -. "ng build outputs to wwwroot" .-> Host
    Sim -. "TCP :30003 SBS-1 MSG stream" .-> Host
    Host -. "SignalR /radarhub (WebSockets)" .-> WebUI
    Host -. "SignalR /radarhub (WebSockets)" .-> Console
```

---

## End-to-End Runtime Data Flow

```mermaid
sequenceDiagram
    participant Source as dump1090 / Simulator (:30003)
    participant TCP as Dump1090TcpClient
    participant Worker as RadarWorker
    participant Parser as BaseStationParser
    participant Tracker as InMemoryTracker
    participant SQB as BaseStationSqbProvider (SQLite + ADSBDB)
    participant Hub as RadarHub (/radarhub)
    participant Route as StandingDataSqbRouteProvider (SQLite + ADSBDB)
    participant Photo as PlanespottersImageProvider (HTTPS)
    participant UI as Angular WebUI / ConsoleClient

    Source->>TCP: SBS-1 TCP lines (MSG,1 / MSG,3 / MSG,4)
    TCP->>Worker: OnMessageReceived(rawLine)
    Worker->>Parser: TryParse(rawLine) -> BaseStationMessage
    Worker->>Tracker: ProcessMessage(msg) -> snapshot, isNew (atomic TryAdd)
    opt isNew == true (supervised async, local SQLite ONLY)
        Worker-->>SQB: EnrichAircraftAsync(snapshot, allowOnlineFallback: false)
        SQB-->>Tracker: UpdateEnrichment(hex) under per-aircraft lock
    end

    loop Every 1 second (Supervised CleanupLoopAsync)
        Worker->>Tracker: CleanupStaleAircraft(StaleTimeoutSeconds)
        Worker->>Hub: Clients.All.SendAsync("UpdateAircraftList", clonedSnapshots)
        Hub-->>UI: Push Aircraft[] JSON
    end

    Note over UI,Photo: On-Demand Parallel Inspection (User clicks marker or list card)
    par Fast Metadata & Route (on-click online fallback enabled)
        UI->>Hub: Invoke("GetAircraftDetails", hex)
        Hub->>SQB: EnrichAircraftAsync(snapshot, allowOnlineFallback: true)
        opt Callsign present
            Hub->>Route: GetRouteAsync(callsign) (exact -> zero-stripped -> ADSBDB -> Operator)
        end
        Hub-->>UI: Return AircraftDetailsDto (< 5 ms on local hit)
    and Non-Blocking Online Photos
        UI->>Hub: Invoke("GetAircraftImages", hex)
        Hub->>Photo: GetImagesAsync(hex, reg) (/hex/ -> /reg/ fallback, 4s timeout)
        Hub-->>UI: Return string[] photo URLs
    end
```

---

## Dependency Injection Wiring (`ModernRadar.Host/Program.cs`)

| Service / Interface | Concrete Implementation | Lifetime | Data Source |
| :--- | :--- | :--- | :--- |
| `IRadarTcpClient` | `Dump1090TcpClient` | Singleton | TCP `Dump1090:IpAddress` : `Dump1090:Port` |
| `IMessageParser` | `BaseStationParser` | Singleton | Decimal-tolerant `ReadOnlySpan<char>` SBS-1 parser |
| `IAircraftTracker` | `InMemoryTracker` | Singleton | Thread-safe `ConcurrentDictionary` with per-aircraft lock & snapshot clones |
| `IAdsbDbClient` | `AdsbDbClient` | Typed `HttpClient` (pooled handler) | Free no-API-key `https://api.adsbdb.com/v0/` (gated by `Enrichment:EnableOnlineFallback`) |
| `IAircraftImageProvider` | `PlanespottersImageProvider` | Typed `HttpClient` (pooled handler) | Free no-API-key `https://api.planespotters.net/pub/photos/{hex\|reg}` |
| `IExternalAircraftDataProvider` | `BaseStationSqbProvider` | Singleton | `BaseStation.sqb` + `StandingData.sqb` (Pure ADO.NET) + optional `AdsbDbClient` |
| `IFlightRouteProvider` | `StandingDataSqbRouteProvider` | Singleton | `StandingData.sqb` (Pure ADO.NET) + optional `AdsbDbClient` + `Operator` fallback |
| `IHostedService` | `RadarWorker` | Hosted Service | Connects TCP, triggers enrichment, runs supervised 1s broadcast/cleanup loop |

---

## SignalR Contract & Source-Generated JSON

- **Hub Endpoint:** `/radarhub` (`ModernRadar.Host/Hubs/RadarHub.cs`)
- **Server → Client Push:** `UpdateAircraftList` (`IEnumerable<Aircraft>` every `1s`).
- **Client → Server RPCs:**
  - `GetAircraftDetails(string hex)` → `Task<AircraftDetailsDto?>` (fast local metadata + route + any cached photos).
  - `GetAircraftImages(string hex)` → `Task<List<string>>` (non-blocking online Planespotters photo fetch).
- **Source Generator (`ModernRadar.Host/Serialization/RadarJsonContext.cs`):**
  Registers `Aircraft`, `IEnumerable<Aircraft>`, `List<Aircraft>`, `AircraftDetailsDto`, `List<string>`, and `IReadOnlyList<string>` at index `0` of SignalR's `TypeInfoResolverChain`.
