# Spec 02 — Flight Routes, Local SQLite & Free Online Enrichment

**Covers:** `ROUTE-01`, `ROUTE-02`, `ROUTE-03`, `ROUTE-04`, `ROUTE-05`, `ROUTE-06`, `ROUTE-07`, `CRIT-05`, `CRIT-06`, `UX-01`, `UX-02`

## Goals
1. Make local SQLite enrichment (`BaseStation.sqb` + `StandingData.sqb`) fast, clean, deterministic, CWD-independent, and 100% pure ADO.NET (zero Dapper / full trimming safety).
2. Dramatically increase flight route and aircraft metadata coverage using callsign normalization, airline-level fallback, AND free no-API-key online enrichment via **ADSBDB** (`api.adsbdb.com`) when online.
3. Map all 201 `StandingData.sqb` countries to ISO-2 codes and fix canonical commercial aircraft model naming.

## Configuration (`appsettings.json`)
Add an `Enrichment` configuration section:
```json
"Enrichment": {
  "EnableOnlineFallback": true,
  "OnlineTimeoutSeconds": 4
}
```
- When `EnableOnlineFallback` is `false` (strict air-gapped mode), zero outbound HTTP calls are made for metadata or routes.
- When `true` (default), local SQLite is always queried **first** (<1 ms); free no-API-key **ADSBDB** is queried **only on local misses**, with bounded timeout (`4s`) and graceful failure degradation.

## Database & Data Sanitization Design

### 1. Working-Directory-Independent SQLite Path Resolution (`CRIT-05`)
- Add a helper (`SqliteConnectionHelper.ResolveConnectionString`) that inspects `SqliteConnectionStringBuilder.DataSource`:
  - If relative and not found in CWD, resolve relative to `AppContext.BaseDirectory` (falling back to checking both so `dotnet run` from repo root, `ModernRadar.Host/`, and single-file publish outputs all work reliably).

