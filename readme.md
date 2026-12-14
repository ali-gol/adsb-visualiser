# ADSB Visualiser - ModernRadar

ModernRadar is a real-time Virtual Radar application that tracks air traffic using RTL-SDR hardware and `dump1090` (or `readsb`), with **offline-first local SQLite enrichment** (`BaseStation.sqb` and `StandingData.sqb`) and **optional free, no-API-key online fallbacks** (ADSBDB for unlisted airframes/routes and Planespotters.net for aircraft photos).

---
![Main Dashboard](./screenshot/ss1.jpg)

## Key Features

* **Offline-First Local Enrichment (Pure ADO.NET):** Resolves aircraft metadata, canonical commercial model names, country flags (all 201 ICAO registries), airlines, and flight routes in under 1 ms via local read-only SQLite databases (`BaseStation.sqb` and `StandingData.sqb`) with zero ORM dependencies.
* **On-Demand Free No-API-Key Online Fallbacks:** Background discovery uses local SQLite only (zero background HTTP bursts). When you click an aircraft, unlisted airframes/dynamic routes fall back to **ADSBDB** (`api.adsbdb.com`, configurable via `Enrichment:EnableOnlineFallback`) and photos load asynchronously from **Planespotters.net** (by ICAO Hex with Registration fallback).
* **Unified Full-Stack Host:** The Angular 21 frontend compiles directly into `ModernRadar.Host/wwwroot`, running as a single self-contained process.
* **Real-Time Tracking:** Processes BaseStation SBS-1 TCP streams (Port `30003`) asynchronously via `System.IO.Pipelines` and broadcasts snapshots over SignalR (`/radarhub`).
* **Rich Interactive Map:** Dark-mode Leaflet map centered on Turkey with keyless basemap switching (**Esri Dark Gray**, **OSM Dark**, **Satellite**), flight search/filter bar, heading-rotated neon aircraft markers, flight trails, clickable flight list, photo carousel, country flags, and airline logos.
* **Built-In Live Turkey Bridge & Offline Mock Simulator:** `ModernRadar.Simulator` defaults to **Turkey Live Bridge Mode**, polling keyless `opendata.adsb.fi` (`api.adsb.lol` fallback) across West & East Turkey every 5 seconds (configurable in `ModernRadar.Simulator/appsettings.json` or via CLI flags), plus `--mode mock` for 10 offline İzmir flights without internet or RTL-SDR hardware.

---

## Tech Stack

### Backend (.NET 10)
* **Framework:** ASP.NET Core 10 (SignalR, Background Services & Static File Hosting)
* **Data Access:** Pure ADO.NET (`Microsoft.Data.Sqlite` 10.x) — trim/single-file friendly, no ORM
* **Serialization:** Source-generated `System.Text.Json` (`RadarJsonContext`)
* **TCP Client:** Asynchronous `System.IO.Pipelines` Socket Listener (SBS-1 Port `30003`)
* **Testing:** xUnit (`ModernRadar.Tests`)

### Frontend (Angular 21)
* **Framework:** Angular 21 (standalone, zoneless)
* **Styling:** Tailwind CSS 3.4
* **Map Engine:** Leaflet 1.9 + Esri World Dark Gray Canvas / OSM Dark / Satellite (zero API keys)
* **Real-Time Client:** `@microsoft/signalr` 10.x
* **Testing:** Vitest 4 (`ng test`)

---

## Installation & Local Development

### Prerequisites
* [.NET 10 SDK](https://dotnet.microsoft.com/)
* [Node.js 20+ and npm](https://nodejs.org/) (for building `ModernRadar.WebUI`)
* RTL-SDR + `dump1090`/`readsb` (optional — use `ModernRadar.Simulator` for local development)

### Configuration (`ModernRadar.Host/appsettings.json`)
```json
{
  "Dump1090": {
    "IpAddress": "127.0.0.1",
    "Port": 30003,
    "StaleTimeoutSeconds": 60
  },
  "ConnectionStrings": {
    "BaseStationDb": "Data Source=BaseStation.sqb;Mode=ReadOnly",
    "StandingDataDb": "Data Source=StandingData.sqb;Mode=ReadOnly"
  },
  "Enrichment": {
    "EnableOnlineFallback": true,
    "OnlineTimeoutSeconds": 4
  }
}
```
Set `"EnableOnlineFallback": false` for strict air-gapped operation.

### Running Locally (Turkey Live Bridge or Offline Mock)
1. **Start `ModernRadar.Simulator`** (TCP `127.0.0.1:30003`):
   ```bash
   # Live Turkey flights via keyless opendata.adsb.fi (default 5s interval, configurable in ModernRadar.Simulator/appsettings.json)
   dotnet run --project ModernRadar.Simulator

   # Or offline mock flights around Izmir (no internet needed):
   dotnet run --project ModernRadar.Simulator -- --mode mock
   ```
2. **Start ModernRadar Host** (serves WebUI + SignalR on `http://localhost:5000`):
   ```bash
   dotnet run --project ModernRadar.Host
   # Optional custom port:
   dotnet run --project ModernRadar.Host -- --port 8080
   ```
3. **Optional — Start the Terminal Dashboard:**
   ```bash
   dotnet run --project ModernRadar.ConsoleClient
   ```
4. **Optional — Angular Dev Server with SignalR Proxy (`http://localhost:4200`):**
   ```bash
   cd ModernRadar.WebUI
   npm install
   npm start
   ```

### Running Tests
```bash
# Backend unit & SQLite integration tests (without rebuilding Angular)
dotnet test ModernRadar.slnx -p:BuildAngularUI=false

# Frontend Vitest unit tests
cd ModernRadar.WebUI
npm test -- --watch=false
```

---

## Developer
**Ali (TB3ARY)** - Amateur Radio Operator & Software Developer.
*Passionate about off-grid communications, RF technologies, and full-stack engineering.*
