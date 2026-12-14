---
name: add-signalr-or-enrichment-feature
description: >-
  End-to-end checklist for adding or modifying aircraft telemetry fields,
  SQLite enrichment queries, SignalR hub payloads, and Angular/Console UI bindings
  in ModernRadar. Use this skill whenever extending Aircraft, AircraftDetailsDto,
  BaseStationSqbProvider, StandingDataSqbRouteProvider, RadarHub, or WebUI views.
---

# Adding Telemetry, Enrichment, or SignalR Features

Follow this end-to-end checklist so changes stay synchronized across the .NET backend, source-generated SignalR JSON serialization, Angular WebUI, and ConsoleClient. Reference [Architecture](../../docs/architecture.md) and [SQLite Databases](../../docs/databases.md) before writing SQL or modifying DTOs.

## Step 1: Update Domain Contracts (`ModernRadar.Core`)
1. **Live Telemetry / Tracked State:** Add properties to `ModernRadar.Core/Entities/Aircraft.cs` (and `Models/BaseStationMessage.cs` if parsed from SBS-1). Ensure nullable annotations match `<Nullable>enable</Nullable>`.
2. **On-Demand Details:** Add fields to `ModernRadar.Core/Models/AircraftDetailsDto.cs` (or `Interfaces/IFlightRouteProvider.cs` → `FlightRouteDto` for route fields).
   - Avoid breaking existing positional constructor call sites—update all callers (especially `RadarHub.cs`, `StandingDataSqbRouteProvider.cs`, and legacy `AdsbLolRouteProvider.cs`).

## Step 2: Update Parsing, Tracking, or SQLite Enrichment (`ModernRadar.Infrastructure`)
1. **SBS-1 Parsing:** Update `Parsers/BaseStationParser.cs` using `CultureInfo.InvariantCulture` and `TryParse`.
2. **State Merge:** Update `Tracking/InMemoryTracker.cs` → `UpdateAircraftState` (only overwrite when incoming field is non-null).
3. **SQLite Enrichment:**
   - Check verified table/column names in [SQLite Databases](../../docs/databases.md) before writing SQL.
   - If querying `BaseStation.sqb` by hex, remember `ModeS` has literal single quotes (`'4B8429'`)! Match both quoted and unquoted forms.
   - Cache results in `IMemoryCache` with explicit TTLs (and cache misses when appropriate).
   - Keep `BaseStationSqbProvider` on pure ADO.NET (`Microsoft.Data.Sqlite`) for trimming safety.
   - If adding an external HTTP call, isolate failures in `try/catch`, respect `CancellationToken`, and degrade cleanly when offline.

## Step 3: Update SignalR Hub & JSON Source Generator (`ModernRadar.Host`)
1. **Hub Mapping:** Update `ModernRadar.Host/Hubs/RadarHub.cs` (`GetAircraftDetails`) or `Workers/RadarWorker.cs` (`UpdateAircraftList`).
2. **CRITICAL — JSON Source Generation:** Open `ModernRadar.Host/Serialization/RadarJsonContext.cs` and add `[JsonSerializable(typeof(YourNewType))]` for any new CLR type, record, or collection serialized over SignalR.
   - Skipping this breaks single-file/trimmed release builds!
3. **DI Registration:** If introducing a new service/interface, register it in `ModernRadar.Host/Program.cs`.

## Step 4: Update Frontend & Console Consumers
1. **Angular Service (`ModernRadar.WebUI/src/app/services/radar-signalr.service.ts`):**
   - Add matching **camelCase** fields to `Aircraft` and/or `AircraftDetailsDto`.
2. **Angular Components:**
   - Update `radar-map.component.{ts,html}` and/or `aircraft-details-sidebar.component.ts`.
   - Remember Angular 21 runs **zoneless**: trigger updates with Signals or `this.cdr.detectChanges()`.
   - Use `== null` checks instead of falsy checks for numeric telemetry (`0` is valid).
   - Handle missing/offline external image URLs gracefully with `(error)` fallbacks.
3. **Console Client (`ModernRadar.ConsoleClient/Program.cs`):**
   - Update table columns or bindings if `Aircraft` / `UpdateAircraftList` changed.

## Step 5: Verify End-to-End
1. Run targeted backend builds (`dotnet build ModernRadar.Core`, `ModernRadar.Infrastructure`, `ModernRadar.ConsoleClient`).
2. Run Angular build & tests (`cd ModernRadar.WebUI; npm run build; npm test`).
3. Start `ModernRadar.Simulator` + `ModernRadar.Host` (from `ModernRadar.Host/` directory) and verify the new field arrives in both the SignalR payload and the rendered UI.
