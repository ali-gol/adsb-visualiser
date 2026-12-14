# Local SQLite Databases (`BaseStation.sqb` & `StandingData.sqb`)

ModernRadar commits two Virtual Radar Server (VRS) SQLite databases directly under `ModernRadar.Host/` and copies them to the build/publish output (`PreserveNewest`):

- `ModernRadar.Host/BaseStation.sqb` (~49.2 MB) — ICAO Mode-S hex → aircraft registration, type code, owner.
- `ModernRadar.Host/StandingData.sqb` (~31.1 MB) — ICAO Mode-S country bitmasks, aircraft models/manufacturers, airlines, airports, and flight routes.

Both are opened strictly read-only (`Mode=ReadOnly`) via `Microsoft.Data.Sqlite`. **Never write to or mutate these `.sqb` files at runtime.**

---

## 1. `BaseStation.sqb`

### Schema & Indexes
Single table `Aircraft` (**529,687 rows**):
```sql
CREATE TABLE Aircraft(
    ModeS CHAR(6) UNIQUE PRIMARY KEY,
    Registration,
    ICAOTypeCode,
    OperatorFlagCode,
    Manufacturer,
    Type,
    RegisteredOwners
);
CREATE INDEX ix_aircraft_registration ON Aircraft(Registration);
```

### CRITICAL Data Quirks (Verified Against Committed File)
1. **Literal Single Quotes Around `ModeS`:**
   Rows in the committed `BaseStation.sqb` store `ModeS` with **embedded single quotes**, e.g. `'4B8429'` instead of `4B8429`!
   Sample verified rows:
   - `("'000001'", 'SP-FGR', 'AN2', "''", 'SHIJIAZHUANG', 'Antonov 2', 'Private')`
   - `("'4B8429'", 'TC-AAI', 'B738', 'PGT', 'BOEING', 'Boeing 737NG 82R/W', 'Pegasus Airlines')`
   - Empty/missing values are sometimes stored as literal `''` or `` `` `` rather than `NULL` or empty string!
2. **Consequence for Queries:**
   - A naive `WHERE ModeS = @Hex` returns **0 rows** for the committed database!
   - `BaseStationSqbProvider` currently uses:
     ```sql
     SELECT Registration, ICAOTypeCode, RegisteredOwners AS AirlineName
     FROM Aircraft
     WHERE TRIM(REPLACE(ModeS, '''', '')) = @Hex
     ```
   - **Performance Note:** Wrapping `ModeS` in `TRIM(REPLACE(...))` disables primary-key index lookup (full scan over 529k rows on every cache miss). If optimizing this query, match **both** formats so the PK index is used while staying compatible with standard unquoted VRS databases:
     ```sql
     WHERE ModeS = @Hex OR ModeS = '''' || @Hex || ''''
     ```
   - **Available Unused Columns:** `OperatorFlagCode`, `Manufacturer`, and `Type` also exist directly in `BaseStation.sqb` if needed in the future.

---

## 2. `StandingData.sqb`

Standard Virtual Radar Server standing-data database (**15 domain tables**).

### Active Tables Queried by ModernRadar

#### A. Country Resolution (`CodeBlock` + `Country`)
```sql
-- CodeBlock: 811 rows
CREATE TABLE [CodeBlock] (
    [CodeBlockId]        INTEGER PRIMARY KEY AUTOINCREMENT,
    [CountryId]          BIGINT NULL,
    [BitMask]            INT NOT NULL,
    [SignificantBitMask] INT NOT NULL,
    [IsMilitary]         BIT NOT NULL,
    FOREIGN KEY([CountryId]) REFERENCES [Country]([CountryId])
);

-- Country: 240 rows | UNIQUE INDEX IX_Country_Name ON Country(Name)
CREATE TABLE [Country] (
    [CountryId] INTEGER PRIMARY KEY AUTOINCREMENT,
    [Name]      NVARCHAR(80) COLLATE NOCASE NOT NULL
);
```
**Active Query (`BaseStationSqbProvider.FetchRegistrationCountryAsync`):**
```sql
SELECT c.Name AS CountryName
FROM CodeBlock cb
JOIN Country c ON cb.CountryId = c.CountryId
WHERE (@ModeSInt & cb.SignificantBitMask) = cb.BitMask
ORDER BY cb.SignificantBitMask DESC
LIMIT 1
```
- `@ModeSInt` is the 24-bit hex parsed as `int` (`NumberStyles.HexNumber`).
- Ordering by `SignificantBitMask DESC` selects the most specific allocation block (e.g., `4B8429` → `('Turkey', 4947968, 16744448, IsMilitary=0)`).
- Notice `CodeBlock.IsMilitary` is available in the database (not yet surfaced in UI/DTO).

