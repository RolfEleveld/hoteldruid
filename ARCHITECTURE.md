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
    SD["DocumentTemplateSeeder\n(IHostedService — runs on startup)"]
  end

  subgraph DataSources["Data Sources (IKeyValueStore)"]
    KV1["contract_templates\nContractTemplateStorageModel"]
    KV2["bookings\nBookingStorageModel"]
    KV3["clients\nClientStorageModel"]
    KV4["rooms\nRoomStorageModel"]
    KV5["booking_costs\nBookingCostStorageModel"]
    KV6["booking_guests\nBookingGuestStorageModel"]
    KV7["money_history\nMoneyHistoryStorageModel"]
    SC["ISystemConfigurationStore\nhotel settings"]
  end

  subgraph Context["DocumentContext (assembled per request)"]
    C1["Hotel"]
    C2["Booking"]
    C3["Client"]
    C4["Room"]
    C5["Invoice (computed)"]
    C6["Guests list"]
    C7["Costs list"]
    C8["Payments list"]
    C9["Meta (today, type)"]
  end

  subgraph Formats["Output"]
    F1["html · text/html"]
    F2["print · text/html + window.print()"]
    F3["doc · application/msword"]
    F4["eml · message/rfc822 (RFC 2822)"]
  end

  EP -->|"load template by sanitized key"| KV1
  EP -->|"BuildContextAsync()"| RD

  RD --> KV2 & KV3 & KV4 & KV5 & KV6 & KV7 & SC

  KV2 --> C2
  KV3 --> C3 & C6
  KV4 --> C4
  KV5 --> C7
  KV6 --> C6
  KV7 --> C8
  SC --> C1
  C1 & C2 & C3 & C4 --> C5

  RD -->|"RenderHtml()\nFOREACH expansion\n+ token substitution"| Render["rendered HTML"]
  KV1 -->|template.Content| Render
  C1 & C2 & C3 & C4 & C5 & C6 & C7 & C8 & C9 --> Render

  Render -->|"ApplyFormat()"| F1 & F2 & F3 & F4

  SD -.->|"seeds on first startup\nnever overwrites"| KV1
```

---

### 16.4 Render Request Sequence

```mermaid
sequenceDiagram
  participant Client
  participant EP as Render Endpoint
  participant KV as IKeyValueStore
  participant RD as DocumentRenderService
  participant SC as ISystemConfigurationStore

  Client->>EP: GET documents render invoice 1 bookingId abc year 2026 format doc

  EP->>KV: GetIndexAsync("contract_templates")
  KV-->>EP: { "invoice_1": "guid..." }
  EP->>KV: Get template by id from contract_templates
  KV-->>EP: template (Content = HTML string)

  EP->>RD: BuildContextAsync("abc", 2026, "invoice")

  RD->>KV: Get booking by id
  KV-->>RD: booking (clientId, roomId, dates)

  RD->>KV: Get client by id
  KV-->>RD: client

  RD->>KV: Get room by id
  KV-->>RD: room

  RD->>KV: GetIndexAsync("booking_costs") + filter by bookingId
  KV-->>RD: costs[]

  RD->>KV: GetIndexAsync("booking_guests") + filter by bookingId
  KV-->>RD: guestLinks[] → resolve each ClientStorageModel
  KV-->>RD: guests[]

  RD->>KV: GetIndexAsync("money_history") + filter by year
  KV-->>RD: payments[]

  RD->>SC: GetAsync()
  SC-->>RD: hotel settings (Name, Address, Currency ...)

  RD-->>EP: DocumentContext

  EP->>RD: RenderHtml(template.Content, context)
  Note over RD: FOREACH Costs expands cost rows
  Note over RD: FOREACH Guests expands guest rows
  Note over RD: FOREACH Payments expands payment rows
  Note over RD: Substitute all namespace field tokens
  RD-->>EP: rendered HTML string

  EP->>RD: ApplyFormat(html, context, Doc)
  RD-->>EP: bytes application msword invoice_abc.doc

  EP-->>Client: 200 application msword attachment filename invoice_abc.doc
```

---

### 16.5 Seeder Behaviour

`DocumentTemplateSeeder` implements `IHostedService` and runs during application startup:

1. Loads the `contract_templates` index once.
2. For each of the five known template types, checks whether the index already contains the key (e.g., `invoice_1`).
3. If absent, reads the embedded resource (`HotelDruid.Api.Resources.Templates.{type}.html`) and calls `CreateAsync` to store it.
4. Logs a warning if an embedded resource is missing (graceful degradation — no crash).

The key sanitization matches the API endpoint: hyphens and other non-alphanumeric characters are replaced with `_`, so `booking-confirmation` → index key `booking_confirmation_1`.


## 17. Container Deployment Profiles (Neutral)

For hosted, publicly accessible deployments, the architecture is intentionally
provider-neutral. The application does not hardcode a single reverse proxy,
certificate automation provider, or identity provider. Those are deployment
profile choices selected by administrators.

**Profile dimensions:**
- Reverse proxy mode: `nginx`, `caddy`, `traefik`, or platform ingress
- TLS mode: `self-signed` (internal only), `acme`, or externally managed certs
- Access mode: `private` (internal network) or `public`
- Auth mode: `keycloak-oidc`, another OIDC provider, or enterprise SSO gateway

**Security baseline:**
- Public profiles should require authentication and authorization.
- No public profile should be documented as anonymous by default.

**Recommended scenario set:**
- Internal validation: `self-signed + private + auth optional by policy`
- Public production: `acme + public + keycloak-oidc`
- Enterprise production: `external cert + public + keycloak-oidc`

**Why Keycloak is a strong option:**
- Centralized user, role, and realm management
- Standard OIDC/OAuth2 support for app and proxy integration
- SSO/MFA support for hardened public access
- Scales well in containerized deployments

### 17.1 Component and connectivity map

This map supersedes the earlier short container sketch. Blue components are always present. Amber components are optional. Edge labels name the traffic. A TLS edge is HTTPS or WSS. When **Assure secure path and storage** is on, public TLS is 1.3. A reverse proxy may terminate that TLS.

```mermaid
flowchart LR
  subgraph people [People and outside systems]
    DeskUser[Desk browser]
    Guest[Guest browser]
    McpClient[MCP client]
    BookingCom[Booking.com]
    Google[Google Hotels]
    Expedia[Expedia]
    Airbnb[Airbnb]
    HotelSite[Hotel website]
    IdP[Identity provider]
    Siem[SIEM]
  end

  subgraph hotel [One hotel]
    Proxy[Reverse proxy]
    Api[HotelDruid API and Blazor desk]
    Store[(Data folder)]
    Key[(Storage key)]
    Agent[Local channel agent]
    Manager[HotelDruid Manager]
  end

  subgraph hosted [Hosted channel agent]
    Host[Channels Host]
    Widget[Booking widget]
  end

  subgraph link [Hotel link]
    Publisher[Publisher desk]
    Subscriber[Subscriber desk]
  end

  DeskUser -->|TLS desk pages and JSON API| Proxy
  Proxy -->|HTTP or TLS JSON API| Api
  DeskUser -->|TLS when no proxy| Api
  Guest -->|TLS widget quote and booking| Widget
  Widget -->|in process| Host
  McpClient -->|TLS MCP and PAT| Api
  Api -->|local files| Store
  Api -->|local key read| Key
  Api -->|TLS OIDC| IdP
  Proxy -->|TLS OIDC| IdP
  Agent -->|loopback channel tick| Api
  Api -->|TLS WSS hotel token| Host
  Host -->|TLS OTA XML| BookingCom
  Host -->|TLS ARI XML| Google
  Host -->|TLS ARI XML| Expedia
  Host -->|TLS calendar JSON| Airbnb
  HotelSite -->|TLS widget quote and booking| Widget
  Subscriber -->|TLS gzip JSON feed| Publisher
  Api -->|TLS log lines| Siem
  Manager -->|local health and update| Api

  classDef core fill:#1f4e79,stroke:#0d2a44,color:#ffffff
  classDef optional fill:#8a5a00,stroke:#5c3c00,color:#ffffff
  classDef external fill:#3f3f3f,stroke:#1f1f1f,color:#ffffff
  classDef store fill:#1e6b45,stroke:#0f3d27,color:#ffffff
  class Api,Store core
  class Proxy,Key,Agent,Manager,Host,Widget,Publisher,Subscriber optional
  class DeskUser,Guest,McpClient,BookingCom,Google,Expedia,Airbnb,HotelSite,IdP,Siem external
  class Store store
