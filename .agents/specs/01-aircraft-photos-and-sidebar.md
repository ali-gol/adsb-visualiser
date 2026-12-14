# Spec 01 — Aircraft Photos & Sidebar Experience

**Covers:** `PHOTO-01`, `PHOTO-02`, `PHOTO-03`, `PHOTO-04`, `PHOTO-05`, `PHOTO-06`, `UX-03`, `UX-05`

## Goals
1. Maximize real-world aircraft photo hit rate using free, no-API-key **Planespotters.net** online endpoints (no offline aircraft images).
2. Ensure selecting an aircraft renders instant local metadata/routes without stalling on external photo HTTP requests.
3. Eliminate carousel flicker/reset bugs, race conditions on rapid selection, broken image icons, and non-clickable flight list items.

## Backend Design

### 1. `IAircraftImageProvider` & `PlanespottersImageProvider`
- Introduce `IAircraftImageProvider` in `ModernRadar.Core/Interfaces/IAircraftImageProvider.cs`:
  - `Task<IReadOnlyList<string>> GetImagesAsync(string hex, string? registration, CancellationToken cancellationToken = default);`
- Refactor `PlanespottersImageProvider` (`ModernRadar.Infrastructure/ExternalServices/PlanespottersImageProvider.cs`) to implement `IAircraftImageProvider`:
  - **Lookup order:**
    1. Query `https://api.planespotters.net/pub/photos/hex/{Uri.EscapeDataString(cleanHex)}` first (identifies the airframe even when `BaseStation.sqb` lacks a registration or has an outdated tail number).
    2. If empty and a sanitized, non-empty `registration` is available, fall back to `https://api.planespotters.net/pub/photos/reg/{Uri.EscapeDataString(cleanReg)}`.
  - **Photo URL extraction:** Read `thumbnail_large.src` with fallback to `thumbnail.src`; ignore null/empty/whitespace URLs and deduplicate preserving order.
  - **Timeouts & Cancellation:** Configure `HttpClient.Timeout = TimeSpan.FromSeconds(4)` via DI (`AddHttpClient<IAircraftImageProvider, PlanespottersImageProvider>`) and forward `CancellationToken`.
  - **Caching (including negative/error caching):**
    - Cache key normalized by `hex` (`ps_images_hex_{HEX}`).
    - Non-empty photo list: cache for **6 hours**.
    - Empty (`200 OK` with `photos: []` or `404`): cache empty list for **15 minutes**.
    - `429 Too Many Requests` / transient HTTP / timeout / network errors: cache empty list for **2 minutes** to avoid hammering Planespotters or stalling offline clicks.

### 2. Non-Blocking `RadarHub` Photo Delivery
- Keep `RadarHub.GetAircraftDetails(string hex)` fast:
  - Perform local SQLite metadata enrichment + route lookup (and return already-cached `aircraft.ImageUrls` if present, without waiting on Planespotters).
  - Pass `Context.ConnectionAborted` to async calls.
  - Lookup aircraft case-insensitively (`StringComparison.OrdinalIgnoreCase`).
- Add `RadarHub.GetAircraftImages(string hex)` returning `Task<List<string>>`:
  - Calls `IAircraftImageProvider.GetImagesAsync(aircraft.Hex, aircraft.Registration, Context.ConnectionAborted)`.
  - Stores a new immutable-replaced `List<string>` reference on the tracked aircraft (thread-safe snapshot) and returns it.
- Register `List<string>` on `RadarJsonContext` (for trimming/AOT SignalR serialization).

## Frontend Design (`ModernRadar.WebUI`)

### 1. `RadarSignalrService`
- Add `getAircraftImages(hex: string): Promise<string[]>` invoking `GetAircraftImages` on `/radarhub`.
- Expand `Aircraft` interface to include enriched properties serialized by backend (`owner`, `countryIsoCode`, `registrationCountry`, `manufacturerName`).

### 2. `RadarMapComponent`
- **Race-condition protection:** Maintain a monotonic `selectionRequestId` counter (and check `this.selectedFlight?.hex === hex`). Ignore stale `getAircraftDetails` / `getAircraftImages` responses after switching aircraft or closing the sidebar.
- **Parallel non-blocking loading:**
  - `isLoadingDetails` tracks fast metadata/route load.
  - `isLoadingImages` tracks online photo load independently (`getAircraftImages(hex)` runs concurrently and only shows skeleton in the photo header).
- **Late callsign re-fetch (`ROUTE-03` integration):** When `UpdateAircraftList` populates `callsign` on `selectedFlight` for the first time (previously null/empty), automatically re-fetch `getAircraftDetails(hex)` to load the route.
- **Clickable Active Flight List (`UX-03`):** Add `(click)="selectAircraft(ac.hex)"`, `cursor-pointer`, active selection highlight border, and smooth map pan (`panTo`) when a list item is clicked.
- **Proper cleanup (`UX-05`):** Destroy Leaflet map (`this.map?.remove()`) and stop SignalR connection in `ngOnDestroy()`.

### 3. `AircraftDetailsSidebarComponent`
- **Fix 1s carousel reset (`PHOTO-05`):** In `ngOnChanges`, reset `currentImageIndex = 0` and failed-image tracking ONLY when `changes['aircraft']?.currentValue?.hex !== changes['aircraft']?.previousValue?.hex` (not on every 1-second reference update).
- **Independent photo loading state:** Accept `@Input() isLoadingImages = false` and `@Input() imageUrls: string[] = []` (merged with `details?.imageUrls`), so metadata/routes render immediately while photos load asynchronously.
- **Graceful image errors:** Track broken URLs via `(error)` handler on the carousel `<img>` and filter them out (falling back cleanly to the next valid photo or "No Imagery Available"). Add `(error)` hide fallback on country flag `<img>`.
- **Owner & Copy fixes:** Display `details?.owner || aircraft.owner` when distinct from airline, fix `'Unknown Destination'` typo, and use explicit `!= null` checks for `verticalSpeed` and `track` (so `0°` North heading renders).

## Acceptance Criteria
- Clicking an aircraft with no `BaseStation.sqb` entry still fetches photos by ICAO `hex`.
- Clicking an aircraft while offline displays local registration, model, country, and route in `< 50 ms` without hanging; photo header gracefully transitions to "No Imagery Available".
- Navigating to photo #2/#3 in the carousel stays on the selected photo across 1-second SignalR updates.
- Rapidly clicking Plane A → Plane B never displays Plane A's data in Plane B's sidebar.
- Clicking any card in the Active Flights list selects that aircraft and opens the sidebar.