### 2. `BaseStationSqbProvider` Fixes (`PHOTO-02`, `CRIT-06`, `UX-01`, `UX-02`)
- **Indexed Lookup (`244x` speedup):** Query `WHERE ModeS IN (@Hex, @QuotedHex)` (passing `hex` and `$"'{hex}'"`) so SQLite uses `sqlite_autoindex_Aircraft_1` (~0.4 ms instead of ~100 ms full scan).
- **Field Sanitization:** Clean `Registration`, `ICAOTypeCode`, `OperatorFlagCode`, `Manufacturer`, `Type`, and `RegisteredOwners` by stripping surrounding/placeholder single quotes (`'`), backticks (`` ` ``), and whitespace; convert empty placeholders (`""`, `"''"`, `"``"`) to `null`.
- **Canonical Commercial Model Resolution (`UX-02`):**
  - Query all candidate models for `at.Icao = @IcaoTypeCode` in `StandingData.sqb` and deterministically prefer standard commercial variants over VIP/corporate/military derivatives (deprioritizing names containing `BBJ`, `ACJ`, `Prestige`, `Lineage`, `Corporate`, `VIP`, `Sentinel`, `E-11`, `C-40`, then preferring shorter canonical names).
  - Example verified outcomes: `B738` → `Boeing 737-800`, `A320` → `Airbus A-320`, `A20N` → `Airbus A-320neo`, `A359` → `Airbus A-350-900 XWB`, `B737` → `Boeing 737-700`, `E190` → `Embraer 190` / `ERJ-190-100`.
  - Keep `Aircraft.IcaoTypeCode` separately from `Aircraft.Model` (or compute locally before assigning `aircraft.Model` once) so re-enrichment never flickers `Model` back to `"B738"`.
- **Full 201-Country ISO-2 Mapping (`UX-01`):**
  - Replace the 44-country `switch` with a complete `FrozenDictionary<string, string>` (case-insensitive) covering all 201 country names present in `StandingData.sqb` `CodeBlock` (including Malta `mt`, Hungary `hu`, Czech Republic `cz`, Romania `ro`, Bulgaria `bg`, Cyprus `cy`, Serbia `rs`, Croatia `hr`, Kuwait `kw`, Oman `om`, Jordan `jo`, Bahrain `bh`, Azerbaijan `az`, Iran `ir`, Iraq `iq`, Luxembourg `lu`, Iceland `is`, etc.; non-country entries like `ICAO`, `NATO`, `Unknown or unassigned country` map to `""`).
- **Online Metadata Fallback (`AdsbDbClient`):**
  - If `EnableOnlineFallback` is enabled and `BaseStation.sqb` returned no valid `Registration` or `Model`, call `GET https://api.adsbdb.com/v0/aircraft/{hex}` (no API key).
  - Populate missing `Registration`, `Model`, `ManufacturerName`, `Owner`, `RegistrationCountry`, and `CountryIsoCode`.
  - Cache misses (`404`) for 1 hour and transient/network failures for 2 minutes.

### 3. `StandingDataSqbRouteProvider` Fixes (`ROUTE-01`..`07`, `BUILD-02`)
- **Pure ADO.NET (Remove `Dapper`):** Rewrite all SQLite queries using `Microsoft.Data.Sqlite` `SqliteCommand` + `SqliteDataReader` and remove the `Dapper` NuGet package from `ModernRadar.Infrastructure.csproj`.
- **Callsign Normalization (`ROUTE-01`):**
  - Trim & uppercase callsign.
  - Generate candidate keys:
    1. Exact normalized callsign (e.g., `THY001`, `SXS2E`).
    2. Leading-zero-stripped variant when pattern is `^[A-Z]{2,3}0+([1-9][0-9A-Z]*)$` (e.g., `THY001` → `THY1`, `PGT003` → `PGT3`, `DLH04A` → `DLH4A`).
- **Airport & City Mapping (`ROUTE-06`):**
  - Select `origin.Iata`, `origin.Icao`, `origin.Name`, `origin.Location` (and destination equivalents).
  - Use `Iata` with fallback to `Icao` for `OriginIata`/`DestinationIata` (so 343+ routes without IATA display ICAO instead of `?`).
  - Use `Location` (city name, falling back to `Name`) for `OriginCity`/`DestinationCity` and expose airport full names cleanly.
- **Online Route Fallback (`ROUTE-07`):**
  - On local `Route` miss, if `EnableOnlineFallback` is `true`, call `GET https://api.adsbdb.com/v0/callsign/{callsign}` (no API key; free public API) with 4-second timeout.
  - Parse `response.flightroute` (`origin`, `destination`, `airline`) into `FlightRouteDto`.
- **Airline-Level `Operator` Fallback (`ROUTE-02`):**
  - If both local `Route` and online fallback return no origin/destination route, extract the 3-letter ICAO prefix (e.g., `THY`, `PGT`, `SXS`, `WMT`) and query `StandingData.sqb` `Operator WHERE Icao = @Prefix LIMIT 1` (falling back to 2-letter `Iata` if numeric-prefixed).
  - Return a partial `FlightRouteDto` containing `AirlineName`, `AirlineIata`, and `AirlineLogo` so the sidebar still renders the airline brand/logo!
- **Never Poison Cache on Exceptions (`ROUTE-04`):**
  - Cache successful DB/API matches for 12h; cache confirmed empty misses for 15–30 min; **do NOT cache SQLite exceptions** (and cache transient HTTP errors for at most 2 min).
- **Owner & Airline Logo Alignment (`ROUTE-05`):**
  - In `RadarHub.GetAircraftDetails`, map `Owner: !string.IsNullOrWhiteSpace(aircraft.Owner) ? aircraft.Owner : route?.AirlineName`.
  - In `AircraftDetailsSidebarComponent`, bind airline logo `[src]="details?.airlineLogo"` (with `(error)` fallback) instead of ignoring `airlineLogo` and requiring `airlineIata`.

## Acceptance Criteria
- `THY001` resolves to `IST → JFK` (`Turkish Airlines`) via leading-zero normalization.
- Dynamic/unlisted callsign `PGT9999` still resolves `Pegasus Airlines` + logo via `Operator` fallback (and full route if found via ADSBDB online).
- Launching `ModernRadar.Host` from repository root finds both `.sqb` files without error.
- `BaseStation.sqb` lookup uses PK index (`< 1 ms`).
- `B738` resolves to `Boeing 737-800` (not `BBJ2`); Malta (`9H-*`) and Hungary (`HA-*`) show `mt`/`hu` flags.
- Zero `Dapper` references remain anywhere in the solution.
