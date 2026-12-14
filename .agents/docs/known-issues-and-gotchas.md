# Remaining Operational Notes & Invariants

Most bugs identified in the initial audit (Specs 01–04) have been fixed. Keep these remaining invariants and operational constraints in mind on future tasks.

---

## Core Invariants ("Do Not Break")

1. **`BaseStation.sqb` Quoted `ModeS` & Dirty Columns:**
   - The committed `BaseStation.sqb` contains 115,671 single-quoted `ModeS` keys (`'4B8429'`) and 44,749+ dirty `Registration`/`ICAOTypeCode`/`RegisteredOwners` values (`'9H-WNK'`, `''`, `` `` ``).
   - Always keep the indexed `WHERE ModeS IN (@Hex, @QuotedHex)` predicate and `SqliteConnectionHelper.SanitizeDbField(...)` sanitization.
2. **SignalR Source-Generated Serialization (`RadarJsonContext`):**
   - Every CLR type returned by or pushed through `RadarHub` must be annotated with `[JsonSerializable(typeof(...))]` in `ModernRadar.Host/Serialization/RadarJsonContext.cs` for single-file / trimmed publishing.
3. **Zero ORM Policy:**
   - All SQLite access (`BaseStationSqbProvider`, `StandingDataSqbRouteProvider`) uses pure ADO.NET (`Microsoft.Data.Sqlite`) so `PublishTrimmed=true` stays safe. Do not reintroduce reflection-based ORMs (Dapper / EF Core).
4. **Angular 21 Zoneless Change Detection:**
   - `zone.js` is not installed. Always use Angular Signals or explicit `ChangeDetectorRef.detectChanges()` for async SignalR/Leaflet callbacks.
5. **Conditional MSBuild Angular Builds:**
   - `ModernRadar.Host.csproj` honors `-p:BuildAngularUI=false` (default `true`). Use `-p:BuildAngularUI=false` during backend-only builds/tests and CI publish jobs to avoid mutating `ModernRadar.Host/wwwroot/`.

---

## Remaining Limitations / Future Enhancement Opportunities

1. **Map Tiles & UI Icons When Strictly Offline:**
   - Core aircraft tracking, country resolution, registration/model, and route lookups work 100% offline (`Enrichment:EnableOnlineFallback = false`).
   - However, Leaflet basemap tiles (`server.arcgisonline.com` / `tile.openstreetmap.org`), country flags (`flagcdn.com`), airline logos (`pics.avs.io`), and aircraft photos (`api.planespotters.net`) are fetched online (all keyless); all degrade cleanly without crashing when offline. Bundling local map tiles or SVG flags would be needed for full visual air-gapping.
2. **Multi-Stop Routes (`RouteStop`):**
   - `StandingData.sqb` contains 33,863 multi-leg routes in `RouteStop` which are not yet rendered as multi-hop itineraries in the sidebar.
3. **Upstream NuGet Advisories:**
   - `SQLitePCLRaw.lib.e_sqlite3 2.1.11` (`GHSA-2m69-gcr7-jv3q`) is pulled transitively by `Microsoft.Data.Sqlite 10.0.x` until Microsoft ships a package line targeting `SQLitePCLRaw` 3.x.
   - `Microsoft.AspNetCore.SignalR.Client` in `ModernRadar.ConsoleClient` should be bumped to `10.0.13+` (`GHSA-334f-vvp4-7g6p`) when available on configured NuGet feeds.
4. **Leaflet CommonJS Warning:**
   - Angular production builds emit a benign warning that `leaflet` is CommonJS (`allowedCommonJsDependencies` can be added to `angular.json` if desired).
