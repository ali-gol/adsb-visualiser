---
description: Core cross-cutting project rules, invariants, and source-of-truth constraints for ModernRadar (adsb-visualiser).
---

# ModernRadar — Core Project Rules

Follow these project-specific invariants on every task in this repository.

## 1. Preserve Offline-First Core & No-API-Key Policy
- Core aircraft tracking, registration/model/country enrichment (`BaseStationSqbProvider`), and flight route/operator resolution (`StandingDataSqbRouteProvider`) **must work offline** via local read-only SQLite databases (`BaseStation.sqb`, `StandingData.sqb`).
- Online enrichment (`AdsbDbClient` for unlisted airframes/routes, `PlanespottersImageProvider` for online-only aircraft photos) must **never require API keys**, must **only run on explicit user click** (`RadarHub.GetAircraftDetails` / `GetAircraftImages` — never during background `RadarWorker` discovery), must honor `Enrichment:EnableOnlineFallback` (for metadata/routes), must enforce short HTTP timeouts (4s), and must degrade gracefully when offline.
- Never write to or mutate `BaseStation.sqb` or `StandingData.sqb`; always open them with `Mode=ReadOnly` via `SqliteConnectionHelper.ResolveConnectionString`.

## 2. Keep SignalR Contracts & Trimming Serialization Synchronized
- Whenever adding or modifying types/properties sent via SignalR (`UpdateAircraftList`, `GetAircraftDetails`, `GetAircraftImages`):
  1. Register every serialized CLR type on `ModernRadar.Host/Serialization/RadarJsonContext.cs` (`[JsonSerializable(typeof(...))]`).
  2. Update matching camelCase TypeScript interfaces in `ModernRadar.WebUI/src/app/services/radar-signalr.service.ts`.
  3. Check `ModernRadar.ConsoleClient/Program.cs` if `Aircraft` telemetry changes.

## 3. Respect `BaseStation.sqb` VRS Data Quirks
- The committed `ModernRadar.Host/BaseStation.sqb` stores single-quoted `ModeS` keys (`'4B8429'`) and dirty quoted/backticked columns (`'9H-WNK'`, `''`, `` `` ``).
- Always query with indexed `WHERE ModeS IN (@Hex, @QuotedHex)` and sanitize every read column through `SqliteConnectionHelper.SanitizeDbField(...)`.

## 4. Avoid Unintended `wwwroot/` Mutations During Backend Builds
- Pass `-p:BuildAngularUI=false` when building or testing `.NET` projects without frontend changes (`dotnet build ModernRadar.slnx -p:BuildAngularUI=false`).
- Only run Angular production builds when intentionally updating `ModernRadar.Host/wwwroot/`.

## 5. Verification Expectations
- Run backend unit/SQLite integration tests (`dotnet test ModernRadar.Tests/ModernRadar.Tests.csproj`) and Angular Vitest tests (`cd ModernRadar.WebUI && npx ng test --watch=false`) after code changes.
