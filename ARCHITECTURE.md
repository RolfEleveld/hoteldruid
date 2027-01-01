# HotelDruid System Architecture

**Date**: 2026-12-29  
**Status**: Implemented on the `blazor` branch  
**Version**: 4.10.12

---

## Executive Summary

This document records the architectural decisions for HotelDruid: a Blazor WASM desk, an ASP.NET Core API, and a file-based key-value store with immutable ledger tracking. HotelDruid uses only individual files for storage and never a database.

**Key Principles:**
- Explicit data storage (no computed defaults)
- Immutable audit trail via ledger
- Self-healing indexes
- Simple, robust concurrency via in-memory mutexes
- Scalable naming scheme using GUID-base32
- Optional add-ons beside the hotel API: personal access tokens, and channel components. A plain hotel runs without those components. Booking.com, Google Hotels, Expedia, Airbnb, the hotel website, and a custom API each add the components they need.

---

## 1. Concurrency Strategy

### In-Process, In-Memory Mutex (SemaphoreSlim)

**Decision**: No file locks. Single-process coordination via `SemaphoreSlim`.

**Rationale:**
- The API is the single gateway for all data mutations
- All concurrent requests are handled by ASP.NET Core's thread pool
- SemaphoreSlim serializes writes per-collection
- Atomic file operations (temp → rename) guarantee safety even if process crashes
- No distributed locking complexity needed for local/single-server deployment

**Implementation:**
```csharp
private readonly Dictionary<string, SemaphoreSlim> _collectionLocks
    = new Dictionary<string, SemaphoreSlim>();

// When writing:
using (await _locks.GetOrAdd(collectionName, _ => new SemaphoreSlim(1)).WaitAsync())
{
    var tempPath = filePath + ".tmp";
    await File.WriteAllTextAsync(tempPath, json);
    File.Move(tempPath, filePath, overwrite: true);  // Atomic
}
```

**Guarantees:**
- ✅ No partial writes (temp file ensures atomicity)
- ✅ No race conditions (SemaphoreSlim serializes per-collection)
- ✅ Safe concurrent reads (no lock required)
- ✅ Single-threaded semantics for writes

More than one desk does not add a lock across machines. Each process still locks only its own files. The publisher orders the records. That channel is section 26.

---

## 2. Identity & Naming Scheme

### GUID-Base32 for Static Assets

**Decision**: Use GUID converted to base32 as file identifiers.

**Why Base32:**
- 32 uniqueness per 5 bits (A-Z, 2-7)
- URL-safe (RFC 4648)
- Compact: 26 characters per GUID
- No special escaping needed

**Implementation:** `IdGenerator.GenerateId` encodes the 16 GUID bytes as RFC 4648 base32 and stores the result in lowercase. `IdGenerator.IsValidId` accepts exactly 26 characters from `a-z` and `2-7`.

**Example IDs:**
- `a1b2c3d4e5f6g7h8i9j0k1lmno` (26 chars, unique, URL-safe)

---

## 3. Storage Model: Two Layers

HotelDruid uses only individual files for storage and never a database. Each collection is a folder of JSON files under the data root.

### Layer 1: Mutable State (Current Configuration)

**Collections** (directories under `data/collections/`):
- `rooms/` — current room definitions
- `tariffs/` — current room-rate tariffs
- `clients/` — current guest records
- `contract_templates/` — contract and email templates
- `system_configuration/` — application configuration
- `bookings/` — current booking state

**Structure:**
```
data/
  collections/
    rooms/
      _index.json                      ← Human-readable mapping
      _cache.json                      ← Derived v2 read cache
      a1b2c3d4e5f6g7h8i9j0k1lmno.json  ← GUID-base32 data file
      b2c3d4e5f6g7h8i9j0k1lmnopq.json
```

**Index file** (`_index.json`):
```json
{
  "_metadata": {
    "version": "1",
    "lastRebuilt": "2025-12-14T10:00:00Z",
    "collectionName": "rooms"
  },
  "Room-1": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "Room-2": "b2c3d4e5f6g7h8i9j0k1lmnopq",
  "Standard-Double": "c3d4e5f6g7h8i9j0k1lmnopqr"
}
```

**Index Characteristics:**
- ✅ Maps human-readable names to GUID-base32 filenames
- ✅ Allows quick lookup without scanning all files
- ✅ Can be **rebuilt on-demand** by scanning data files (self-healing)
- ✅ Updated atomically whenever a new asset is created/renamed

