# Spec 03 — Core Reliability, Concurrency, Security & Map Polish

**Covers:** `CRIT-01`, `CRIT-02`, `CRIT-03`, `CRIT-04`, `CRIT-07`, `CRIT-08`, `CRIT-09`, `UX-04`, `UX-06`, plus Realistic İzmir/Turkey Simulator

## Goals
1. Harden the real-time ADS-B ingestion pipeline (`Dump1090TcpClient` → `BaseStationParser` → `InMemoryTracker` → `RadarWorker`) against malformed/decimal packets, disconnects, races, and silent background loop crashes.
2. Eliminate security vulnerabilities (Leaflet popup DOM XSS, wide-open credentialed CORS, 2 HIGH-severity NuGet CVEs).
3. Rotate aircraft map markers to match heading (`track`) and upgrade `ModernRadar.Simulator` with realistic flights around İzmir/Turkey.

## Backend Reliability & Security

### 1. `BaseStationParser` Hardening (`CRIT-01`)
- Normalize `hex` via `.Trim().ToUpperInvariant()`; reject empty hex.
- Parse `Altitude`, `GroundSpeed`, `Track`, and `VerticalRate` using `double.TryParse(..., NumberStyles.Float, CultureInfo.InvariantCulture, out var d)` rounded via `(int)Math.Round(d)` so decimal speeds/tracks from real `dump1090-fa`/`readsb` (e.g., `452.3`, `184.5`) are accepted instead of dropping the entire `MSG,4` packet!
- Avoid exception-driven control flow on hot parsing paths (use `TryParse` everywhere with `CultureInfo.InvariantCulture`).

### 2. `InMemoryTracker` Atomic `isNew` & Thread-Safe Snapshots (`CRIT-03`, `CRIT-04`)
- Fix `isNew` definitively using `ConcurrentDictionary`: track creation atomically (e.g., `TryGetValue` / `TryAdd` or per-aircraft lock) so `isNew` is `true` **exactly once** when a new `Hex` enters tracking—never relying on `aircraft.LastSeen == DateTime.UtcNow`.
- Synchronize mutations and snapshot creation per `Aircraft` (e.g., lightweight lock or copy-on-read `Clone()` snapshot in `GetActiveAircraft()` and `GetAircraft(string hex)`) so SignalR JSON serialization (`RadarWorker`) never races with TCP updates or background enrichment.
- Add `Aircraft? GetAircraft(string hex)` to `IAircraftTracker` for `O(1)` case-insensitive lookup in `RadarHub` (replacing `O(n)` LINQ scan).
- Fix `CS8618` nullable warning on `Aircraft.Owner` (`public string? Owner { get; set; }`).

### 3. `RadarWorker` Resilient Broadcast Loop (`CRIT-02`, `UX-06`)
- Wrap `CleanupLoopAsync` body in `try/catch` (re-throwing/exiting cleanly only on `OperationCanceledException` when `stoppingToken.IsCancellationRequested`, logging all other exceptions and continuing).
- Observe the background task cleanly in `ExecuteAsync` (`await Task.WhenAll(...)` or supervised task).
- Keep `UpdateAircraftList` payloads lean and immutable-snapshot safe.

### 4. `Dump1090TcpClient` Backoff & Shutdown Hygiene (`CRIT-07`)
- Add reconnect delay (`5s`) after `ProcessStreamAsync` exits normally (`result.IsCompleted` graceful disconnect) to prevent 100% CPU spin loops.
- Call `await reader.CompleteAsync()` in a `finally` block.
- Handle `OperationCanceledException` cleanly during backoff delays without bubbling unhandled exceptions on host shutdown.

### 5. Security Hardening (`CRIT-08`, `CRIT-09`)
- **CORS (`ModernRadar.Host/Program.cs`):** Read allowed origins from `Cors:AllowedOrigins` (defaulting to local dev origins `http://localhost:4200`, `http://localhost:5000`, `http://127.0.0.1:5000` when configured, or same-origin only when empty) instead of unconditional `SetIsOriginAllowed(_ => true)` + `AllowCredentials()`.
- **NuGet Upgrades (`CRIT-09`):**
  - Upgrade `Microsoft.Data.Sqlite` in `ModernRadar.Infrastructure.csproj` from `9.0.4` → `10.0.x` (resolves `NU1903` / `GHSA-2m69-gcr7-jv3q`).
  - Upgrade `Microsoft.AspNetCore.SignalR.Client` in `ModernRadar.ConsoleClient.csproj` from `9.0.0` → `10.0.x` (resolves `NU1903` / `GHSA-334f-vvp4-7g6p`).
  - Ensure `ModernRadar.ConsoleClient` accepts optional `--url` arg (default `http://localhost:5000/radarhub`).

## Frontend Security & Map Polish (`ModernRadar.WebUI`)

### 1. Escape Leaflet Tooltip HTML (`CRIT-08`)
- Escape `callsign`, `hex`, and `registration` via an `escapeHtml()` helper (or build DOM nodes via `document.createElement` + `textContent`) inside `RadarMapComponent.buildTooltip()` to eliminate DOM XSS.

### 2. Heading-Rotated Aircraft Markers (`UX-04`)
- Generate per-aircraft `L.divIcon` (or update the SVG wrapper's CSS `transform: rotate(${track}deg)`) so every plane icon rotates smoothly to face its live `ac.track` heading (with `ac.latitude != null && ac.longitude != null` null checks).
- Highlight the currently selected aircraft marker visually (e.g., distinct amber/bright glow) so users can see which plane is open in the sidebar.

## Realistic İzmir / Turkey Simulator (`ModernRadar.Simulator`)
- Replace the 4 static northeast-drifting Pegasus flights with **10 realistic flights around İzmir (`ADB` / LTBJ) & Aegean/Marmara airspace**:
  - Real `BaseStation.sqb` / `StandingData.sqb` pairings spanning Turkish Airlines (`THY1547` ADB→DUS, `THY001` leading-zero test → IST→JFK), Pegasus (`PGT2816` ADB→ISL, `PGT309` ADB→DUS), SunExpress (`SXS2E` ADB→ECN), AJet (`TKJ3GE` ADB→SAW), Aegean Airlines (`AEE996` ATH→ADB, Greece), easyJet (`EZY8571` LGW→ADB, UK), Wizz Air Malta (`WMT5KU` ADB→OTP, Malta `9H-WNK` quoted DB row!), and Lufthansa (`DLH1781` ADB→MUC, German hex `3C6444` testing `CodeBlock` + online fallback!).
  - Compute realistic geodesic motion per tick from true `Track` (heading) and `Speed` (knots), realistic `VerticalSpeed` climb/descent clamped to cruise/approach envelopes, decimal `F1` formatting in `MSG,4`, and smooth airspace boundary reset around İzmir (`37.2°–40.5°N, 25.0°–29.5°E`).
  - Support multiple simultaneous TCP clients (or clean reconnect handling) without blocking.

## Acceptance Criteria
- `BaseStationParser` parses decimal `GroundSpeed`/`Track` (`452.3`, `184.5`) and negative `VerticalRate` (`-1400`) accurately.
- `dotnet build` produces **0 warnings** (no `CS8618`, no `NU1903` CVEs).
- Leaflet popup safely renders `<script>` / `<img onerror=...>` strings as plain text.
- Aircraft markers point in their actual `track` direction and smoothly move along realistic routes around İzmir.
