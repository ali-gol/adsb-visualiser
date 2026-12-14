---
name: release-and-publish
description: >-
  Build and publish self-contained single-file ModernRadar binaries with embedded
  Angular UI and SQLite databases, and understand or troubleshoot the GitHub Actions
  multi-platform release workflow. Use this skill when preparing releases, testing
  single-file/trimmed publishing, or modifying .github/workflows/main.yml or
  ModernRadar.Host.csproj publish targets.
---

# Release & Multi-Platform Publish Runbook

ModernRadar ships as self-contained single-file executables bundling the compiled Angular SPA (`wwwroot/`) alongside `BaseStation.sqb` and `StandingData.sqb`.

## 1. GitHub Actions Workflow (`.github/workflows/main.yml`)

Triggered manually via `workflow_dispatch`:
1. **`prepare-assets`:** Node 20 builds `ModernRadar.WebUI` (`npm ci && npm run build -- --configuration production`) into `ModernRadar.Host/wwwroot/` and uploads `compiled-wwwroot`.
2. **`build-and-release`:** Matrix over 6 RIDs (`win-x64`, `osx-x64`, `osx-arm64`, `linux-x64`, `linux-arm`, `linux-arm64`) downloads `compiled-wwwroot` and runs:
   ```bash
   dotnet publish -c Release -r <rid> --self-contained true -p:PublishSingleFile=true -p:BuildAngularUI=false -o ../publish/<rid>
   ```
   `ModernRadar.Host.csproj` honors `-p:BuildAngularUI=false`, skipping redundant Angular builds across all 6 runners.
3. **`create-release`:** Tags `v1.0.<github.run_number>` and attaches all 6 zip archives to a GitHub Release.

## 2. Local Single-File Publish Verification

```powershell
# 1. Build Angular production bundle
Set-Location ModernRadar.WebUI
npm ci
npm run build -- --configuration production

# 2. Publish self-contained single-file Host (reusing compiled wwwroot)
Set-Location ..\ModernRadar.Host
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:BuildAngularUI=false -o ..\publish\win-x64
```

## 3. Pre-Release Verification Checklist

1. **Trim & AOT Serialization Safety:** All SQLite access is pure ADO.NET (zero Dapper/EF Core), HTTP JSON parsing uses `JsonDocument`, and all SignalR DTOs/lists are registered in `ModernRadar.Host/Serialization/RadarJsonContext.cs`.
2. **Test Suites Green:** Run `dotnet test ModernRadar.Tests/ModernRadar.Tests.csproj -p:BuildAngularUI=false` and `cd ModernRadar.WebUI && npx ng test --watch=false`.
3. **Smoke Test Binary:** Run `ModernRadar.Simulator`, launch `publish/<rid>/ModernRadar.Host` from any directory (relative `.sqb` paths resolve via `AppContext.BaseDirectory`), open `http://localhost:5000`, and verify live markers, details, routes, and photos.
