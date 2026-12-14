---
description: Angular 21 zoneless architecture, SignalR DTO sync, Leaflet, Tailwind CSS, XSS safety, and Vitest rules for ModernRadar.WebUI.
---

# ModernRadar — Angular 21 Frontend Rules

Applies to `ModernRadar.WebUI/`.

## 1. Angular 21 Zoneless Change Detection
- **`zone.js` is NOT installed.** Any state updated from SignalR callbacks, Promises, timers, or Leaflet events must use Angular Signals or call `this.cdr.detectChanges()`.
- Guard browser-only Leaflet and SignalR initialization with `isPlatformBrowser(platformId)`.

## 2. SignalR, Async Race Protection & Leaflet Discipline
- Keep `Aircraft` and `AircraftDetailsDto` in `src/app/services/radar-signalr.service.ts` synchronized (camelCase) with `ModernRadar.Core` / `RadarHub`.
- Fetch aircraft photos asynchronously via `getAircraftImages(hex)` in parallel with `getAircraftDetails(hex)` so local metadata/routes render immediately.
- Guard async selection calls with a monotonic request ID (`selectionRequestId`) so slow responses from previously selected aircraft are discarded.
- Always HTML-escape any aircraft string interpolated into Leaflet HTML (`buildTooltip`) to prevent DOM XSS.
- Use explicit null checks (`!= null`) instead of falsy checks for coordinates, altitude, speed, track (`0°` North), and vertical speed (`0 fpm`).
- In child components receiving `@Input() aircraft`, reset UI state (carousel index, image error sets) only when `aircraft?.hex` changes—not on 1-second reference updates.
- Clean up subscriptions, Leaflet maps (`this.map?.remove()`), and SignalR connections in `ngOnDestroy()`.

## 3. Styling, Formatting & Testing
- Use standalone components, strict TypeScript + strict Angular templates, Tailwind CSS v3 utilities, and Prettier formatting (`.prettierrc`: 2 spaces, single quotes, `printWidth: 100`).
- Handle `(error)` on all external images (photos, flags, airline logos) for clean offline degradation.
- Write Vitest specs for components/services and run `npx ng test --watch=false` before shipping changes.
