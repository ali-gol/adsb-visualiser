# Backend Deep Dive (.NET 10)

The backend consists of six C# projects targeting `net10.0` with `<ImplicitUsings>enable</ImplicitUsings>` and `<Nullable>enable</Nullable>`, grouped in `ModernRadar.slnx`.

---

## 1. `ModernRadar.Core`

Pure domain layer with zero external dependencies.

- **`Entities/Aircraft.cs`:** Holds live telemetry (`Hex`, `Callsign`, `Altitude`, `Speed`, `Track`, `Latitude`, `Longitude`, `VerticalSpeed`, `LastSeen`), enriched fields (`Registration`, `IcaoTypeCode`, `Model`, `Owner`, `ImageUrl`, `ImageUrls`, `ManufacturerName`, `RegistrationCountry`, `CountryIsoCode`, `CountryName`, `CountryCode`), and `Clone()` for thread-safe snapshots.
- **`Models/BaseStationMessage.cs`:** 22-field positional `record` representing a parsed SBS-1 `MSG` line.
- **`Models/AircraftDetailsDto.cs`:** 27-field positional `record` returned by `RadarHub.GetAircraftDetails`, including `OriginAirportName` and `DestinationAirportName`.
- **`Interfaces/`:** `IRadarTcpClient`, `IMessageParser`, `IAircraftTracker` (includes `GetAircraft(hex)` and `UpdateEnrichment(hex, action)`), `IExternalAircraftDataProvider`, `IFlightRouteProvider` (+ `FlightRouteDto` with `OriginCity`/`DestinationCity`), and `IAircraftImageProvider`.

---

## 2. `ModernRadar.Infrastructure`

Zero ORMs (`Dapper` removed) — pure ADO.NET via `Microsoft.Data.Sqlite` `10.0.9`.

- **`Networking/Dump1090TcpClient.cs`:** `System.IO.Pipelines` `PipeReader` over TCP with `reader.CompleteAsync()`, 5s reconnect backoff on both errors and graceful remote closes (`result.IsCompleted`), and clean cancellation handling.
- **`Parsers/BaseStationParser.cs`:** `ReadOnlySpan<char>` SBS-1 `MSG` parser. Normalizes `Hex`/`Callsign` uppercase, rounds decimal `Altitude`/`GroundSpeed`/`Track`/`VerticalRate` (`CultureInfo.InvariantCulture`) for real `dump1090-fa`/`readsb` streams, wraps `Track` into `[0, 359]`, and rejects out-of-range coordinates without throwing.
- **`Tracking/InMemoryTracker.cs`:** Case-insensitive `ConcurrentDictionary` with atomic `TryAdd` (`isNew` fires strictly once per hex), per-aircraft lock, `Clone()` snapshots on reads (`GetActiveAircraft`, `GetAircraft`), and synchronized `UpdateEnrichment`.
- **`ExternalServices/SqliteConnectionHelper.cs`:** Resolves relative `.sqb` paths across CWD, `AppContext.BaseDirectory`, and `ModernRadar.Host/`; provides `SanitizeDbField` stripping VRS embedded single quotes/backticks (`'9H-WNK'`, `''`, `` `` ``).
- **`ExternalServices/CountryIsoMapper.cs`:** Complete `FrozenDictionary` mapping all 201 `StandingData.sqb` `CodeBlock` country names to ISO-2 lowercase codes.
- **`ExternalServices/BaseStationSqbProvider.cs`:**
  1. `StandingData.sqb` `CodeBlock` bitmask → country + ISO-2.
  2. `BaseStation.sqb` PK-indexed `WHERE ModeS IN (@Hex, @QuotedHex)` (~0.4 ms) + field sanitization.
  3. `StandingData.sqb` canonical commercial model selector (deprioritizes `BBJ`/`ACJ`/`Prestige`/`Lineage`/military variants).
  4. Optional free no-API-key `AdsbDbClient` fallback **only when `allowOnlineFallback: true` (user clicked an aircraft in `RadarHub.GetAircraftDetails`)** and local DB missed `Registration` or `Model`. Background discovery (`RadarWorker`) passes `allowOnlineFallback: false` (zero background HTTP calls).
