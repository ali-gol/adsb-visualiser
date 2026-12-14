---
description: .NET 10 backend coding standards, layer boundaries, pure ADO.NET SQLite/caching patterns, and concurrency guidelines for ModernRadar.
---

# ModernRadar — .NET 10 Backend Rules

Applies to `ModernRadar.Core`, `ModernRadar.Infrastructure`, `ModernRadar.Host`, `ModernRadar.Simulator`, `ModernRadar.ConsoleClient`, and `ModernRadar.Tests`.

## 1. Strict Layer Boundaries
- **`ModernRadar.Core`**: Zero NuGet dependencies and zero project references. Entities, DTO records, and interfaces only.
- **`ModernRadar.Infrastructure`**: Implements `Core` interfaces (`IRadarTcpClient`, `IMessageParser`, `IAircraftTracker`, `IExternalAircraftDataProvider`, `IFlightRouteProvider`, `IAircraftImageProvider`). No ASP.NET Core / SignalR references.
- **`ModernRadar.Host`**: Composition root (`Program.cs`), SignalR `RadarHub`, `RadarWorker`, and source-generated `RadarJsonContext`.
- **`ModernRadar.ConsoleClient`**: Depends only on `ModernRadar.Core`, `Microsoft.AspNetCore.SignalR.Client`, and `Spectre.Console`.

## 2. Target Framework & Language Standards
- All projects target `net10.0` with `<ImplicitUsings>enable</ImplicitUsings>` and `<Nullable>enable</Nullable>`.
- Always use `CultureInfo.InvariantCulture` and `TryParse` (never exception-throwing `Parse`) for SBS-1 telemetry, coordinates, and numbers; accept decimal ground speed/track values from real `dump1090-fa`/`readsb` feeds.

## 3. Pure ADO.NET SQLite & Caching
- Use pure ADO.NET (`Microsoft.Data.Sqlite`) with parameterized queries (`@Param`), `await using`, and `CancellationToken`. Do not introduce Dapper or EF Core (must stay trim/single-file compatible).
- Resolve relative SQLite paths via `SqliteConnectionHelper.ResolveConnectionString` and sanitize VRS columns via `SqliteConnectionHelper.SanitizeDbField`.
- Always cache SQLite and HTTP lookups in `IMemoryCache` with bounded TTLs; **never cache SQLite exceptions**.
- Gate optional free online fallbacks (`AdsbDbClient`) behind `Enrichment:EnableOnlineFallback` with bounded timeouts (`Enrichment:OnlineTimeoutSeconds`).

## 4. Concurrency & Trimming Safety
- Keep `Dump1090TcpClient.OnMessageReceived` fast and non-blocking.
- Always read snapshots (`GetAircraft`/`GetActiveAircraft`) and apply enrichment via `IAircraftTracker.UpdateEnrichment(...)` rather than mutating shared `Aircraft` instances across threads.
- Keep `RadarWorker.CleanupLoopAsync` wrapped in `try/catch` so transient errors never terminate broadcasting or stale cleanup.
- Register every SignalR-serialized CLR type on `ModernRadar.Host/Serialization/RadarJsonContext.cs`.
