# Spec 05 — Turkey Live ADS-B Bridge (`adsb.fi`) & Click-Only Online Enrichment

## Goals
1. Stream **real, live ADS-B flights across all of Turkey** into `ModernRadar.Host` via `ModernRadar.Simulator` using **100% free, no-API-key** community ADS-B APIs (`opendata.adsb.fi` primary, `api.adsb.lol` automatic fallback), while preserving the offline mock İzmir simulator (`--mode mock`).
2. Keep polling gentle, configurable, and rate-limit safe (**5-second interval** between zone polls by default across West & East Turkey → `0.2 req/s`, full Turkey refresh every `10s`).
3. Eliminate background online API bursts when 200–400 live aircraft appear at once by restricting online enrichment (`AdsbDbClient` + `PlanespottersImageProvider`) **strictly to user clicks** in the UI (`RadarHub.GetAircraftDetails` / `GetAircraftImages`), while background `RadarWorker` enrichment uses **local SQLite only**.
4. Make browsing 200+ Turkey flights effortless with a Turkey-centered default map view (`[39.0, 35.2]`, zoom `6`) and an instant search/filter box in the Active Flights panel.

---

## 1. Click-Only Online Enrichment (`Core`, `Infrastructure`, `Host`)

- Update `IExternalAircraftDataProvider`:
  ```csharp
  Task EnrichAircraftAsync(Aircraft aircraft, bool allowOnlineFallback = false, CancellationToken cancellationToken = default);
  ```
- **`BaseStationSqbProvider`:**
  - Always runs instant local SQLite queries (`StandingData.sqb` `CodeBlock` + `BaseStation.sqb` PK lookup + `StandingData.sqb` canonical model).
  - Queries free no-API-key `AdsbDbClient.GetAircraftAsync(hex)` **only when** `allowOnlineFallback == true` AND `Enrichment:EnableOnlineFallback == true` AND local SQLite lacked `Registration` or `Model`.
- **`RadarWorker` (background discovery):**
  - Calls `_dataProvider.EnrichAircraftAsync(snapshot, allowOnlineFallback: false, cancellationToken)` → **zero outbound HTTP traffic** regardless of how many aircraft enter airspace.
- **`RadarHub.GetAircraftDetails` (user clicked an aircraft):**
  - Calls `_dataProvider.EnrichAircraftAsync(aircraft, allowOnlineFallback: true, ct)` → triggers free online ADSBDB backfill only for the clicked aircraft when local SQLite missed data, plus route lookup (`StandingData.sqb` → ADSBDB → `Operator`) and concurrent `GetAircraftImages` (`Planespotters.net`).

---

## 2. Configurable Turkey Live Bridge (`ModernRadar.Simulator`)

### Configuration (`ModernRadar.Simulator/appsettings.json` + CLI Overrides)
Default configuration covers 100% of mainland Turkey with two overlapping 250 NM circles:

```json
{
  "Simulator": {
    "Mode": "Live",
    "TcpPort": 30003,
    "PollIntervalSeconds": 5,
    "PrimaryProvider": "adsb.fi",
    "EnableFallbackProvider": true,
    "FilterToBounds": true,
    "Bounds": {
      "MinLat": 35.6,
      "MaxLat": 42.3,
      "MinLon": 25.4,
      "MaxLon": 45.0
    },
    "Zones": [
      { "Name": "West Turkey", "Lat": 39.0, "Lon": 30.2, "RadiusNm": 250 },
      { "Name": "East Turkey", "Lat": 39.0, "Lon": 39.8, "RadiusNm": 250 }
    ]
  }
}
```

### CLI Overrides
- `--mode live|mock` (default from `appsettings.json`: `Live`)
- `--port <int>` (default `30003`)
- `--interval <seconds>` (default `5`)
- `--no-bounds-filter` (disable Turkey bounding-box filtering)

### Polling & SBS-1 Translation Design
- **Primary API (no API key, no daily cap):** `https://opendata.adsb.fi/api/v3/lat/{lat}/lon/{lon}/dist/{radiusNm}`
- **Automatic Fallback API (no API key, identical `ac[]` schema):** `https://api.adsb.lol/v2/point/{lat}/{lon}/{radiusNm}`
- **Round-Robin Loop:**
  - Polls one zone at a time, waits `PollIntervalSeconds` (default `5s`), then polls the next zone (`0.2 req/s` total).
  - Parses `ac[]` with `System.Text.Json.JsonDocument`:
    - Ignores non-ICAO TIS-B entries (e.g., hex starting with `~` or invalid length).
    - Handles `alt_baro` as either number or `"ground"` (falls back to `alt_geom`).
    - Reads `flight` (trimmed uppercase), `lat`, `lon`, `gs`, `track`, `baro_rate` (or `geom_rate`), `squawk`.
    - Optionally filters to configured `Bounds` (`35.6°–42.3°N, 25.4°–45.0°E`).
  - Merges aircraft across zones by uppercase `Hex`, evicts stale entries unseen for `> max(45s, Zones.Count * PollIntervalSeconds * 3)`, and broadcasts standard SBS-1 `MSG,1` / `MSG,3` / `MSG,4` lines to all connected TCP clients.
  - Sends an immediate full snapshot when a new TCP client connects so the map populates instantly.

---

## 3. Frontend UX for Turkey-Wide Traffic (`ModernRadar.WebUI`)

- **Initial Map Center:** `[39.0, 35.2]`, zoom `6` (shows all of Turkey on load).
- **Flight List Search/Filter:** Compact search input at the top of the Active Flights glassmorphic overlay filtering live by `callsign`, `hex`, `registration`, or `model`, displaying matched/total count when active (e.g. `14 / 182 Active Flights`).

---

## Acceptance Criteria
- `ModernRadar.Simulator` streams real live flights across West & East Turkey from `opendata.adsb.fi` every 5 seconds with zero API keys, and falls back to `api.adsb.lol` on error; `--mode mock` still runs the 10 offline İzmir flights.
- `RadarWorker` makes **zero** outbound HTTP requests during background discovery even when hundreds of aircraft appear; clicking an aircraft triggers ADSBDB fallback (if needed), route lookup, and Planespotters photos on demand.
- Flight list search filters live flights smoothly without breaking selection or map rendering.
- All `.NET` xUnit tests and Angular Vitest specs pass.