**Data file** (e.g., `a1b2c3d4e5f6g7h8i9j0k1lmno.json`):
```json
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "name": "Room-1",
  "capacity": 2,
  "pricePerNight": 50,
  "roomType": "Standard"
}
```

### Layer 2: Immutable Ledger (Transaction History)

**Collections** (time-partitioned):
- `ledger/` — global financial ledger. Booking payments, deposits, and refunds are journals here.
- `bookings/{bookingId}/_ledger_index.json` — ledger entry ids for one booking

**Ledger Structure:**
```
data/
  ledger/
    2025/
      12/
        14/
          _snapshot.json              ← State at 2025-12-14T00:00:00Z
          _seq_001.json               ← Transaction #1
          _seq_002.json               ← Transaction #2
          _seq_003.json               ← Transaction #3
        15/
          _snapshot.json              ← State at 2025-12-15T00:00:00Z
          _seq_001.json
```

**Daily Snapshot** (`_snapshot.json`):
```json
{
  "date": "2025-12-14",
  "timestamp": "2025-12-14T00:00:00Z",
  "entries": [
    {
      "id": "ledger_entry_001",
      "type": "booking_offer",
      "bookingId": "B001",
      "charges": 180.00,
      "status": "confirmed"
    }
  ],
  "totalDayBalance": 1250.00,
  "sequenceAt": 0
}
```

**Incremental Sequence Entry** (`_seq_001.json`):
```json
{
  "sequence": 1,
  "timestamp": "2025-12-14T10:30:45Z",
  "type": "payment",
  "bookingId": "B001",
  "amount": 180.00,
  "method": "card",
  "status": "completed",
  "createdBy": "staff@hotel.com"
}
```

**Ledger Characteristics:**
- ✅ **Append-only**: Never updated or deleted
- ✅ **Timestamped**: Every entry has exact time
- ✅ **Immutable snapshots**: Daily state captured
- ✅ **Incremental sequences**: Only changes since snapshot
- ✅ **Self-documenting**: Full context captured (rates, guest info, charges at time of transaction)
- ✅ **Efficient**: Load snapshot + apply N sequences instead of 10K+ entries

A large collection also keeps a derived `_cache.json` (version 2) beside the entity files. The cache stores the documents and a stamp of each file's length and write time. A cold list read uses that cache when the stamps still match. A missing, stale, or unreadable cache is rebuilt from the individual files. Those files stay the source of truth. A ledger day keeps `_snapshot.json` beside the `_seq_*.json` lines. A cold day read loads the snapshot and then the later sequence files.

---

## 4. Explicit Data Storage (No Computed Defaults)

### Principle: Store Everything, Omit Only Empty/Zero Values

**Decision**: Persist all non-empty values. No defaults computed at read time.

**Rationale:**
- Historical accuracy: old records retain the values they were created with
- Rate changes don't retroactively alter old bookings
- Audit trail: exactly what was set when
- No surprises from changing defaults

**Example:**

```json
// ✅ CORRECT: Store what was explicitly set
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "name": "Room-1",
  "capacity": 2,
  "pricePerNight": 50,      // ← Explicit even if it matches config default
  "roomType": "Standard",
  "amenities": []            // ← Can omit empty arrays
}

// ❌ WRONG: Don't omit defaults and apply them at read time
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "name": "Room-1",
  "capacity": 2
  // Missing pricePerNight — will be filled later (bad!)
}
```

**Rules:**
- Store every field that has a non-default value
- Omit only: empty strings, empty arrays/objects, zero for numeric where truly optional
- If a client sends a value, even if it matches default, persist it

**Ledger Storage:**
- All snapshot fields are explicit (no defaults computed)
- Captures exact state at time of transaction

---

## 5. Storage Schema: Rooms (First Implementation)

### Room Model

**API Shape** (what clients work with):
```csharp
public class Room
{
    public string Id { get; set; }              // GUID-base32
    public string Name { get; set; }            // e.g., "Room-1"
    public int Capacity { get; set; }           // e.g., 2
    public string RoomType { get; set; }        // e.g., "Standard", "Deluxe"
    public decimal PricePerNight { get; set; }  // e.g., 50.00
    public List<string> Amenities { get; set; } // e.g., ["WiFi", "AC"]
    public bool IsAvailable { get; set; }       // e.g., true
}
```

**Storage Shape** (`rooms/{id}.json`):
```json
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "name": "Room-1",
  "capacity": 2,
  "roomType": "Standard",
  "pricePerNight": 50,
  "amenities": ["WiFi", "AC"],
  "isAvailable": true
}
```

