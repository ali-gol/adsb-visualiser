---
name: local-dev-and-testing
description: >-
  Run ModernRadar locally without RTL-SDR hardware using ModernRadar.Simulator,
  ModernRadar.Host, ModernRadar.ConsoleClient, and ModernRadar.WebUI, and run
  safe targeted builds and unit tests. Use this skill when starting the app locally,
  testing changes end-to-end, debugging SignalR/TCP connectivity, or running builds and tests.
---

# Local Development & Testing Runbook

For architectural details see [Backend Deep Dive](../../docs/backend.md) and [Frontend Deep Dive](../../docs/frontend.md).

## 1. Run Full Stack Locally (Turkey Live Bridge or Offline Mock)

1. **Terminal 1 — Start `ModernRadar.Simulator` on `127.0.0.1:30003`:**
   ```powershell
   # Default: Turkey Live Bridge (opendata.adsb.fi primary + adsb.lol fallback, 5s interval)
   dotnet run --project ModernRadar.Simulator

   # Custom polling interval or disable Turkey bounds filter:
   dotnet run --project ModernRadar.Simulator -- --interval 5 --no-bounds-filter

   # Offline Mock Mode (10 simulated Izmir flights, zero internet required):
   dotnet run --project ModernRadar.Simulator -- --mode mock
   ```
2. **Terminal 2 — Start Unified Host + WebUI** (`http://localhost:5000`, works from any working directory):
   ```powershell
   dotnet run --project ModernRadar.Host
   # Custom port:
   dotnet run --project ModernRadar.Host -- --port 8080
   # Skip Angular rebuild during backend iteration:
   dotnet run --project ModernRadar.Host -p:BuildAngularUI=false
   ```
3. **Terminal 3 (Optional) — Angular Live Reload Dev Server** (`http://localhost:4200` with `/radarhub` proxy via `proxy.conf.json`):
   ```powershell
   Set-Location ModernRadar.WebUI
   npm start
   ```
4. **Terminal 4 (Optional) — Terminal Dashboard:**
   ```powershell
   dotnet run --project ModernRadar.ConsoleClient
   # Custom host URL:
   dotnet run --project ModernRadar.ConsoleClient -- --url http://localhost:8080/radarhub
   ```

## 2. Builds & Automated Tests

```powershell
# Full .NET build without rebuilding Angular / mutating wwwroot
dotnet build ModernRadar.slnx -p:BuildAngularUI=false

# Backend xUnit tests (parser, tracker, real SQLite enrichment, mocked online providers)
dotnet test ModernRadar.Tests/ModernRadar.Tests.csproj -p:BuildAngularUI=false

# Frontend Vitest unit tests & production build (outputs to ModernRadar.Host/wwwroot)
Set-Location ModernRadar.WebUI
npx ng test --watch=false
npm run build -- --configuration production
```

## 3. Verification Checklist

- **Simulator & Host:** Logs confirm TCP connection and 10 active aircraft (`4BA8CC`, `4B8429`, `4BC841`, `4BCC2A`, `4BA8C3`, `4690E2`, `4080AD`, `4D2007`, `4BB0E1`, `3C6444`).
- **Enrichment:** `4B8429` resolves to `TC-AAI` / `Boeing 737-800` / `Turkey (tr)`; `4D2007` resolves to `9H-WNK` / `Malta (mt)`; `THY001` resolves to `IST → JFK` (`Turkish Airlines`).
- **WebUI:** Map centers on İzmir (`38.42, 27.14`), markers rotate with heading, flight list cards select and pan smoothly, and sidebar renders local metadata/route immediately while photos load asynchronously.