```

| Color | Meaning |
| --- | --- |
| Blue | Always-on hotel API, Blazor desk, and data folder |
| Amber | Optional: proxy, Manager, storage key, channel agents, widget, hotel link |
| Dark | Outside the hotel: browsers, MCP, identity provider, Booking.com, Google, Expedia, Airbnb, the hotel website, SIEM |
| Green | Data folder. The storage key stays outside that folder |

| Connection | TLS | Traffic |
| --- | --- | --- |
| Desk browser to proxy or API | Yes, TLS 1.3 when the secure-path switch is on | Desk pages, JSON API |
| Proxy to API | Optional inside the host | Forwarded JSON API |
| Guest browser to booking widget | Yes | Quote and booking form |
| MCP client to API | Yes | MCP tools, PAT bearer |
| API to identity provider | Yes | OIDC discovery and tokens |
| Local channel agent to API | Loopback | Channel tick and snapshots |
| Hotel API to hosted agent | Yes, outbound WSS | Availability, rates, reservations |
| Hosted agent to Booking.com | Yes | OTA 2003B XML |
| Hosted agent to Google | Yes | Hotel Center ARI XML |
| Hosted agent to Expedia | Yes | Expedia ARI XML |
| Hosted agent to Airbnb | Yes | Calendar JSON |
| Hotel website to booking widget | Yes | Quote and booking form for hotel-enabled offers |
| Subscriber to publisher | Yes | Gzip JSON hotel-link feed |
| API to SIEM | Yes | Log lines |
| API to data folder | Local disk | Hotel JSON, encrypted when the switch is on |
| Manager to API | Local | Health, stage, switch |

**Scalability notes:**
- One hotel is one API process and one data folder of individual files. Several hotels on one computer are one process each.
- Multi-instance replicas of the same hotel would need distributed locking or a message queue. Hotel link is the current way to share one hotel across desks: one publisher keeps the order.
- Keep identity and TLS termination outside application code.
- Persist the data folder on a durable volume and plan for backup/restore workflows.
- Add health checks and readiness probes at proxy and API layers.

---

## 18. Build, tests, and CI

The store, repositories, room routes, and Blazor desk are in the current tree. `FileKeyValueStore` lives in `src/HotelDruid.Api`.

Build with `./deploy/build/build.ps1`. Run the tests with `./deploy/build/test.ps1`.

GitHub Actions workflow **Build and Publish Deployment Package** on a push or pull request to `blazor`:

- `build-deployment-package` on `windows-latest` builds the package and the CycloneDX SBOM files
- `test` on `ubuntu-latest` runs API, Client, Manager, MCP, PAT, Channels, Channels.Host, and Migration
- `playwright` on `ubuntu-24.04` runs `HotelDruid.Playwright.Tests`
- `windows-test` on `windows-latest` runs `./deploy/build/test.ps1`, including Playwright
- `container` builds the hotel and hosted-agent images
- `performance` times Hotel Belvedere. A manual run can add Demo Beachfront
- `publish-release` runs on a push after the other jobs

On `blazor` the per-project counts are API 834, Client 209, Manager 21, MCP 13, PAT 5, Channels 40, Channels.Host 77, Migration 26, Playwright 7.

---

## 19. Initial Setup, Configuration, and Assumption Engine (Current)

This section documents the latest implemented behavior for first-run setup, system configuration persistence, and assumption-driven self-healing.

### 19.1 Configuration Persistence Model

- Configuration is persisted in the same file-backed object store pattern as other entities. HotelDruid uses only individual files for storage and never a database.
- Collection: `system_configuration`
- Logical singleton key: `system`
- Runtime store abstraction: `ISystemConfigurationStore`

Configuration API endpoints:
- `GET /api/system/configuration`
- `PUT /api/system/configuration`
- `DELETE /api/system/configuration`

Export/import integration:
- Export writes a ZIP package. `PackageBuilder` records file storage in the export metadata (`DatabaseType` is `Files`).
- Export includes a canonical `system_configuration` table when configuration exists.
- Import can ingest `system_configuration` and persist it into the configured data store.
- Desk languages are English, Spanish, Italian, and German.

### 19.2 Setup State Detection and Admin Gating

Setup status endpoint:
- `GET /api/system/setup/status`

Returned setup signal is based on:
- local/admin mode detection
- missing configuration state
- explicit setup request (`?configure=true`)

Decision intent:
- enable guided setup for fresh deployments
- allow explicit re-entry into setup for reconfiguration

### 19.3 Setup UI Entry Point

- Blazor setup page: `/setup`
- Landing page checks setup status and redirects when setup is required.
- Setup page allows baseline configuration of defaults and assumption settings.

### 19.4 Assumption Rule Engine (Async Self-Healing)

Service:
- `IAssumptionRuleEngine` / `AssumptionRuleEngine`

Current triggers:
- missing year-scoped `periods` query result
- missing year-scoped `tariffs` query result

Current behavior:
1. Request for missing valid year returns empty list on first read.
2. API triggers asynchronous healing in background.
3. Engine clones source-year data into requested year.
4. Subsequent reads return generated data.

Source year resolution order:
1. explicit system configuration setting (`AvailabilityFallbackSourceYear` or `TariffFallbackSourceYear`)
2. configured default year
3. current UTC year
4. previous year fallback

Boundary condition:
- Assumption healing does not apply to invalid entity identifiers.
- Example: unknown room id remains `404 Not Found`.

### 19.5 Flow Overview

```mermaid
flowchart TD
  A[Client request] --> B{Setup required?}
  B -->|Yes| C[Redirect to setup UI]
  B -->|No| D[Normal API handling]

  D --> E{Year-scoped data missing?}
  E -->|No| F[Return stored data]
  E -->|Yes| G[Return empty list]
  G --> H[Trigger async assumption rule engine]
  H --> I[Clone source year data]
  I --> J[Persist generated year data]
  J --> K[Next request returns generated data]
