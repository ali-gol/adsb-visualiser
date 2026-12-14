# Frontend Deep Dive (`ModernRadar.WebUI`)

`ModernRadar.WebUI` is an **Angular 21.2** zoneless standalone SPA styled with **Tailwind CSS 3.4**, rendering live air traffic on a **Leaflet 1.9** dark-mode map connected to `/radarhub` via **SignalR 10**.

---

## Tooling & Dev Proxy

- **Build Output (`angular.json`):** Compiles directly into `../ModernRadar.Host/wwwroot` (`outputPath: { base: "../ModernRadar.Host/wwwroot", browser: "" }`).
- **Dev Server Proxy (`proxy.conf.json`):** Configured on `ng serve` (`npm start`) to proxy `/radarhub` (with `"ws": true`) to `http://localhost:5000`.
- **Unit Tests:** Vitest 4 via `@angular/build:unit-test` (`npx ng test --watch=false`), with real specs in `aircraft-details-sidebar.component.spec.ts` and `radar-map.component.spec.ts`.

---

## Active Application Files

| File | Responsibility |
| :--- | :--- |
| `src/main.ts` | Bootstraps `AppComponent` with `appConfig`. |
| `src/app/app.component.{ts,html,css}` | Root shell (`<app-root>`) rendering full-viewport `<app-radar-map>`. |
| `src/app/services/radar-signalr.service.ts` | `Aircraft` & `AircraftDetailsDto` interfaces, SignalR `startConnection()`, `stopConnection()`, `aircraft$` stream, `getAircraftDetails(hex)`, and `getAircraftImages(hex)`. |
| `src/app/components/radar-map/radar-map.component.{ts,html,css}` | Leaflet map centered on Turkey (`[39.0, 35.2]`, zoom `6`) with keyless basemap switcher (**Esri World Dark Gray Canvas**, **OSM Dark**, **Esri Satellite**), flight search/filter bar (callsign/reg/hex/model), heading-rotated neon SVG markers (amber highlight when selected), 50-point trails with airspace-wrap guard, HTML-escaped dark popups (XSS-safe), clickable active flight list with map pan, race-guarded parallel details/photo loading, late `MSG,1` callsign re-fetch, and full `ngOnDestroy` cleanup. |
| `src/app/components/aircraft-details-sidebar/aircraft-details-sidebar.component.ts` | Slide-over sidebar (`w-96`) with non-blocking photo carousel (`isLoadingImages` independent of `isLoadingDetails`), hex-scoped reset (no 1s flicker), broken image/flag/logo `(error)` fallbacks, `details.airlineLogo` binding, operator display, and null-safe `0°` track / `0 fpm` rendering. |
