# ModernRadar (`adsb-visualiser`) — AI Agent Guide

This directory contains authoritative documentation, coding rules, implementation specs, and procedural skills for AI coding agents working on **ModernRadar** (`adsb-visualiser`), a full-stack **.NET 10 + Angular 21** real-time ADS-B Virtual Radar visualizer.

---

## Solution Snapshot

| Component | Path | Stack / Runtime | Role |
| :--- | :--- | :--- | :--- |
| Solution File | `ModernRadar.slnx` | .NET 10 XML solution | Includes all 6 `.NET` projects (`Core`, `Infrastructure`, `Host`, `Simulator`, `ConsoleClient`, `Tests`). |
| Domain & Contracts | `ModernRadar.Core/` | .NET 10 class library | Entities (`Aircraft`), DTOs (`BaseStationMessage`, `AircraftDetailsDto`, `FlightRouteDto`), and interfaces (`IAircraftTracker`, `IAircraftImageProvider`, `IExternalAircraftDataProvider`, `IFlightRouteProvider`, `IMessageParser`, `IRadarTcpClient`). Zero NuGet dependencies. |
| Adapters & Data | `ModernRadar.Infrastructure/` | .NET 10 class library | `Dump1090TcpClient`, `BaseStationParser`, `InMemoryTracker`, pure ADO.NET SQLite providers (`BaseStationSqbProvider`, `StandingDataSqbRouteProvider`), `CountryIsoMapper` (201 countries), `AdsbDbClient` (free no-API-key fallback), and `PlanespottersImageProvider` (hex + reg online photos). |
| Web Host & SignalR | `ModernRadar.Host/` | ASP.NET Core 10 (`Microsoft.NET.Sdk.Web`) | Hosts `RadarWorker`, `RadarHub` (`/radarhub`), serves compiled Angular assets from `wwwroot/`, and bundles `BaseStation.sqb` + `StandingData.sqb`. |
| Angular SPA | `ModernRadar.WebUI/` | Angular 21.2 (zoneless), Tailwind CSS 3.4, Leaflet 1.9, SignalR 10, Vitest 4 | Dark-mode radar map centered on İzmir/Aegean with heading-rotated markers, live clickable flight list, and non-blocking slide-over sidebar + photo carousel. Builds into `../ModernRadar.Host/wwwroot` and proxies `/radarhub` via `proxy.conf.json`. |
| ADS-B Emulator / Bridge | `ModernRadar.Simulator/` | .NET 10 console app | Dual-mode TCP server (`127.0.0.1:30003`): default **Turkey Live Bridge** polling keyless `opendata.adsb.fi` (`api.adsb.lol` fallback) across West & East Turkey every `5s` (`appsettings.json` + CLI overrides), plus offline `--mode mock` with 10 İzmir flights. |
| Terminal Dashboard | `ModernRadar.ConsoleClient/` | .NET 10 console app (`Spectre.Console`, `SignalR.Client`) | Live terminal table client connecting to `http://localhost:5000/radarhub` (override with `--url`). |
| Backend Tests | `ModernRadar.Tests/` | .NET 10 xUnit | Unit & real-SQLite integration tests for parser, tracker, SQLite enrichment, callsign normalization, and online API providers. |
| Release Pipeline | `.github/workflows/main.yml` | GitHub Actions (`workflow_dispatch`) | Builds Angular once, publishes self-contained single-file binaries for 6 RIDs (`win-x64`, `osx-x64`, `osx-arm64`, `linux-x64`, `linux-arm`, `linux-arm64`) with `-p:BuildAngularUI=false`. |

---

## Directory Map

### Reference Documentation (`docs/`)
- **[Architecture & Data Flow](./docs/architecture.md)** — Project graph, end-to-end telemetry & async photo pipeline, DI wiring, SignalR contract, and `RadarJsonContext`.
- **[Backend Deep Dive](./docs/backend.md)** — `Core`, `Infrastructure`, `Host`, `Simulator`, `ConsoleClient`, `Tests`, config keys, caching, and MSBuild/publish mechanics.
- **[Frontend Deep Dive](./docs/frontend.md)** — Angular 21 zoneless architecture, `RadarSignalrService`, `RadarMapComponent`, `AircraftDetailsSidebarComponent`, Leaflet/Tailwind details, and dev proxy.
- **[SQLite Databases](./docs/databases.md)** — Verified schemas, indexes, row counts, and VRS data quirks in `BaseStation.sqb` and `StandingData.sqb`.
- **[Known Issues & Gotchas](./docs/known-issues-and-gotchas.md)** — Remaining operational notes, architectural trade-offs, and "do not break" invariants.

### Implementation Specs (`specs/`)
- **[01 — Aircraft Photos & Sidebar](./specs/01-aircraft-photos-and-sidebar.md)**
- **[02 — Flight Routes & Enrichment](./specs/02-flight-routes-and-enrichment.md)**
- **[03 — Core Reliability & Security](./specs/03-core-reliability-and-security.md)**
- **[04 — Build, CI & Automated Tests](./specs/04-build-ci-and-tests.md)**
- **[05 — Turkey Live ADS-B Bridge & Click-Only Enrichment](./specs/05-turkey-live-bridge.md)**

### Agent Rules (`rules/`)
- **[Project Guidelines](./rules/project-guidelines.md)** — Cross-cutting invariants (`RadarJsonContext`, SQLite quoting quirk, `BuildAngularUI`, offline vs. online fallback).
- **[.NET Backend Rules](./rules/dotnet-backend.md)** — Layer boundaries, pure ADO.NET, caching, trimming/AOT serialization, and concurrency rules.
- **[Angular Frontend Rules](./rules/angular-frontend.md)** — Zoneless change detection, SignalR DTO sync, standalone components, XSS safety, and Vitest conventions.

### Procedural Skills (`skills/`)
- **[local-dev-and-testing](./skills/local-dev-and-testing/SKILL.md)** — Running Simulator + Host + ConsoleClient + Angular locally and executing builds/tests safely.
- **[add-signalr-or-enrichment-feature](./skills/add-signalr-or-enrichment-feature/SKILL.md)** — Step-by-step checklist for extending aircraft telemetry, SQLite queries, SignalR payloads, and UI components.
- **[release-and-publish](./skills/release-and-publish/SKILL.md)** — Publishing single-file multi-platform binaries and understanding the GitHub Actions workflow.

---

## Quick Commands

```powershell
# 1. Start Turkey Live ADS-B Bridge (default: opendata.adsb.fi, 5s interval) or offline mock
dotnet run --project ModernRadar.Simulator
# Offline mock Izmir flights:
dotnet run --project ModernRadar.Simulator -- --mode mock

# 2. Start unified Host + WebUI on http://localhost:5000 (custom port: --port 8080)
dotnet run --project ModernRadar.Host

# 3. Backend-only build & xUnit test run (skips Angular build & preserves wwwroot)
dotnet build ModernRadar.slnx -p:BuildAngularUI=false
dotnet test ModernRadar.Tests/ModernRadar.Tests.csproj -p:BuildAngularUI=false

# 4. Angular dev server (with /radarhub proxy), production build, & Vitest tests
cd ModernRadar.WebUI
npm start
npm run build
npx ng test --watch=false
```
