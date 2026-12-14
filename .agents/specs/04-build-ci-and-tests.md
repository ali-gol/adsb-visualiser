# Spec 04 — Build Pipeline, CI/CD, Cleanup & Automated Tests

**Covers:** `BUILD-01`, `BUILD-02`, `BUILD-03`, `BUILD-04`, `BUILD-05`

## Goals
1. Fix MSBuild / GitHub Actions conditional Angular build so `-p:BuildAngularUI=false` actually works.
2. Remove all unused / dead legacy files across backend and frontend, and bring `readme.md` into sync with reality.
3. Add a real Angular dev proxy (`proxy.conf.json`), a `.NET 10` xUnit test project (`ModernRadar.Tests`), and real Angular Vitest specs covering `RadarSignalrService`, `AircraftDetailsSidebarComponent`, and `RadarMapComponent`.

## Build, Publish & CI Fixes

### 1. Conditional MSBuild Angular Targets (`BUILD-01`)
- In `ModernRadar.Host/ModernRadar.Host.csproj`:
  - Add `<BuildAngularUI Condition="'$(BuildAngularUI)' == ''">true</BuildAngularUI>` default property.
  - Guard `DebugEnsureNodeEnv` with `Condition="'$(BuildAngularUI)' != 'false' And !Exists('$(SpaRoot)node_modules')"`.
  - Guard `BuildAngularUI` with `Condition="'$(BuildAngularUI)' != 'false'"`.
- Result: CI's `-p:BuildAngularUI=false` genuinely skips redundant `npm run build` across all 6 RIDs, and local backend-only builds can pass `dotnet build ModernRadar.Host -p:BuildAngularUI=false` without mutating `ModernRadar.Host/wwwroot/`.

### 2. Clean `FolderProfile.pubxml` (`BUILD-02`)
- Deduplicate the 3 repeated `<PropertyGroup>` blocks in `ModernRadar.Host/Properties/PublishProfiles/FolderProfile.pubxml` into a single clean profile (and ensure `PublishTrimmed=true` works cleanly now that `Dapper` is removed and `RadarJsonContext` covers all SignalR types).

### 3. Angular Dev Proxy (`BUILD-03`)
- Create `ModernRadar.WebUI/proxy.conf.json` forwarding `/radarhub` (with `"ws": true`, `"secure": false`) to `http://localhost:5000`.
- Wire `"proxyConfig": "proxy.conf.json"` into the `serve` target of `ModernRadar.WebUI/angular.json`.

## Cleanup of Unused Files (`BUILD-05`)
Delete confirmed dead/unused files:
- Backend:
  - `ModernRadar.Infrastructure/ExternalServices/AdsbLolRouteProvider.cs`
  - `ModernRadar.Infrastructure/ExternalServices/PlanespottersDataProvider.cs`
  - `ModernRadar.Infrastructure/ExternalServices/DummyAircraftDataProvider.cs`
  - `ModernRadar.Infrastructure/ExternalServices/IcaoRangeService.cs`
  - `ModernRadar.Host/dotnet-tools.json`
- Frontend:
  - `ModernRadar.WebUI/src/app/app.ts`
  - `ModernRadar.WebUI/src/app/app.html`
  - `ModernRadar.WebUI/src/app/app.css`
  - `ModernRadar.WebUI/src/app/app.spec.ts`
- Documentation:
  - Update root `readme.md` (fix `ModernRadar.Api` → `ModernRadar.Host`, `RadarSettings` → `Dump1090`, accurate Angular 21 / pure ADO.NET / optional free online enrichment notes).
  - Add `publish/` to `.gitignore`.

## Automated Testing (`BUILD-04`)

### 1. Backend Test Project (`ModernRadar.Tests`)
- Create `ModernRadar.Tests/ModernRadar.Tests.csproj` (xUnit on `net10.0`, added to `ModernRadar.slnx`).
- Unit & SQLite integration tests covering:
  - `BaseStationParser`: `MSG,1`/`MSG,3`/`MSG,4`, decimal ground speed/track (`452.3`, `184.5`), negative vertical rate, lowercase hex normalization, malformed/non-MSG lines.
  - `InMemoryTracker`: exact-once `isNew`, partial field merge, stale aircraft eviction, case-insensitive `GetAircraft`, snapshot isolation.
  - `BaseStationSqbProvider`: real `BaseStation.sqb` + `StandingData.sqb` queries (quoted `ModeS` `'4B8429'`, dirty quoted registration `'9H-WNK'` & `''`, canonical model `B738` → `Boeing 737-800`, 201-country ISO map including Malta `mt` and Hungary `hu`, CWD-independent path resolution).
  - `StandingDataSqbRouteProvider`: exact match (`PGT2816`), leading-zero normalization (`THY001` → `THY1`), `Operator` airline-only fallback (`PGT99999`), pure ADO.NET verification, no caching of DB exceptions.
  - `PlanespottersImageProvider` & `AdsbDbClient`: mocked `HttpMessageHandler` verifying `/hex/` primary + `/reg/` fallback, `thumbnail` fallback, negative/429 caching, and timeout/error resilience.

### 2. Frontend Unit Tests (`ModernRadar.WebUI`)
- Add real Vitest specs:
  - `src/app/components/aircraft-details-sidebar/aircraft-details-sidebar.component.spec.ts`: verifies carousel stays on index `1` across 1-second `aircraft` reference updates with same `hex`, resets only when `hex` changes, uses `details.airlineLogo`, handles broken images gracefully, and displays `0°` track.
  - `src/app/components/radar-map/radar-map.component.spec.ts`: verifies HTML escaping in tooltips (XSS prevention), stale async response protection (`PHOTO-06`), late-callsign re-fetch (`ROUTE-03`), and clickable flight list selection (`UX-03`).

## Acceptance Criteria
- `dotnet test ModernRadar.slnx` compiles with 0 warnings and all tests pass.
- `dotnet build ModernRadar.Host -p:BuildAngularUI=false` succeeds without invoking `npm run build` or modifying `wwwroot/`.
- `cd ModernRadar.WebUI && npm test -- --watch=false` and `npm run build` pass cleanly.
- All listed unused files are removed and `readme.md` + `.agents/docs/` match the updated codebase.