**Index** (`rooms/_index.json`):
```json
{
  "_metadata": {
    "version": "1",
    "lastRebuilt": "2025-12-14T10:00:00Z"
  },
  "Room-1": "a1b2c3d4e5f6g7h8i9j0k1lmno",
  "Room-2": "b2c3d4e5f6g7h8i9j0k1lmnopq"
}
```

---

## 6. Ledger Schema: Booking Offer

### Immutable Ledger Entry (Booking Offer)

**Purpose**: Capture all relevant data at the moment an offer is created.

**Structure:**
```json
{
  "id": "ledger_20251214_001",
  "entryType": "booking_offer",
  "timestamp": "2025-12-14T10:30:00Z",
  "createdBy": "staff@hotel.com",
  "status": "confirmed",

  "bookingId": "B001",
  "guestId": "G001",
  "roomId": "R001",

  "booking": {
    "checkIn": "2025-12-20",
    "checkOut": "2025-12-23",
    "nights": 3,
    "guestName": "John Doe",
    "guestEmail": "john@example.com",
    "specialRequests": "Late checkout"
  },

  "rateAtTime": {
    "pricePerNight": 50.00,
    "roomType": "Standard",
    "cancellationPolicy": "Free until 7 days before",
    "taxRates": {"VAT": 0.15}
  },

  "charges": {
    "roomCharges": 150.00,
    "taxAmount": 22.50,
    "discount": 0,
    "total": 172.50,
    "breakdown": {
      "room_3_nights": 150.00,
      "VAT_15%": 22.50
    }
  },

  "guestSnapshot": {
    "name": "John Doe",
    "email": "john@example.com",
    "phone": "+1-555-1234",
    "address": "123 Main St"
  },

  "notes": "Standard booking"
}
```

**Characteristics:**
- ✅ Captures exact rate at time of offer
- ✅ Records guest info as it was
- ✅ Shows calculated charges
- ✅ Immutable and timestamped
- ✅ Allows historical accuracy (old bookings show old rates)

---

## 7. Solution Structure

### Project/Folder Overview

```mermaid
graph TD
  A[HotelDruid.slnx]
  subgraph src
    B[HotelDruid.Api]
    C[HotelDruid.Client]
    D[HotelDruid.Shared]
    M[HotelDruid.Manager]
    P[HotelDruid.Pat]
  end
  subgraph channels [components/channels]
    CH[HotelDruid.Channels]
    AG[HotelDruid.Channels.Agent]
    HC[HotelDruid.Channels.Host.Core]
    OX[HotelDruid.Channels.OtaXml]
    BC[HotelDruid.Channels.BookingCom]
    GO[HotelDruid.Channels.Google]
    EX[HotelDruid.Channels.Expedia]
    AB[HotelDruid.Channels.Airbnb]
    WS[HotelDruid.Channels.Website]
    HO[HotelDruid.Channels.Host]
  end
  subgraph extensions [components/extensions]
    SS[HotelDruid.Extensions.SecureStorage]
    TL[HotelDruid.Extensions.Tls]
  end
  subgraph tools
    E[HotelDruid.Migration]
  end
  subgraph tests
    F[HotelDruid.Api.Tests]
    G[HotelDruid.Client.Tests]
    H[HotelDruid.Migration.Tests]
    MT[HotelDruid.Manager.Tests]
    MCP[HotelDruid.Mcp.Tests]
    PT[HotelDruid.Pat.Tests]
    CT[HotelDruid.Channels.Tests]
    HT[HotelDruid.Channels.Host.Tests]
    PW[HotelDruid.Playwright.Tests]
  end
  A --> B
  A --> C
  A --> D
  A --> M
  A --> P
  A --> CH
  A --> AG
  A --> HC
  A --> OX
  A --> BC
  A --> GO
  A --> EX
  A --> AB
  A --> WS
  A --> HO
  A --> SS
  A --> TL
  A --> E
  A --> F
  A --> G
  A --> H
  A --> MT
  A --> MCP
  A --> PT
  A --> CT
  A --> HT
  A --> PW
  B --> D
  B --> CH
  B --> SS
  B --> TL
  C --> D
  CH --> AG
  HO --> HC
  HO --> OX
  HO --> BC
  HO --> GO
  HO --> EX
  HO --> AB
  HO --> WS
  TL --> SS
  F --> B
  G --> C
  H --> E
  MT --> M
  MCP --> B
  PT --> P
  CT --> CH
  HT --> HO
  PW --> B
```