#### B. Full Aircraft Model Resolution (`AircraftType`, `AircraftTypeModel`, `Model`, `Manufacturer`)
```sql
-- AircraftType: 2,860 rows | INDEX IX_AircraftType_Icao ON AircraftType(Icao)
CREATE TABLE [AircraftType] (
    [AircraftTypeId]    INTEGER PRIMARY KEY AUTOINCREMENT,
    [Icao]              NVARCHAR(20) COLLATE NOCASE NOT NULL,
    [WakeTurbulenceId]  BIGINT NOT NULL,
    [SpeciesId]         BIGINT NOT NULL,
    [EngineTypeId]      BIGINT NOT NULL,
    [EnginePlacementId] BIGINT NOT NULL,
    [Engines]           NVARCHAR(10) COLLATE NOCASE NULL
);

-- AircraftTypeModel: 7,610 rows | INDEX IX_AircraftTypeModel_AircraftType ON AircraftTypeModel(AircraftTypeId)
CREATE TABLE [AircraftTypeModel] (
    [AircraftTypeModelId] INTEGER PRIMARY KEY AUTOINCREMENT,
    [AircraftTypeId]      BIGINT NOT NULL,
    [ModelId]             BIGINT NOT NULL
);

-- Model: 10,965 rows | UNIQUE INDEX IX_Model_Name ON Model(ManufacturerId, Name)
CREATE TABLE [Model] (
    [ModelId]        INTEGER PRIMARY KEY AUTOINCREMENT,
    [Name]           NVARCHAR(80) COLLATE NOCASE NOT NULL,
    [ManufacturerId] BIGINT NULL
);

-- Manufacturer: 1,655 rows | UNIQUE INDEX IX_Manufactuer_Name ON Manufacturer(Name)
CREATE TABLE [Manufacturer] (
    [ManufacturerId] INTEGER PRIMARY KEY AUTOINCREMENT,
    [Name]           NVARCHAR(80) COLLATE NOCASE NOT NULL
);
```
**Active Query (`BaseStationSqbProvider.FetchFullModelNameAsync`):**
```sql
SELECT m.Name AS ModelName, man.Name AS ManufacturerName
FROM AircraftType at
JOIN AircraftTypeModel atm ON at.AircraftTypeId = atm.AircraftTypeId
JOIN Model m ON atm.ModelId = m.ModelId
LEFT JOIN Manufacturer man ON m.ManufacturerId = man.ManufacturerId
WHERE at.Icao = @IcaoTypeCode
LIMIT 1
```
- Note: Because `AircraftType` maps 1-to-many to `Model` (e.g. `B738` maps to multiple Boeing 737-800 variants), `LIMIT 1` without `ORDER BY` returns an arbitrary variant (currently `'Boeing 737-800 BBJ2'` for `B738`).

#### C. Flight Route & Airline Resolution (`Route`, `Airport`, `Operator`)
```sql
-- Route: 604,981 rows | UNIQUE INDEX IX_Route_Callsign ON Route(Callsign)
CREATE TABLE [Route] (
    [RouteId]       INTEGER PRIMARY KEY AUTOINCREMENT,
    [Callsign]      VARCHAR(8) COLLATE NOCASE NOT NULL,
    [OperatorId]    BIGINT NOT NULL,
    [FlightNumber]  NVARCHAR(8) COLLATE NOCASE NULL,
    [FromAirportId] BIGINT NOT NULL,
    [ToAirportId]   BIGINT NOT NULL
);

-- Airport: 3,776 rows | INDEX IX_Airport_Iata, IX_Airport_Icao
CREATE TABLE [Airport] (
    [AirportId] INTEGER PRIMARY KEY AUTOINCREMENT,
    [Icao]      CHAR(4) COLLATE NOCASE NULL,
    [Iata]      CHAR(3) COLLATE NOCASE NULL,
    [Name]      NVARCHAR(80) COLLATE NOCASE NOT NULL,
    [Location]  NVARCHAR(80) COLLATE NOCASE NOT NULL,
    [CountryId] BIGINT NOT NULL,
    [Latitude]  DOUBLE NULL,
    [Longitude] DOUBLE NULL,
    [Altitude]  INTEGER NULL
);

-- Operator: 1,779 rows | INDEX IX_Operator_Iata, IX_Operator_Icao
CREATE TABLE [Operator] (
    [OperatorId]               INTEGER PRIMARY KEY AUTOINCREMENT,
    [Icao]                     CHAR(3) COLLATE NOCASE NULL,
    [Iata]                     CHAR(2) COLLATE NOCASE NULL,
    [Name]                     NVARCHAR(80) COLLATE NOCASE NOT NULL,
    [PositioningFlightPattern] VARCHAR(50) NULL,
    [CharterFlightPattern]     VARCHAR(50) NULL
);
```
**Active Query (`StandingDataSqbRouteProvider.GetRouteAsync` via Dapper):**
```sql
SELECT
    origin.Iata AS OriginIata, origin.Name AS OriginName,
    dest.Iata AS DestinationIata, dest.Name AS DestinationName,
    op.Name AS AirlineName, op.Icao AS AirlineIcao, op.Iata AS AirlineIata
FROM Route r
INNER JOIN Airport origin ON origin.AirportId = r.FromAirportId
INNER JOIN Airport dest ON dest.AirportId = r.ToAirportId
LEFT JOIN Operator op ON op.OperatorId = r.OperatorId
WHERE r.Callsign = @Callsign
LIMIT 1
```
- Uses `IX_Route_Callsign` (fast unique index lookup).
- Notice `Airport.Latitude` / `Airport.Longitude` and `RouteStop` (38,670 rows for multi-leg flights) are already present in `StandingData.sqb` if route polylines or multi-stop features are added later.

### Additional Unused Tables in `StandingData.sqb`
- `RouteStop` (38,670 rows) — intermediate stops (`SequenceNo`, `RouteId`, `AirportId`).
- `Species` (7 rows) — Landplane, Helicopter, Tiltwing, etc.
- `WakeTurbulence` (4 rows) — None, Light, Medium, Heavy.
- `EngineType` (6 rows) — Piston, Turbo, Jet, Electric, etc.
- `EnginePlacement` (6 rows) — Wing, Tail, Nose, etc.
- `DatabaseVersion` (1 row) — metadata version & timestamp.