- **`ExternalServices/StandingDataSqbRouteProvider.cs`:** Pure ADO.NET route resolver:
  1. Exact match + leading-zero-stripped candidate (`THY001` → `THY1`) against `StandingData.sqb` `Route` (`Iata ?? Icao`, `Location ?? Name`).
  2. Optional free no-API-key `AdsbDbClient` (`/v0/callsign/{callsign}`) fallback on local miss.
  3. Airline-only `Operator` table fallback by 3-letter ICAO prefix when no route exists.
  4. Never caches SQLite exceptions.
- **`ExternalServices/AdsbDbClient.cs`:** Free no-API-key `JsonDocument` client for `https://api.adsbdb.com/v0/` (trim-safe, gated by `Enrichment:EnableOnlineFallback`).
- **`ExternalServices/PlanespottersImageProvider.cs`:** Implements `IAircraftImageProvider`. Queries `https://api.planespotters.net/pub/photos/hex/{hex}` first, falling back to `/reg/{sanitizedReg}`, reading `thumbnail_large.src` with `thumbnail.src` fallback, with 6h hit / 15m miss / 2m rate-limit/error caching.

---

## 3. `ModernRadar.Host`

- **Config (`appsettings.json`):** `Dump1090:*`, `ConnectionStrings:*`, `Enrichment:EnableOnlineFallback` (`true`), `Enrichment:OnlineTimeoutSeconds` (`4`), `Cors:AllowedOrigins`, and CLI `--port` (default `5000`).
- **Worker (`Workers/RadarWorker.cs`):** Supervises both TCP reader and 1s `CleanupLoopAsync` via `Task.WhenAll` with full `try/catch` resilience; enriches new aircraft onto snapshots and commits via `UpdateEnrichment`.
- **Hub (`Hubs/RadarHub.cs`):**
  - `GetAircraftDetails(hex)`: Fast local metadata + route + cached images (`Context.ConnectionAborted`), never blocked by Planespotters.net.
  - `GetAircraftImages(hex)`: Async online photo lookup returning `List<string>`.
- **MSBuild (`ModernRadar.Host.csproj`):** `BuildAngularUI` and `DebugEnsureNodeEnv` are conditioned on `Condition="'$(BuildAngularUI)' != 'false'"`, honoring `-p:BuildAngularUI=false` in CI and local backend builds.

---

## 4. `ModernRadar.Simulator`, `ModernRadar.ConsoleClient` & `ModernRadar.Tests`

- **`ModernRadar.Simulator`:** Dual-mode multi-client TCP server on `127.0.0.1:30003` configured via `ModernRadar.Simulator/appsettings.json` and CLI flags (`--mode live|mock`, `--port`, `--interval`, `--no-bounds-filter`, `--lat`/`--lon`/`--radius`).
  - **Live Mode (default):** Polls keyless `https://opendata.adsb.fi/api/v3/lat/{lat}/lon/{lon}/dist/{dist}` (automatic fallback to `https://api.adsb.lol/v2/point/{lat}/{lon}/{dist}`) round-robin across **West Turkey** (`39.0, 30.2`, 250 NM) and **East Turkey** (`39.0, 39.8`, 250 NM) every `5s` (`0.2 req/s`), optionally filtered to Turkey bounds (`35.6°–42.3°N, 25.4°–45.0°E`), and broadcasts SBS-1 `MSG,1`/`3`/`4` lines.
  - **Mock Mode (`--mode mock`):** Offline geodesic simulation of 10 realistic İzmir / Aegean flights.
- **`ModernRadar.ConsoleClient`:** `Spectre.Console` + `SignalR.Client` 10.x dashboard supporting `--url` (default `http://localhost:5000/radarhub`).
- **`ModernRadar.Tests`:** xUnit suite testing `BaseStationParser`, `InMemoryTracker`, real `BaseStation.sqb`/`StandingData.sqb` enrichment & routes, `PlanespottersImageProvider`, and `AdsbDbClient`.