The project map above is the solution layout. `HotelDruid.slnx` lists the `src`, `components`, and `tests` projects. `HotelDruid.Migration`, `HotelDruid.Migration.Tests`, and the other tools sit beside that solution. Channel connectors live in `components/channels`. Secure storage and TLS live in `components/extensions`. The component and connectivity map, including optional add-ons and TLS, is in [17.1 Component and connectivity map](#171-component-and-connectivity-map).

---

## 8. Call Hierarchy and Repository Groups

```mermaid
classDiagram
  class FileKeyValueStore
  class IdGenerator
  class IRoomRepository
  class ILedgerRepository
  class IBookingLedgerIndexRepository
  class RoomRepository
  class LedgerRepository
  class BookingLedgerIndexRepository
  FileKeyValueStore <|-- RoomRepository
  FileKeyValueStore <|-- LedgerRepository
  IRoomRepository <|-- RoomRepository
  ILedgerRepository <|-- LedgerRepository
  IBookingLedgerIndexRepository <|-- BookingLedgerIndexRepository
  IdGenerator ..> FileKeyValueStore : GUIDs
  RoomRepository --> IRoomRepository
  LedgerRepository --> ILedgerRepository
  BookingLedgerIndexRepository --> IBookingLedgerIndexRepository
```

---

## 9. Entity/DTO Hierarchy

```mermaid
classDiagram
  class ClientDto
  class BookingDto
  class BookingCostDto
  class BookingGuestDto
  class CancelledBookingDto
  class ExpenseDto
  class MoneyHistoryDto
  class RoomDto
  class MessageDto
  class ContractTemplateDto
  class ExternalIntegrationDto
  class SessionDto
  BookingDto --> ClientDto : clientId
  BookingDto --> RoomDto : roomId
  BookingCostDto --> BookingDto : bookingId
  BookingGuestDto --> BookingDto : bookingId
  BookingGuestDto --> ClientDto : clientId
  CancelledBookingDto --> ClientDto : clientId
  CancelledBookingDto --> RoomDto : roomId
  ExpenseDto --> SessionDto : createdBy
  MoneyHistoryDto --> SessionDto : createdBy
```

---

## 10. Booking Transaction Tracking

Payments, deposits, and refunds are journals in the global ledger. The booking finance list is a read-only projection of those journals. There is no second book under `bookings/{bookingId}_transactions/`.

A journal is two balanced lines that share a `journalId`. `BookingTransactionProjection` keeps lines whose source type is `booking-transaction`, collapses each journal to one event, and numbers those events 1..n by timestamp. `appliedTo` and `createdBy` are stored on the ledger line and returned on the projected row.

```
data/
  ledger/{year}/{month}/{day}/_seq_NNN.json   ← both sides of the journal
  bookings/{bookingId}/_ledger_index.json     ← debit line ids for this booking
```

When the index file exists, the list reads those entry ids. Otherwise it scans the booking date range with `GetEntriesForBookingAsync`. `GET` and `POST /api/bookings/{year}/{id}/transactions` still serve the finance page. POST writes only the ledger, then appends the debit line id to the index.

**Characteristics:**
- One ledger journal per payment, deposit, or refund
- The finance list shows one row per journal, numbered 1..n
- Applied-to and created-by round-trip through the ledger line
- The booking ledger index avoids scanning every day once it has been written

---

## 11. Repository Interface Design

### IAssetRepository<T> (Static Assets)

Used for: Rooms, Tariffs, Guests, Templates, Settings

```csharp
public interface IAssetRepository<T> where T : class
{
    // Lookup by human-readable name (via index)
    Task<T> GetByNameAsync(string name);

    // Lookup by GUID-base32 ID (direct file access)
    Task<T> GetByIdAsync(string id);

    // Create new asset (auto-generates GUID, updates index)
    Task<string> CreateAsync(string name, T data);

    // Update existing asset
    Task UpdateAsync(string id, T data);

    // List all assets
    Task<List<T>> ListAsync();

    // Rebuild index from data files
    Task RebuildIndexAsync();

    // Get raw index for introspection
    Task<Dictionary<string, string>> GetIndexAsync();
}
```

### ILedgerRepository (Transaction History)

```csharp
public interface ILedgerRepository
{
    // Get daily snapshot
    Task<LedgerSnapshot> GetSnapshotAsync(DateTime date);

    // Store daily snapshot
    Task SaveSnapshotAsync(DateTime date, LedgerSnapshot snapshot);

    // Append entry (auto-assigns sequence)
    Task<LedgerEntry> AppendEntryAsync(DateTime date, LedgerEntry entry);

    // Query incremental entries
    Task<List<LedgerEntry>> GetEntriesSinceSequenceAsync(DateTime date, int fromSequence);

    // Get all entries for a day
    Task<List<LedgerEntry>> GetEntriesForDateAsync(DateTime date);

    // Get all entries for a booking across date range
    Task<List<LedgerEntry>> GetEntriesForBookingAsync(
        string bookingId, DateTime from, DateTime to);

    // Consolidate snapshot + sequences into single view
    Task<List<LedgerEntry>> GetConsolidatedAsync(DateTime date);
}
```

### IBookingLedgerIndexRepository

```csharp
public interface IBookingLedgerIndexRepository
{
    // Null until the first read has recorded this booking
    Task<List<string>?> ReadIfPresentAsync(string bookingId);

    // First read stores every existing line id; later reads return that list
    Task<List<string>> GetOrBuildAsync(string bookingId, Func<Task<IReadOnlyList<string>>> build);

    // A new journal is added only after the index file exists
    Task AppendIfPresentAsync(string bookingId, IReadOnlyCollection<string> entryIds);
}
```

The per-booking transaction list is `BookingTransactionProjection`, not a repository. It groups the indexed ledger lines by journal and assigns the sequence the finance page sorts and selects on.

---

## 12. Implementation Phases

### Phase 1A: Core Storage Layer

**Deliverable**: Generic file-based KV store with concurrency

**Components:**
1. `FileKeyValueStore` class
   - `GetAsync<T>(collection, id)`
   - `CreateAsync<T>(collection, name, data)` → returns GUID
   - `UpdateAsync<T>(collection, id, data)`
   - `DeleteAsync(collection, id)`
   - `ListAsync<T>(collection)`
   - Atomic writes with SemaphoreSlim
   - Index management

2. `IdGenerator` utility
   - GUID → base32 conversion

3. Unit tests
   - Concurrent writes
   - Atomic crash safety
   - Index rebuild

**Non-deliverable yet:**
- Ledger (Phase 1B)
- Booking transactions (Phase 1B)

---

### Phase 1B: Storage Repositories

**Deliverable**: Room repository + basic ledger

**Components:**
1. `IRoomRepository` implementation
   - Uses `FileKeyValueStore`
   - Validation (no duplicate names, capacity bounds)
   - CRUD + listing

2. `ILedgerRepository` implementation
   - Daily snapshots
   - Incremental sequences
   - Consolidation logic

3. `IBookingLedgerIndexRepository` and `BookingTransactionProjection`
   - Entry ids per booking
   - One projected row per journal

4. Unit tests
   - Repository CRUD
   - Ledger consolidation
   - One row per booking-transaction journal

---

### Phase 2: API Endpoints

These room routes shipped. The current API also serves bookings, clients, tariffs, the ledger, export, import, and the other desk collections.

**Deliverable**: REST endpoints for rooms

**Endpoints:**
- `GET /api/rooms` — list all
- `GET /api/rooms/{id}` — get by ID
- `GET /api/rooms?name=Room-1` — get by name
- `POST /api/rooms` — create
- `PUT /api/rooms/{id}` — update
- `DELETE /api/rooms/{id}` — delete

**Features:**
- OpenAPI/Swagger documentation
- Proper HTTP status codes
- Error handling

---

### Phase 3: Blazor UI

The Blazor desk shipped. Home, reservations, rooms, calendar, ledger, and the other pages are the current UI.

**Deliverable**: Room list and management UI

**Pages/Components:**
- Room list view
- Room detail view
- Create/edit modal
- Delete confirmation

---

## 13. Key Design Decisions Reference

| Decision | Rationale | Implication |
|----------|-----------|------------|
| **In-memory mutex** | API is single process | Simple, no file locks |
| **GUID-base32 IDs** | Unique, URL-safe, compact | Self-documenting, no counter management |
| **Index files** | Name → ID mapping | Quick lookups, self-healing |
| **Explicit storage** | Historical accuracy | No defaults at read time |
| **Daily snapshots + sequences** | Performance + history | Avoid loading 10K+ files daily |
| **Immutable ledger** | Audit trail | Conflict resolution, compliance |
| **Booking transaction list** | One book | The list is a projection of ledger journals. Sequence, applied-to, and created-by come from those lines. |
| **Atomic writes** | Crash safety | No partial file corruption |


## 14. Current File Store Structure for Core Entities

This section reflects the currently implemented on-disk layout in the API. HotelDruid uses only individual files for storage and never a database.

### 14.1 Standard Collection Storage

All mutable entities are persisted under `dataRoot/collections/{collectionName}` with:
- one `_index.json` for human key to internal id lookup
- one `{id}.json` file per document (id is GUID-base32, 26 chars)
- one derived `_cache.json` (version 2) for a cold list read of a large collection. The entity files stay the source of truth. A missing or stale cache is rebuilt from those files. A large hotel may also shard document files into two-character folders.

```mermaid
flowchart TB
  DR[dataRoot]
  DR --> C[collections]
  C --> R[rooms]
  C --> B[bookings]
  C --> P[periods]
  C --> AR[assignment_rules]
  C --> CB[cancelled_bookings]

  R --> RI[_index.json name to id]
  R --> RC[_cache.json v2 derived]
  R --> RF[id.json RoomStorageModel]

  B --> BI[_index.json key year_guid to id]
  B --> BF[id.json BookingStorageModel]

  P --> PI[_index.json key year_guid to id]
  P --> PF[id.json PeriodStorageModel]

  AR --> AI[_index.json key year_guid to id]
  AR --> AF[id.json AssignmentRuleStorageModel]

  CB --> CBI[_index.json key year_guid to id]
  CB --> CBF[id.json CancelledBookingStorageModel]

  DR --> LG[ledger year/month/day]
  LG --> LS[_snapshot.json]
  LG --> LQ[_seq_NNN.json]
  DR --> BIDX[bookings/bookingId]
  BIDX --> LIDX[_ledger_index.json]
```

Key naming patterns used by year-scoped collections:
- `bookings`: index key is `{year}_{guidN}`
- `periods`: index key is `{year}_{guidN}`
- `assignment_rules`: index key is `{year}_{guidN}`
- `cancelled_bookings`: index key is `{year}_{guidN}`

### 14.2 Availability and Bookings: Technical Storage Model

There is no dedicated `availability` collection in the current implementation.
Availability is derived from persisted entities at query time.

Persisted inputs:
- `rooms` collection (room master data)
- `bookings` collection (confirmed/pending stays)
- `periods` collection (date/rate windows)
- `assignment_rules` collection (allocation constraints)

Derived output:
- availability result set returned by API logic/client workflow

```mermaid
flowchart LR
  Q[Availability query]
  Q --> RM[Load rooms collection]
  Q --> BK[Load bookings index and bookings docs by year]
  Q --> PD[Load periods by year]
  Q --> RL[Load assignment_rules by year]

  RM --> J[Join and evaluate]
  BK --> J
  PD --> J
  RL --> J

  J --> AV[Availability result]

  subgraph Persisted
    RM
    BK
    PD
    RL
  end

  subgraph DerivedOnly
    AV
  end
```

### 14.3 Atomic Persistence and Index Update Pattern

The base store writes every document atomically and keeps index files synchronized.

```csharp
var id = IdGenerator.GenerateId();
var filePath = GetDocumentPath(collectionName, id);

await AtomicWriteAsync(filePath, JsonSerializer.Serialize(document, _jsonOptions));

index[name] = id;
await SaveIndexAsync(collectionName, index);
```

---

## 15. API Caching Layers and Invalidation

The API currently uses these cache layers, each with different scope and invalidation semantics. The hotel still lives in individual files. These caches are derived copies.

### 15.1 Cache Layers Summary

1. Endpoint query cache
- Scope: API response-building queries (for example list bookings by year, list rooms)
- Keying: endpoint-specific cache key string
- Invalidation: tag-based (`InvalidateTag("rooms")`, `InvalidateTag("bookings")`)
- TTL: configurable (`EndpointQueryCacheTtlSeconds`)

2. Key-value in-memory cache
- Scope: index and document objects per collection in process memory
- Invalidation: collection invalidation on create/update/delete/rebuild/delete-collection
- Bounds: collection count cap and expiration

3. Derived `_cache.json` v2
- Scope: a cold list read of a large collection, before the in-memory copy is warm
- Contents: documents plus a stamp of each entity file's length and write time
- Invalidation: a write deletes the cache. A missing, stale, or unreadable cache is rebuilt from the individual files

4. Ledger `_snapshot.json`
- Scope: a cold read of one ledger day
- Contents: the consolidated lines up to `sequenceAt`
- Read path: load the snapshot, then apply later `_seq_*.json` files

5. Cross-instance version invalidation
- Scope: coherence across multiple API processes using same data root
- Mechanism: shared version-stamp files under `.cache-invalidation`
- Effect: stale in-process entries are dropped on next read check

### 15.2 Request Path Through Cache Layers

```mermaid
sequenceDiagram
  participant Client
  participant API as API endpoint
  participant EQ as EndpointQueryCache
  participant KV as CachedKeyValueStoreDecorator
  participant FS as FileKeyValueStore

  Client->>API: GET /api/bookings?year=2026
  API->>EQ: GetOrCreate(key bookings:list:year:2026, tag bookings)
  alt query cache hit
    EQ-->>API: cached DTO list
  else query cache miss
    API->>KV: GetIndexAsync(bookings)
    alt kv cache miss
      KV->>FS: read _index.json
      FS-->>KV: index
    end
    API->>KV: GetAsync for each booking id
    alt document cache miss
      KV->>FS: read id.json files
      FS-->>KV: documents
    end
    API->>EQ: store DTO list by key and tag
  end
  API-->>Client: 200 OK

  Client->>API: POST /api/bookings
  API->>KV: CreateAsync(bookings, key, document)
  KV->>FS: atomic write + index update
  API->>EQ: InvalidateTag(bookings)
  API-->>Client: 201 Created
```

### 15.3 Cache Build-Up and Invalidation Lifecycle

```mermaid
stateDiagram-v2
  [*] --> Empty
  Empty --> Building: first GET cache miss
  Building --> Warm: value stored with TTL
  Warm --> Warm: repeated GET cache hit
  Warm --> Expired: TTL elapsed
  Expired --> Building: next GET
  Warm --> Invalidated: write operation or phase2 version change
  Invalidated --> Building: next GET repopulates
  Building --> [*]
```

### 15.4 Minimal Invalidation Snippets

Phase 3 endpoint invalidation on write:

```csharp
var id = await store.CreateAsync("bookings", key, storage);
queryCache.InvalidateTag("bookings");
```

Phase 1 collection invalidation in key-value cache decorator:

```csharp
await _inner.UpdateAsync(collectionName, id, document);
InvalidateCollectionCache(collectionName);
```

Phase 2 cross-instance signal write:

```csharp
var stampPath = GetVersionStampPath(collectionName);
var stampValue = Guid.NewGuid().ToString("N");
await File.WriteAllTextAsync(stampPath, stampValue);
```

---

## 16. Document Template Render System

### 16.1 Overview

The render system converts stored HTML templates into guest-facing documents by assembling a `DocumentContext` from the store and substituting tokens in the template content. A single endpoint supports four output formats without any external dependencies.

**Endpoint:**
```
GET /api/documents/render/{type}/{number}?bookingId={id}&year={year}&format={format}
```

**Token syntax:**
- Scalar values: `{{Namespace.Field}}` — replaced with HTML-encoded data
- Repeating blocks: `<!-- FOREACH:ListName -->...{{Row.Field}}...<!-- ENDFOREACH:ListName -->`

**Default templates** are seeded by `DocumentTemplateSeeder` (an `IHostedService`) on first startup. Existing templates are never overwritten, making the seed restore-safe.

---

### 16.2 Supported Template Scenarios

| Template | Typical Use | Key Token Namespaces | FOREACH Lists |
|---|---|---|---|
| `booking-confirmation` | Printed or emailed booking confirmation sent at time of reservation | Hotel, Booking, Client, Room, Invoice | Guests, Costs |
| `invoice` | Billing document with full charge and payment breakdown | Hotel, Booking, Client, Room, Invoice | Costs, Payments, Guests |
| `receipt` | Simple payment receipt handed to guest after payment | Hotel, Booking, Client, Room, Invoice | Payments |
| `welcome-letter` | Formal arrival letter left in the room or handed at check-in | Hotel, Booking, Client, Room | Guests |
| `email-confirmation` | Email-safe HTML confirmation (inline CSS, no flex/grid) | Hotel, Booking, Client, Room, Invoice | Costs, Guests |

**Token namespace reference:**

| Namespace | Source | Example tokens |
|---|---|---|
| `Hotel` | `ISystemConfigurationStore` settings | `Hotel.Name`, `Hotel.Address`, `Hotel.City`, `Hotel.Phone`, `Hotel.Email`, `Hotel.VatNumber`, `Hotel.Currency` |
| `Booking` | `BookingStorageModel` | `Booking.Id`, `Booking.ArrivalDate`, `Booking.DepartureDate`, `Booking.Nights`, `Booking.Status`, `Booking.Notes`, `Booking.ConfirmationCode`, `Booking.ConfirmationQrCode` |
| `Client` | `ClientStorageModel` | `Client.FullName`, `Client.LastName`, `Client.FirstName`, `Client.Title`, `Client.Email`, `Client.Phone`, `Client.Street`, `Client.StreetNumber`, `Client.City`, `Client.PostalCode`, `Client.Nation`, `Client.TaxCode`, `Client.VatNumber` |
| `Room` | `RoomStorageModel` | `Room.Name`, `Room.Floor`, `Room.HouseNumber`, `Room.Capacity` |
| `Invoice` | Computed from costs, or from the issued billing snapshot | `Invoice.TotalAmount`, `Invoice.Currency`, `Invoice.DocumentType`, `Invoice.State`, `Invoice.IssueDate`, `Invoice.ServicePeriod`, `Invoice.PeriodStart`, `Invoice.PeriodEnd`, `Invoice.PrepaidAmount`, `Invoice.TotalDue`, `Invoice.RelatedNumber`, `Invoice.DeliverTo` |
| `Payer` | Billing payer snapshot. `Client.*` stays as an alias for older custom templates | `Payer.Kind`, `Payer.Name`, `Payer.Street`, `Payer.StreetNumber`, `Payer.PostalCode`, `Payer.City`, `Payer.Region`, `Payer.Country`, `Payer.VatNumber`, `Payer.TaxCode`, `Payer.CodiceFiscale`, `Payer.SdiCode`, `Payer.Pec`, `Payer.Nif` |
| `Booker` | Booking booker | `Booker.Name` |
| `Tax` (FOREACH) | Tax breakdown, one row per category and rate | `Tax.Label`, `Tax.Category`, `Tax.Rate`, `Tax.Net`, `Tax.Tax`, `Tax.Gross`, `Tax.ExemptionReason` |
| `Document` | Runtime meta | `Document.Today`, `Document.TemplateType` |
| `Guest` (FOREACH) | `BookingGuestStorageModel` + `ClientStorageModel` | `Guest.GuestNumber`, `Guest.FullName`, `Guest.Email`, `Guest.Phone`, `Guest.Nationality`, `Guest.DateOfBirth` |
| `Cost` (FOREACH) | `BookingCostStorageModel` | `Cost.Description`, `Cost.Amount`, `Cost.TariffId` |
| `Payment` (FOREACH) | `MoneyHistoryStorageModel` | `Payment.Amount`, `Payment.Date`, `Payment.Method`, `Payment.Description`, `Payment.Type` |

**Output formats:**

| `format=` value | Content-Type | Behaviour |
|---|---|---|
| `html` (default) | `text/html` | Rendered HTML returned as-is |
| `print` | `text/html` | HTML with `window.print()` injected before `</body>` — triggers browser print dialog |
| `doc` | `application/msword` | Same HTML with Word content-type; Word/LibreOffice opens and re-renders |
| `eml` | `message/rfc822` | RFC 2822 multipart/alternative email; open directly in any email client |

---

### 16.3 Component Structure

```mermaid
flowchart TD
  EP["GET /api/documents/render/{type}/{number}\n?bookingId= &year= &format="]

  subgraph Services
    RD["DocumentRenderService\n(IDocumentRenderService)"]

## Core GDPR Privacy and Retention Rules

- **Admin-only API (`/api/privacy/...`) and Blazor screen (`/privacy`)**: gated by `DeskAccess` to `Administrator`. Every endpoint is automatically reachable through MCP under the `privacy` area in compact mode.
- **Data subject discovery & data map**: searches across clients, bookings (guest and booker), cancelled bookings, guest registrations, folios, billing documents and issued snapshots, payers, debtors, payments, immutable ledger references, dunning documents, channel commissions, messages, access principals, and Desk Link replication status. Empty fields stay empty; no placeholder values are invented.
- **Export**: machine-readable JSON (`format=json`) and ZIP of RFC 4180 CSVs (`format=csv`), structured by source.
- **Rectification**: updates client and matching working payer records while leaving immutable `billing_issued` snapshots intact.
- **Staged, retention-aware erasure**: executes inside `BillingWriteAhead` staging units (`BillingStagingStore` + `BillingStagingLedger`), keeps `BillingInvariants` intact, never modifies immutable `billing_issued` snapshots or ledger entries, and is idempotent on repeat calls.
- **Generic retention contract (`IRetentionRuleProvider` in `HotelDruid.Shared`)**: core registers `CoreRetentionRuleProvider` with configurable defaults in `SystemConfiguration.Privacy` (10 years for issued invoices, accounting records, and dunning notices; guest registration deferred to `FilingRetention.Years(RegistrationStandard)`; active stays held until departure). Country compliance add-ons can register additional `IRetentionRuleProvider` implementations without modifying core.
- **Event-based request log**: persisted in `privacy_requests` via `IKeyValueStore` (file-based, replicated over Desk Link). One-month due dates and overdue status are computed on read using the injected `IBillingClock` — no background timers or hosted services.