```

### 19.6 Test Coverage Snapshot

Implemented regression tests cover:
- configuration storage and CRUD endpoint behavior
- setup-state endpoint behavior for missing/explicit configuration modes
- configuration export/import inclusion and ingestion
- async self-healing for `periods` and `tariffs`
- non-healed invalid-entity paths returning `404`


## 20. Roadmap

Export/import ZIP packages and desk languages (en, es, it, de) have shipped. `PackageBuilder` writes the canonical package and records file storage in the export metadata. The desk replies in English, Spanish, Italian, and German.

Current order:

1. Advanced billing, in stacked steps. Each step is its own change on top of the last.
   1. Foundation: payers, document lifecycle, gap-free numbering, tax breakdown, issued snapshots, ledger stamp, Admin API, desk Billing view.
   2. Credit notes and cancellation invoices, using `relatedDocumentId` and relation type. Credit notes now issue, reverse the ledger once, and export as CII TypeCode 381. Cancellation and no-show guidelines snapshot onto the booking.
   3. Split and group folios, plus company and agency debtor accounts with receivables. Group invoices bill rooms that share a group code or one channel reservation.
   4. Prepayment and deposit invoices, then final invoices that settle them (shipped: `PrepaymentInvoice` / `FinalInvoice`, configurable `VatOnPrepayments`, `GuestDeposits` 2400 liability, line-wise net/VAT deductions, cancellation refunds retaining non-refundable penalties).
   5. Dunning on open issued documents (shipped: Admin `/dunning` screen for manual processing by level with preview, advance, dispute pause, and sent-delivery tracking; no in-app timer (purely event-based); external schedulers (cron, Windows Task Scheduler, Kubernetes CronJob) call the one-shot `HotelDruid.Manager dunning-run` CLI with an Admin PAT or `POST /api/billing/dunning/run`; every run persists a run record (`billing_dunning_runs`) and stays idempotent per day via `IBillingClock`; optional fees/interest off by default; en/it/es/de notices; no automatic email).
   6. Country output: Italian FatturaPA/SDI add-on shipped (`HotelDruid.Billing.FatturaPA` behind `IEInvoiceFormat`, shipped in the same package but not referenced by `HotelDruid.Api`: `BillingAddOnLoader` loads it by assembly name from the app folder only when enabled with valid Partita IVA + SDI registration ID, at runtime without a restart; enabling without a valid registration is refused with a validation error; while disabled the assembly is not loaded and its endpoints return 404; XML v1.2.4 validated against official XSD; SDI live transmission parked in dry-run; Italy-specific city tax `N1` and virtual *bollo* settings (`ApplyVirtualBollo` default on, `RechargeBolloToCustomer` default off via `IEInvoiceFormat.GetAdditionalInvoiceLines`) live strictly inside the add-on; strict party validation refuses export with HTTP 400 if required seller/buyer fields are missing, with zero placeholder addresses). Swiss QR-bill, German XRechnung/ZUGFeRD, and Spanish Verifactu/Facturae follow when needed.
2. Integration APIs
3. Container/cloud deployment. Multi-instance would need distributed locking or a message queue. The ledger and snapshots make a cloud move natural. CI shows Linux is faster for the file-heavy store: API tests take 4m35s on Linux versus 7m32s on Windows, which favours Linux containers.

### 20.1 Billing foundation

Storage stays individual files. Payers live in `billing_payers`, drafts and headers in `billing_documents`, frozen issued copies in `billing_issued`, and gap-free counters in `billing_sequences`. Collections keep `_index.json`, `_cache.json` v2, and atomic writes. Ledger days still use `_snapshot.json` plus `_seq_NNN.json`.

A payer is Guest, Company, TravelAgency, or Channel. Guest and company rows reuse `clients` (name, address, VAT, tax code). Extra ids for later country files are stored now: Italian codice fiscale, SDI code and PEC, Spanish NIF. A booking may list payer ids. The folio defaults to the guest.

A booking can also store a party map. Each entry has one role — Guest, Booker, Payer, or InvoiceRecipient, and a later role can use its own name — and points at one client or one payer. The same client or payer may hold several roles. When the map is absent, the main guest holds every known role, so existing booking files stay unchanged. A draft invoice takes its payer from the Payer role and falls back to the guest. The party map is the source of truth: switching the payer back to a client clears the old default payer id. A draft that was not given an explicit payer is resolved again from the current Payer role when it is issued. Issue freezes that payer on the snapshot. A later party change does not rewrite an issued document. When the invoice recipient differs from the payer, the printed invoice shows a deliver-to block and the CII file carries that party as ShipToTradeParty. The buyer stays the payer.

The amount already applied is the booking prepaid amount plus desk payments and deposits, net of refunds. A `booking_prepaid` ledger posting is not added again on top of `PrepaidAmount`. Issue snapshots that applied amount as TotalPrepaidAmount, and the printed invoice uses the same figure. A later payment does not rewrite the issued document.

Documents are Invoice, CreditNote, PrepaymentInvoice, and FinalInvoice. States run Draft → Issued, then Credited or PartiallyCredited. This step issues Invoice and CreditNote. Prepayment and final invoices stay reserved. An issued document writes its own snapshot file and cannot be edited. Corrections use `relatedDocumentId` and a relation type. A credit note takes its own gap-free series, stores positive credited amounts, exports TypeCode 381 with the related invoice (BG-3), and reverses the credited stay charge once.

A group is every booking that shares a group code, or every room of one channel reservation. Check-in stays per room. The group folio bills the group payer. Room charges go to that payer. Extras go to the guest unless the group routes them to the group bill. Rooms already invoiced on their own stay off the group bill until that invoice is credited. Channel commission is one payable per reservation, prorated when a room cancels or no-shows, and it is shown on the group folio rather than the guest invoice.

Each tariff stores the cancellation guideline. Clerks can still edit ordinary tariff fields. Only an administrator can change that policy. New tariffs and tariffs that had none receive the hotel default: free cancellation until 7 days before arrival, 50% from 7 days to 2 days, and the full stay inside 2 days. A channel booking uses the mapped channel tariff. An OTA-supplied policy on the reservation may still override that tariff. The booking keeps a snapshot. Ledger lines carry a charge kind (stay, adjustment, city tax, extra, commission, reversal) and an idempotency key, so a group invoice includes a cancellation adjustment and a second post of the same event is ignored. A cancellation posts one adjustment. A credit note copies the issued lines and their VAT, and it does not reverse the ledger again when that adjustment is already posted. Issue rechecks the amount still open on the invoice and refuses a second group invoice for rooms that are still covered. Free cancellation lasts until the configured days and hours before arrival in the hotel zone. Later windows charge a percent, a number of nights, or the full stay. A no-show charges the configured amount, default the full stay. If the guest arrives the next day, inside the grace window, the desk marks late arrival: the first night is charged and the rest of the stay continues.

`InvoiceSeries` still prints `2026-00042` and still writes `InvoiceSequence`. Billing issue takes the next number from a locked sequence file keyed by document type, property (room house / building, otherwise `hotel`), and fiscal year. Prefix and format are configurable. After a crash the next allocate reads issued snapshots so a taken number is not reused. Existing printed numbers and series migrate after the hotel is listening. The scan reads the in-memory booking index and opens a stay only when it already has a printed or issued number, so a large hotel can still save a room while that scan runs.

Lines carry their own tax category, rate, and exemption reason. The tax breakdown groups by category and rate. City tax is a municipal levy, not VAT. EN 16931 category O cannot appear on an invoice that also has standard-rated lines (BR-O-11 to BR-O-14), so the export writes city tax as category E, rate 0, with the exemption reason that the levy is collected for the local authority and is not subject to VAT. The stored line still marks the levy as city tax and keeps it outside the VAT breakdown used by the desk. Grand total is the tax basis plus VAT, and that basis includes the city-tax lines, so €100 including VAT plus €2.50 city tax exports both GrandTotal and, when nothing is prepaid, DuePayable as 102.50. A prepaid amount is snapshotted on issue and subtracted for DuePayable. The delivery date is the departure date, and the billing period runs from check-in to check-out. Those stay dates are snapshotted on issue. Amounts keep document currency, hotel base currency, and a rate. Rounding uses the currency minor units, away from zero.

Issuing posts a balanced guest-ledger stamp through `IFinancialPostingService`, with clerk attribution, source `billing-document`, and the document id as the idempotency key. Stay totals and amount due stay the same because the stamp debits and credits the guest ledger. A retry does not post again.

A booking or a group can hold several folios in `billing_folios`. `billing_charges` is the only source for an invoice. Materialize copies originating stay, extra, city-tax, penalty, and policy-adjustment journals, and it ignores invoice, credit-note, payment, and allocation journals. A draft with no folio id uses the booking default folio after those charges exist. Each charge keeps invoice allocations (document, line, invoiced gross, credited gross). A partial or full credit lowers the open invoiced amount and does not reopen the charge. Only a folio move credits the line and reopens it, and active invoiced cover cannot exceed the charge gross. Drafts and issue bill only a remaining amount above zero, and they refuse a zero or negative gross.

`IFinancialPostingService` is the only billing ledger writer. A credit note posts the snapshotted net, tax, and gross of each line without splitting VAT again; a policy credit note against a debtor invoice reclassifies the credited amount from accounts receivable (`1210`) back to the guest ledger (`1200`) so debtor balances stay equal to open items. A move or split validates before any write, and splitting an invoiced charge credits that amount first before storing the new uninvoiced line. Multi-file billing mutations (moves, splits, issuance, debtor payments, and policy cancellations) stage every document and ledger entry into a per-property unit, commit a durable manifest (`intent.json`) via temp file and atomic rename, apply every entry through the store and ledger with idempotency keys, and remove the unit folder. Startup recovery replays durable manifests idempotently, reloads caches, and discards incomplete units.

A company or travel-agency payer gets a debtor in `billing_debtors`. Issuing that payer's invoice posts accounts receivable for the gross minus the prepaid snapshot, writes an open item for that same net amount, and prints the due date. Payment terms default from `DefaultPaymentTermsDays` (14 when empty) and can be set per debtor. A bank payment posts cash against receivable and can be allocated to one or more open invoices, including a partial amount. A credit note reduces the open item. Aging buckets are current (not yet due), then 1–30, 31–60, and 61+ days after the due date. Statements print in en/it/es/de.

`/api/billing` is Administrator. The booking finance desk lists documents, edits the party roles, shows folio tabs, moves or splits a line, and issues an invoice after confirmation. The debtors desk lists balances and aging and records a payment. Render uses `DocumentRenderService` in the payer language. EN 16931 reads the issued snapshot.

The e-ink calendar display is an extension/add-on, not core.

Parked:

- OTA partner certification and live onboarding for Booking.com, Google Hotels, Expedia, and Airbnb. Dry-run stays on.
- Card payments as an add-on. OTA payment-detail exchange stays locked off.

---

## 21. Software Bill of Materials (SBOM)

For electronic processing, the industry-standard SBOM formats are:
- **SPDX** — broadly used for license and compliance exchange
- **CycloneDX** — broadly used for application security and dependency analysis

`./deploy/build/build.ps1` already generates the canonical CycloneDX files with `dotnet CycloneDX`: `artifacts/sbom/HotelDruid.Api.sbom.cdx.json`, `artifacts/sbom/HotelDruid.Client.sbom.cdx.json` and one `artifacts/sbom/HotelDruid.Compliance.<Country>.sbom.cdx.json` per country pack, because packs ship beside the API without being referenced by it. The German pack SBOM lists `miPDFlib` (Apache-2.0) and the embedded DejaVu Sans font as a file component (Bitstream Vera Fonts License). Their license texts ship in the package under `third-party-licenses/`. The **Build and Publish Deployment Package** workflow uploads those files as `hoteldruid-sbom-<run>` and includes them in the `blazor-latest` release. Those generated artifacts are the source of truth. The embedded example below is an architecture-level snapshot of the current product version, the SDK in `global.json`, the solution projects, and the direct NuGet package references.

### 21.1 Embedded CycloneDX Example

```json
{
  "bomFormat": "CycloneDX",
  "specVersion": "1.6",
  "version": 1,
  "serialNumber": "urn:uuid:8c2a1f0e-6b47-4d91-9a3c-2e5f7b8d4a10",
  "metadata": {
    "timestamp": "2026-12-29T00:00:00Z",
    "component": {
      "type": "application",
      "name": "HotelDruid",
      "version": "4.10.12",
      "description": "Blazor WebAssembly frontend with ASP.NET Core API backend for hotel management. Storage is individual files, never a database.",
      "components": [
        {
          "type": "framework",
          "name": ".NET",
          "version": "10.0.203",
          "purl": "pkg:generic/dotnet-sdk@10.0.203"
        },
        {
          "type": "container",
          "name": "mcr.microsoft.com/dotnet/sdk",
          "version": "10.0",
          "purl": "pkg:oci/dotnet/sdk@10.0?repository_url=mcr.microsoft.com"
        },
        {
          "type": "container",
          "name": "mcr.microsoft.com/dotnet/aspnet",
          "version": "10.0",
          "purl": "pkg:oci/dotnet/aspnet@10.0?repository_url=mcr.microsoft.com"
        }
      ]
    }
  },
  "components": [
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.api@4.10.12",
      "name": "HotelDruid.Api",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.api@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.client@4.10.12",
      "name": "HotelDruid.Client",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.client@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.shared@4.10.12",
      "name": "HotelDruid.Shared",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.shared@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.manager@4.10.12",
      "name": "HotelDruid.Manager",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.manager@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.pat@4.10.12",
      "name": "HotelDruid.Pat",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.pat@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels@4.10.12",
      "name": "HotelDruid.Channels",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.channels.agent@4.10.12",
      "name": "HotelDruid.Channels.Agent",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.agent@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.host.core@4.10.12",
      "name": "HotelDruid.Channels.Host.Core",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.host.core@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.otaxml@4.10.12",
      "name": "HotelDruid.Channels.OtaXml",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.otaxml@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.bookingcom@4.10.12",
      "name": "HotelDruid.Channels.BookingCom",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.bookingcom@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.google@4.10.12",
      "name": "HotelDruid.Channels.Google",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.google@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.expedia@4.10.12",
      "name": "HotelDruid.Channels.Expedia",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.expedia@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.airbnb@4.10.12",
      "name": "HotelDruid.Channels.Airbnb",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.airbnb@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.channels.website@4.10.12",
      "name": "HotelDruid.Channels.Website",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.website@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.channels.host@4.10.12",
      "name": "HotelDruid.Channels.Host",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.channels.host@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.extensions.securestorage@4.10.12",
      "name": "HotelDruid.Extensions.SecureStorage",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.extensions.securestorage@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.extensions.tls@4.10.12",
      "name": "HotelDruid.Extensions.Tls",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.extensions.tls@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.migration@4.10.12",
      "name": "HotelDruid.Migration",
      "version": "4.10.12",
      "purl": "pkg:generic/hoteldruid.migration@4.10.12",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Authentication.JwtBearer@10.0.16",
      "name": "Microsoft.AspNetCore.Authentication.JwtBearer",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Authentication.JwtBearer@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Authentication.Negotiate@10.0.16",
      "name": "Microsoft.AspNetCore.Authentication.Negotiate",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Authentication.Negotiate@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.Bcl.Cryptography@10.0.16",
      "name": "Microsoft.Bcl.Cryptography",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.Bcl.Cryptography@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.OpenApi@10.0.16",
      "name": "Microsoft.AspNetCore.OpenApi",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.OpenApi@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.OpenApi@2.13.1",
      "name": "Microsoft.OpenApi",
      "version": "2.13.1",
      "purl": "pkg:nuget/Microsoft.OpenApi@2.13.1"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/ModelContextProtocol.AspNetCore@2.4.1",
      "name": "ModelContextProtocol.AspNetCore",
      "version": "2.4.1",
      "purl": "pkg:nuget/ModelContextProtocol.AspNetCore@2.4.1"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/QRCoder@1.9.0",
      "name": "QRCoder",
      "version": "1.9.0",
      "purl": "pkg:nuget/QRCoder@1.9.0"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16",
      "name": "Microsoft.AspNetCore.Components.WebAssembly",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.Authentication@10.0.16",
      "name": "Microsoft.AspNetCore.Components.WebAssembly.Authentication",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.Authentication@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.DevServer@10.0.16",
      "name": "Microsoft.AspNetCore.Components.WebAssembly.DevServer",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.DevServer@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.Extensions.Localization@10.0.16",
      "name": "Microsoft.Extensions.Localization",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.Extensions.Localization@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/MySqlConnector@3.0.0",
      "name": "MySqlConnector",
      "version": "3.0.0",
      "purl": "pkg:nuget/MySqlConnector@3.0.0"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/Microsoft.Data.Sqlite@10.0.16",
      "name": "Microsoft.Data.Sqlite",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.Data.Sqlite@10.0.16"
    },
    {
      "type": "library",
      "bom-ref": "pkg:nuget/System.CommandLine@2.0.16",
      "name": "System.CommandLine",
      "version": "2.0.16",
      "purl": "pkg:nuget/System.CommandLine@2.0.16"
    }
  ],
  "dependencies": [
    {
      "ref": "pkg:generic/hoteldruid.api@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.12",
        "pkg:generic/hoteldruid.pat@4.10.12",
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.extensions.securestorage@4.10.12",
        "pkg:generic/hoteldruid.extensions.tls@4.10.12",
        "pkg:nuget/Microsoft.AspNetCore.Authentication.JwtBearer@10.0.16",
        "pkg:nuget/Microsoft.AspNetCore.Authentication.Negotiate@10.0.16",
        "pkg:nuget/Microsoft.Bcl.Cryptography@10.0.16",
        "pkg:nuget/Microsoft.AspNetCore.OpenApi@10.0.16",
        "pkg:nuget/Microsoft.OpenApi@2.13.1",
        "pkg:nuget/ModelContextProtocol.AspNetCore@2.4.1",
        "pkg:nuget/QRCoder@1.9.0"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.client@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.12",
        "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16",
        "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.Authentication@10.0.16",
        "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.DevServer@10.0.16",
        "pkg:nuget/Microsoft.Extensions.Localization@10.0.16"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.shared@4.10.12",
      "dependsOn": []
    },
    {
      "ref": "pkg:generic/hoteldruid.manager@4.10.12",
      "dependsOn": []
    },
    {
      "ref": "pkg:generic/hoteldruid.pat@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.agent@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.host.core@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.otaxml@4.10.12",
      "dependsOn": []
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.bookingcom@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12",
        "pkg:generic/hoteldruid.channels.otaxml@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.google@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12",
        "pkg:generic/hoteldruid.channels.otaxml@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.expedia@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12",
        "pkg:generic/hoteldruid.channels.otaxml@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.airbnb@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.website@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.channels.host@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.channels@4.10.12",
        "pkg:generic/hoteldruid.channels.host.core@4.10.12",
        "pkg:generic/hoteldruid.channels.otaxml@4.10.12",
        "pkg:generic/hoteldruid.channels.bookingcom@4.10.12",
        "pkg:generic/hoteldruid.channels.google@4.10.12",
        "pkg:generic/hoteldruid.channels.expedia@4.10.12",
        "pkg:generic/hoteldruid.channels.airbnb@4.10.12",
        "pkg:generic/hoteldruid.channels.website@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.extensions.securestorage@4.10.12",
      "dependsOn": []
    },
    {
      "ref": "pkg:generic/hoteldruid.extensions.tls@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.extensions.securestorage@4.10.12"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.migration@4.10.12",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.12",
        "pkg:nuget/MySqlConnector@3.0.0",
        "pkg:nuget/Microsoft.Data.Sqlite@10.0.16",
        "pkg:nuget/System.CommandLine@2.0.16"
      ]
    }
  ]
}
```

### 21.2 Architectural Guidance

- Keep the authoritative SBOM as the generated CI artifact, not only as documentation text.
- Regenerate the SBOM whenever package references, target frameworks, base container images, or deployable components change.
- If license and compliance exchange becomes the primary requirement, emit an SPDX document in addition to CycloneDX.


---

## 22. Ledger parity and booking classification

The PHP ledger and the Blazor ledger are one book. Section 10 is how a booking's finance list is read back. This section is what the book posts, and how a stay is classified. Both are derived from the stored fields. Neither keeps a second copy of the same fact.

### One ledger

A ledger line carries a journal id, an account code, an account group, a debit, a credit, a cash register, a payer, and a source document. A journal is a balanced pair that shares the journal id. The booking reference on a line is a dimension, not an account. Hotel cash, petty cash, and a sale to someone who is not staying leave that reference empty. A booking payment, deposit, refund, stay charge, extra, or change to the prepaid amount names the booking.

The stay charge and its extras are posted when the booking is created, so the cost exists from that moment. A change to the prepaid amount is a journal, not only a field on the booking. A deposit credits the guest-deposits bucket and does not reduce room revenue. Checkout applies a held deposit with a debit to guest deposits and a credit to the guest ledger. A sold extra debits the guest ledger and credits other income, and removing it posts the opposite pair. Invoice and contract totals use the ledger charges, the prepayments, the deposits, and the balance.

A correction of money history posts the opposite journal and a new history row. The original row and its lines stay. A booking or an expense that a ledger line still cites is hidden, not removed. `POST /api/retention/clear-deleted` removes a hidden record only when its year is before the current year and no ledger line still cites it. A record with no ledger lines can be removed.

A PHP package keeps one booking money history, `payments{year}`. Import writes those rows as journals and does not open a second per-booking book. Extra costs stay on the booking. The cash-register permissions, the person, the payment method, the currency, and the running cash total come across on the petty-cash posts. A booking payment's cash-register copy keeps those fields and does not post a second journal. There is no payroll. The person named on a cash row is the name stored on that post.

The point of sale is the walk-up sale and the payment from someone who is not staying. One page sells onto a checked-in stay, or takes cash with an empty booking reference. An article in a warehouse drops its quantity when the sale is written, and a reversal puts that quantity back. A room article is an availability check. There is no cost-of-goods journal until a purchase cost exists.

The ledger posts six buckets: cash, guest ledger, guest deposits, room revenue, other income, and operating expense. Setup chooses the numbers. USALI is the default when nothing has been chosen (1000, 1200, 2400, 4100, 4900, 6100). The same buckets are also numbered from published charts: Switzerland, Kontenrahmen KMU (1000, 1100, 2030, 3400, 3600, 6700); Mexico, the SAT código agrupador (101.01, 105.01, 206.01, 401.01, 403.01, 601.84); Spain, the Plan General de Contabilidad (570, 430, 438, 705, 759, 629). Canada has no national account-number chart, and the Italian civil code does not assign numbers, so those hotels use USALI or Custom. Another standard is added by giving those same buckets its own numbers in `AccountChart.Standards`. Custom lets the hotel register the six numbers itself.

Saving setup writes a zero-amount journal, entry type `chart_of_accounts`, with one line on each new account number. The note names the chart and the six numbers in force from that entry forward, and, when a chart was already saved, the numbers the earlier journals keep. A later save of the same chart does not write another journal. The lines are omitted from booking totals. A money journal keeps the numbers it was written with. Changing the chart does not rewrite posted lines.

Base checks live with the API tests: balanced journals and filters in `LedgerApiTests`, stay and checkout and point-of-sale journals in `Layer4ApiTests`, the per-booking ledger index in `BookingLedgerHistoryTests`, and PHP money import in `PhpPackageImportTests`.

The per-room timeline is `GET /api/reports/performance/rooms` and the desk page `/reports/performance`. It separates revenue earned per night, maintenance and renovation, and issue-driven downtime, so room profitability and utilization can be read over time. The hotel manual is `docs/manual`. `deploy/build/manual.ps1` refreshes its pictures from a running desk and writes the HTML guide and the epub.

### How a stay is classified

Classification is computed from the booking fields each time a list is read. It is not stored as its own value. Import follows the same rule: it stores the dates and the status it was given, and the lists apply these predicates. A legacy checkout date is stored as `ActualDepartureDate`. When the source has no checkout, that field stays empty. The planned departure date is never treated as a checkout.

`ValidDates` means both dates exist and departure is after arrival. A stay, before the "today" window is applied, is a booking that is not cancelled, has a room, has `ActualArrivalDate`, and has `ActualGuestCount` greater than zero.

| State | Meaning | Derived when |
| --- | --- | --- |
| Reservation | Confirmed stay, not yet arrived | Not cancelled or no-show, valid dates, no `ActualArrivalDate` |
| Arrival | Due in the look-ahead window, not checked in | A reservation whose arrival is from today through today plus the look-ahead days |
| Stay | Checked in and still in house | The stay conditions above, arrival on or before today, and today before the planned departure |
| Departure | Due to leave today | A stay whose planned departure is today. Overdue mode uses departure on or before today |
| Departed | The stay is closed | `ActualDepartureDate` is set. The booking leaves the stay list and the departure list |
| No-show | Did not arrive by the cutoff | Not cancelled, no `ActualArrivalDate`, today is after arrival, and the status says no-show |
| Cancelled | Out of the active lists | The status contains cancel, void, or deleted, or the booking is in `cancelled_bookings` |

When `ActualDepartureDate` is empty, a checked-in booking is a stay while today is before the planned departure, a departure on that date, and an overdue departure after it. It is not checked out by the passage of the date.

Check-in sets `ActualArrivalDate` to today, sets `ActualGuestCount` to 1 when it is missing, and sets status to `CheckedIn` when status is empty. It keeps the room, the client, and the year. No-show sets the status and removes the booking from the reservation list and the arrival list. Check-out sets `ActualDepartureDate` to today and status to `CheckedOut`. `CheckedOutAt` and `CheckedOutByUserId` are not stored. The status and `ActualDepartureDate` are the markers in use.

The lists the desk reads are `GET /api/bookings/reservations`, `GET /api/bookings/arrivals` (with `lookAheadDays`), `GET /api/bookings/stays`, and `GET /api/bookings/departures`. The landing widgets and the booking page both use those four routes. The actions are `POST /api/bookings/{year}/{id}/check-in`, `check-out`, and `no-show`. A payment is a ledger journal on `POST /api/bookings/{year}/{id}/transactions`. `Layer4ApiTests` covers the four lists and the three actions. `ImportedBookingListPlacementTests` checks that imported bookings land on the matching year, date, and desk list. Client tests click Arrived, Check Out, and Mark No-Show, and the arrival page click marks the guest arrived.
## Core GDPR Privacy and Retention Rules

- **Admin-only API (`/api/privacy/...`) and Blazor screen (`/privacy`)**: gated by `DeskAccess` to `Administrator`. Every endpoint is automatically reachable through MCP under the `privacy` area in compact mode.
- **Data subject discovery & data map**: searches across clients, bookings (guest and booker), cancelled bookings, guest registrations, folios, billing documents and issued snapshots, payers, debtors, payments, immutable ledger references, dunning documents, channel commissions, messages, access principals, and Desk Link replication status. Empty fields stay empty; no placeholder values are invented for missing data.
- **Export**: machine-readable JSON (`format=json`) and ZIP of RFC 4180 CSVs (`format=csv`), structured by source.
- **Rectification**: updates client and matching working payer records while leaving immutable `billing_issued` snapshots intact.
- **Staged, retention-aware erasure**: executes inside `BillingWriteAhead` staging units (`BillingStagingStore` + `BillingStagingLedger`), keeps `BillingInvariants` intact, never modifies immutable `billing_issued` snapshots or ledger entries, and is idempotent on repeat calls.
- **Anonymous guest identity**: GDPR erasure replaces each client that is not held by an active stay with an anonymous last name (Anonymous guest (ANON-id)), a stable AnonymousReference, and PrivacyErased = true; all other personal fields are emptied. The Blazor desk translates this marker for display. Clients, bookings and invoice working records remain linked by their existing identifiers; immutable issued snapshots are unchanged. Permanent removal of expired records is a separate retention cleanup.
- **Generic retention contract (`IRetentionRuleProvider` in `HotelDruid.Shared`)**: administrators edit retention periods on /privacy and /setup (PUT /api/privacy/retention-rules). Core registers `CoreRetentionRuleProvider` with configurable defaults in `SystemConfiguration.Privacy` (10 years for issued invoices, accounting records, and dunning notices; guest registration deferred to `FilingRetention.Years(RegistrationStandard)`; active stays held until departure). Country compliance add-ons can register additional `IRetentionRuleProvider` implementations without modifying core.
- **Event-based request log**: persisted in `privacy_requests` via `IKeyValueStore` (file-based, replicated over Desk Link). One-month due dates and overdue status are computed on read using the injected `IBillingClock` — no background timers or hosted services.

## Retention Cleanup and Data Maintenance

Retention cleanup is separate from GDPR erasure:

- **GDPR erasure** (`/api/privacy/...`) responds to an individual guest's request by replacing their personal record with an anonymous guest while keeping linked financial records intact during legal retention.
- **Retention cleanup & data maintenance** (`/api/maintenance/...`) is routine, event-based house maintenance driven by `SystemConfiguration.Privacy` (default 10 years). No internal timers or background services exist.

Key behaviors:
- **Chain expiration**: A booking chain (grouped across multi-booking invoices/groups and room moves) or standalone POS sale chain expires when its latest activity — the latest of departure/checkout date, invoice/credit-note issue dates, payment dates, and last modification of any referencing record — is strictly older than the configured retention period (`< AsOfDate.AddYears(-RetentionYears)`).
- **Complete chain purge & repeat-guest preservation**: Expired chains are deleted together with all referencing records (folios, charges, documents, issued snapshots, payments, dunning notices, guest registrations, commissions, policy overrides, per-booking `_ledger_index.json` / `_open_due.json`). Guests, payers, and bookers are deleted only when zero remaining records reference them; repeat guests keep their profile and recent stays while losing only expired history.
- **Open-item protection**: Chains with unpaid open items, open disputes (dunning paused on item or debtor), draft documents, active stays, or non-zero booking balances are never purged regardless of age and are reported as blocked.
- **Ledger & accounting integrity**: Purged ledger journals are replaced per purged fiscal year by a single balanced carried-forward opening balance journal (`cf-{year}`, grouped by account and debtor) written at `yyyy-12-31 23:59:59Z`. Cumulative trial balances (per account and per debtor) and `BillingInvariants` remain identical before and after maintenance.
- **Batched, resumable, idempotent execution**: `POST /api/maintenance/run` accepts `dryRun`, `batchSize`, and `resumeToken`, persisting checkpoints in `maintenance_checkpoints` and run history in `maintenance_runs` (file-based). Re-running after completion is an idempotent no-op.
- **Index and cache validation**: The same maintenance run (and `POST /api/maintenance/indexes/validate?repair=true|false`) detects and repairs orphaned/missing `_index.json` entries, stale `_cache.json` files, orphaned/stale/missing per-booking `_ledger_index.json` files, and reloads all in-memory caches (`ICacheReload`, `IListPayloadCache`, `IEndpointQueryCache`, `BookingOpenDue`).
- **Access & MCP**: Administrator-only (`DeskAccess`), exposed in Blazor at `/maintenance`, via `HotelDruid.Manager data-maintenance` (PAT-authenticated one-shot CLI for cron / Windows Task Scheduler / Kubernetes CronJob), and in MCP compact mode under the `maintenance` area.


---

## Integration Publish/Subscribe API (`/api/events`)

HotelDruid provides an event-driven publish/subscribe integration API with no internal timers, hosted services, or background polling loops ("no events, no compute; everything stored"):

- **File-based storage (`IKeyValueStore`)**:
  - `integration_events`: immutable event envelopes (`id`, `eventType`, `source`, `direction`, `occurredAtUtc`, `entityType`, `entityId`, `correlationId`, `actor`, `payload`).
  - `event_subscriptions`: pull or outbound-webhook subscriptions (exact types, `booking.*` prefix, or `*`, pluggable format, optional HMAC-SHA256 signing secret never returned in plaintext).
  - `event_deliveries`: per-subscription outbound delivery records (`pending`, `delivered`, `failed`, `dead_letter`, attempt count, last HTTP status and error).
- **No inbound connections required for the hotel desktop app**:
  - Pull subscribers query `GET /api/events?type=...&since=<utc>&format=json|xml|csv`.
  - Webhook subscribers receive inline outbound HTTP POSTs at event time (signed with `X-HotelDruid-Signature: sha256=...`).
  - Failed deliveries are retried via the one-shot endpoint `POST /api/events/deliveries/retry` or `HotelDruid.Manager events-retry` invoked by an external scheduler (cron / Task Scheduler / CronJob).
  - External integrators can submit inbound events via `POST /api/events/inbound`, which are persisted and fanned out inline to matching webhook subscribers.
- **Pluggable formatters (`IEventFormatter`)**: ships with JSON (`application/json`), XML (`application/xml`), and RFC 4180 CSV (`text/csv`), allowing country/compliance formats to be added via DI.
- **Domain event hooks & add-on visibility (`IEventTypeContributor`)**:
  - Core actions emit `booking.created`, `booking.changed`, `booking.cancelled`, `booking.checked_in`, `booking.checked_out`, `payment.recorded`, `invoice.issued`, `privacy.guest_erased`, and `maintenance.completed`.
  - Optional add-ons (such as `fatturapa` and `channels`) contribute their event types only when enabled in `SystemConfiguration`, taking effect at runtime without restart.
- **Retention and GDPR**: `DataMaintenanceService` removes events and their deliveries when a referenced booking or sale chain is purged, while events that reference a retained chain (blocked or not yet expired) are kept, whatever their age, until that chain is purged. Only events that reference no chain still in the store, such as orphaned or system events, are removed by age (with their deliveries) when `occurredAtUtc` is older than the retention cutoff from the Privacy settings (default 10 years). Standalone expired events use the same resumable batch size as chains; counts appear under `integrationEvents` in the preview, run result and run history. GDPR erasure in `PrivacyService` replaces personal data with `Anonymous guest (ANON-XXXXXXXX)` in event payloads that reference the guest directly or through their bookings, while preserving event ids and envelopes. The scrub publishes no additional events beyond `privacy.guest_erased`.
- **Security & MCP**: Admin-gated under `DeskAccess`, supports Administrator PATs with `events:read` / `events:write`, automatically exposed in MCP under the `events` area, and managed via the Admin `/events` Blazor screen.


## Country Compliance Add-On Framework

National hospitality compliance obligations (police guest registration, tourism statistics, municipal/national city tax returns, and country-specific e-invoicing) follow the same lazy add-on architecture as `HotelDruid.Billing.FatturaPA`:

- **Packaged, not loaded by default**: each country pack (starting with `HotelDruid.Compliance.Italy`) builds alongside `HotelDruid.Api` with `ReferenceOutputAssembly="false"` and is loaded via reflection by `CountryComplianceLoader` only when `SystemConfiguration.CountryCode` and the hotel's country pack settings enable it.
- **Per-obligation activation**: individual obligations inside a country pack are switched on independently based on the hotel's registrations, region, and municipality.
- **Two-sided obligation contract** (`HotelDruid.Shared.Compliance.ICountryCompliancePack`):
  - **Collect**: declares required guest/stay/hotel fields (`ComplianceFieldRequirement`). Country-specific guest fields are stored in `ClientStorageModel.ComplianceFields`, rendered on the guest form only while the pack is active, exported in GDPR personal data exports, and erased on GDPR erasure.
  - **Deliver**: declares format, file extension, deadline, frequency, and official spec citation (`ComplianceDeliverySpec`). Missing required fields refuse export with HTTP `400` ("empty is empty", no placeholders).
- **Event-driven & file-based**: generated files and metadata are stored under `<dataRoot>/compliance/<country>/<obligation>/`. No timers or background services run inside the app; external cron/Task Scheduler triggers `POST /api/compliance/{countryCode}/run-due` or `HotelDruid.Manager compliance-run --country IT`.
- **Platform integration**: enabled packs dynamically contribute MCP tools (`CountryComplianceMcpContributor`), pub/sub event types (`CountryComplianceEventTypeContributor`), and statutory GDPR retention holds (`CountryComplianceRetentionRuleProvider`).
- **Italy pack** (`src/HotelDruid.Compliance.Italy/README.md`): covers Alloggiati Web (168-char fixed-width, <=24h, dry-run), ISTAT tourism statistics (pluggable regional channel with Ross1000 XML built-in), Imposta di Soggiorno (periodic municipal CSV + official 1,900-char fixed-width MEF v3 annual declaration due 30 June), and links the existing `FatturaPA` add-on.
- **Germany pack** (`src/HotelDruid.Compliance.Germany/README.md`): covers Meldeschein (§§ 29–30 BMG, foreign guests only since BEG IV, electronic SCA/eID variants, 1-year retention + 3-month destruction window), Destatis/Länder monthly Beherbergungsstatistik (BeherbStatG >= 10 beds, eSTATISTIK.core DATML-RAW XML, >= 25 rooms occupancy), German E-Rechnung (XRechnung 3.0.2 CII validated with the official KoSIT validator, 8-year AO § 147 retention), and municipal Übernachtungssteuer/Bettensteuer/Kurtaxe CSV returns backed by runtime rate tables (`DE.json`).
- **Spain pack** (`src/HotelDruid.Compliance.Spain/README.md`): covers RD 933/2021 guest & contract registration with pluggable police channels (SES.HOSPEDAJES XML, Mossos d'Esquadra for Catalonia, Ertzaintza for Basque Country; 24h deadline, 3-year retention), monthly INE Encuesta de Ocupación Hotelera XML, VeriFactu invoicing records (RD 1007/2023 & Orden HAC/1177/2024 SHA-256 hash chain + AEAT QR URL; taxpayers postponed to 6 Oct 2028 by RDL 43/2026; TicketBAI deferred), and regional tourist tax returns (Catalonia IEET Modelo 950, Balearic ITS) backed by runtime rate tables (`ES.json`).
- **United Kingdom pack** (`src/HotelDruid.Compliance.UnitedKingdom/README.md`): covers Immigration (Hotel Records) Order 1972 (16+ guests, non-British/non-Irish passport & next destination, 12-month retention), HMRC Making Tax Digital (MTD) for VAT digital records & 9-box bridging JSON (`IUkMtdVatProvider` + simulator, dated `GB.json#gb-vat` 20%), Scotland (Edinburgh 5% from 24 Jul 2026, max 5 nights) & Wales (from Apr 2027) local visitor levies, and optional voluntary VisitEngland/ONS occupancy survey; notes UK B2B e-invoicing roadmap (April 2029).
- **Austria pack** (`src/HotelDruid.Compliance.Austria/README.md`): covers MeldeG §§ 5, 10 Gästeverzeichnis (individual & collective Reisegruppen, 7-year retention), monthly Statistik Austria Beherbergungsstatistik XML, federal B2G e-invoicing (ebInterface 6.1 + EN 16931/PEPPOL reuse), RKSV DEP JSON + Beleg-QR behind pluggable `IAustriaRksvSigner` (`DryRunAustriaRksvSimulator`) + FinanzOnline registration, and Ortstaxe CSV backed by dated runtime tables (`AT.json`: Vienna 3.2%->5%, Innsbruck, Salzburg, `at-vat` 10%/20%).
- **Switzerland pack** (`src/HotelDruid.Compliance.Switzerland/README.md`): covers cantonal Meldeschein/Gästemeldung (AIG Art. 16 / VZAE Art. 18) with pluggable cantonal police channels (Zürich, Bern, Genève, Ticino LEAR 24h), monthly BFS HESTA XML (deadline 10th of following month), SIX Swiss Payment Standards v2.3 QR-bill SPC 0200 payloads (QR-IBAN + mandatory structured address Type S + dated CH VAT 8.1%/3.8% from `CH.json`, 10-year retention per OR Art. 958f; eBill open note), and cantonal/municipal Kurtaxe/Beherbergungsabgabe/Taxe de séjour CSV backed by runtime rate tables (`CH.json`).
