# HotelDruid Blazor Migration - System Architecture

**Date**: 2026-02-15  
**Status**: Design - Ready for Implementation  
**Version**: 1.0

---

## Executive Summary

This document defines the architectural decisions for migrating HotelDruid from a PHP/MySQL monolith to a Blazor WASM frontend with an ASP.NET Core API backend, backed by a file-based key-value store with immutable ledger tracking.

**Key Principles:**
- Explicit data storage (no computed defaults)
- Immutable audit trail via ledger
- Self-healing indexes
- Simple, robust concurrency via in-memory mutexes
- Scalable naming scheme using GUID-base32
- Optional add-ons beside the hotel API: personal access tokens, and channel management with a local agent, a hosted agent, a booking widget, Google Hotels, and Booking.com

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
- Compact: 22 characters per GUID
- No special escaping needed

**Implementation:**
```csharp
public static string GenerateId()
{
    var guid = Guid.NewGuid();
    return Convert.ToBase64String(guid.ToByteArray())
        .Replace("+", "-")
        .Replace("/", "_")
        .TrimEnd('=')
        .Substring(0, 22);
}
```

**Example IDs:**
- `a1b2c3d4e5f6g7h8i9j0k1` (22 chars, unique, URL-safe)

---

## 3. Storage Model: Two Layers

### Layer 1: Mutable State (Current Configuration)

**Collections** (directories under `data/collections/`):
- `rooms/` — current room definitions
- `tariffs/` — current room-rate tariffs
- `guests/` — current guest records
- `templates/` — contract and email templates
- `settings/` — application configuration
- `bookings/` — current booking state

**Structure:**
```
data/
  collections/
    rooms/
      _index.json                      ← Human-readable mapping
      a1b2c3d4e5f6g7h8i9j0k1l2.json   ← GUID-base32 data file
      b2c3d4e5f6g7h8i9j0k1l2m3.json
```

**Index file** (`_index.json`):
```json
{
  "_metadata": {
    "version": "1",
    "lastRebuilt": "2025-12-14T10:00:00Z",
    "collectionName": "rooms"
  },
  "Room-1": "a1b2c3d4e5f6g7h8i9j0k1l2",
  "Room-2": "b2c3d4e5f6g7h8i9j0k1l2m3",
  "Standard-Double": "c3d4e5f6g7h8i9j0k1l2m3n4"
}
```

**Index Characteristics:**
- ✅ Maps human-readable names to GUID-base32 filenames
- ✅ Allows quick lookup without scanning all files
- ✅ Can be **rebuilt on-demand** by scanning data files (self-healing)
- ✅ Updated atomically whenever a new asset is created/renamed

**Data file** (e.g., `a1b2c3d4e5f6g7h8i9j0k1l2.json`):
```json
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1l2",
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
  "id": "a1b2c3d4e5f6g7h8i9j0k1l2",
  "name": "Room-1",
  "capacity": 2,
  "pricePerNight": 50,      // ← Explicit even if it matches config default
  "roomType": "Standard",
  "amenities": []            // ← Can omit empty arrays
}

// ❌ WRONG: Don't omit defaults and apply them at read time
{
  "id": "a1b2c3d4e5f6g7h8i9j0k1l2",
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
  "id": "a1b2c3d4e5f6g7h8i9j0k1l2",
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
  "Room-1": "a1b2c3d4e5f6g7h8i9j0k1l2",
  "Room-2": "b2c3d4e5f6g7h8i9j0k1l2m3"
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
  end
  subgraph tools
    E[HotelDruid.Migration]
  end
  subgraph tests
    F[HotelDruid.Api.Tests]
    G[HotelDruid.Client.Tests]
    H[HotelDruid.Migration.Tests]
  end
  A --> B
  A --> C
  A --> D
  A --> E
  A --> F
  A --> G
  A --> H
  B --> D
  C --> D
  F --> B
  G --> C
  H --> E
```

The project map above is the solution layout. The component and connectivity map, including optional add-ons and TLS, is in [17.1 Component and connectivity map](#171-component-and-connectivity-map).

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

This section reflects the currently implemented on-disk layout in the API.

### 14.1 Standard Collection Storage

All mutable entities are persisted under `dataRoot/collections/{collectionName}` with:
- one `_index.json` for human key to internal id lookup
- one `{id}.json` file per document (id is GUID-base32, 26 chars)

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

The API currently uses three cache layers, each with different scope and invalidation semantics.

### 15.1 Cache Layers Summary

1. Endpoint query cache (Phase 3)
- Scope: API response-building queries (for example list bookings by year, list rooms)
- Keying: endpoint-specific cache key string
- Invalidation: tag-based (`InvalidateTag("rooms")`, `InvalidateTag("bookings")`)
- TTL: configurable (`EndpointQueryCacheTtlSeconds`)

2. Key-value in-memory cache (Phase 1)
- Scope: index and document objects per collection in process memory
- Invalidation: collection invalidation on create/update/delete/rebuild/delete-collection
- Bounds: collection count cap and expiration

3. Cross-instance version invalidation (Phase 2)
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
| `Invoice` | Computed from costs | `Invoice.TotalAmount`, `Invoice.Currency` |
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
  Subscriber -->|TLS gzip JSON feed| Publisher
  Api -->|TLS log lines| Siem
  Manager -->|local health and update| Api

  classDef core fill:#1f4e79,stroke:#0d2a44,color:#ffffff
  classDef optional fill:#8a5a00,stroke:#5c3c00,color:#ffffff
  classDef external fill:#3f3f3f,stroke:#1f1f1f,color:#ffffff
  classDef store fill:#1e6b45,stroke:#0f3d27,color:#ffffff
  class Api,Store core
  class Proxy,Key,Agent,Manager,Host,Widget,Publisher,Subscriber optional
  class DeskUser,Guest,McpClient,BookingCom,Google,IdP,Siem external
  class Store store
```

| Color | Meaning |
| --- | --- |
| Blue | Always-on hotel API, Blazor desk, and data folder |
| Amber | Optional: proxy, Manager, storage key, channel agents, widget, hotel link |
| Dark | Outside the hotel: browsers, MCP, identity provider, Booking.com, Google, SIEM |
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
| Subscriber to publisher | Yes | Gzip JSON hotel-link feed |
| API to SIEM | Yes | Log lines |
| API to data folder | Local disk | Hotel JSON, encrypted when the switch is on |
| Manager to API | Local | Health, stage, switch |

**Scalability notes:**
- Run multiple API replicas behind a reverse proxy/ingress.
- Keep identity and TLS termination outside application code.
- Persist data on durable volumes and plan for backup/restore workflows.
- Add health checks and readiness probes at proxy and API layers.

---

## 18. Getting Started

**Next Steps:**
1. Create `src/HotelDruid.Services/` project
2. Implement `FileKeyValueStore` with unit tests
3. Implement `IRoomRepository` with unit tests
4. Create `/api/rooms` endpoints
5. Wire Blazor UI to API

**Testing Strategy:**
- Unit tests for concurrency (multiple threads)
- Integration tests for file I/O
- HTTP client tests for API endpoints
- Manual testing with Postman

---

## 19. Initial Setup, Configuration, and Assumption Engine (Current)

This section documents the latest implemented behavior for first-run setup, system configuration persistence, and assumption-driven self-healing.

### 19.1 Configuration Persistence Model

- Configuration is persisted in the same file-backed object store pattern as other entities.
- Collection: `system_configuration`
- Logical singleton key: `system`
- Runtime store abstraction: `ISystemConfigurationStore`

Configuration API endpoints:
- `GET /api/system/configuration`
- `PUT /api/system/configuration`
- `DELETE /api/system/configuration`

Export/import integration:
- Export includes a canonical `system_configuration` table when configuration exists.
- Import can ingest `system_configuration` and persist it into the configured data store.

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


## 20. Future Considerations

**Scalability Options** (when/if needed):
- Multi-instance deployment — would need distributed locking or message queue
- Cloud migration — ledger + snapshots make this natural

**Features** (Phases 2+):
- Export/import ZIP packages (canonical format)
- i18n (en, es, it, de)
- Advanced billing logic
- Integration APIs

---

## 21. Software Bill of Materials (SBOM)

For electronic processing, the industry-standard SBOM formats are:
- **SPDX** — broadly used for license and compliance exchange
- **CycloneDX** — broadly used for application security and dependency analysis

For this project, **CycloneDX JSON** is a practical format to embed in documentation because it is both machine-readable and easy to inspect in a fenced code block. The canonical SBOM should still be generated as a build artifact in CI/CD; the embedded example below is an architecture-level snapshot of the current solution structure and direct dependencies.

### 21.1 Embedded CycloneDX Example

```json
{
  "bomFormat": "CycloneDX",
  "specVersion": "1.6",
  "version": 1,
  "serialNumber": "urn:uuid:4d4d7d56-2d69-4d6f-bf70-eef0ea7d7d0b",
  "metadata": {
    "timestamp": "2026-05-23T00:00:00Z",
    "component": {
      "type": "application",
      "name": "HotelDruid",
      "version": "4.10.10",
      "description": "Blazor WebAssembly frontend with ASP.NET Core API backend for hotel management.",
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
      "bom-ref": "pkg:generic/hoteldruid.api@4.10.10",
      "name": "HotelDruid.Api",
      "version": "4.10.10",
      "purl": "pkg:generic/hoteldruid.api@4.10.10",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "application",
      "bom-ref": "pkg:generic/hoteldruid.client@4.10.10",
      "name": "HotelDruid.Client",
      "version": "4.10.10",
      "purl": "pkg:generic/hoteldruid.client@4.10.10",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
    },
    {
      "type": "library",
      "bom-ref": "pkg:generic/hoteldruid.shared@4.10.10",
      "name": "HotelDruid.Shared",
      "version": "4.10.10",
      "purl": "pkg:generic/hoteldruid.shared@4.10.10",
      "properties": [
        {
          "name": "targetFramework",
          "value": "net10.0"
        }
      ]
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
      "bom-ref": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16",
      "name": "Microsoft.AspNetCore.Components.WebAssembly",
      "version": "10.0.16",
      "purl": "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16"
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
    }
  ],
  "dependencies": [
    {
      "ref": "pkg:generic/hoteldruid.api@4.10.10",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.10",
        "pkg:nuget/Microsoft.AspNetCore.OpenApi@10.0.16"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.client@4.10.10",
      "dependsOn": [
        "pkg:generic/hoteldruid.shared@4.10.10",
        "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly@10.0.16",
        "pkg:nuget/Microsoft.AspNetCore.Components.WebAssembly.DevServer@10.0.16",
        "pkg:nuget/Microsoft.Extensions.Localization@10.0.16"
      ]
    },
    {
      "ref": "pkg:generic/hoteldruid.shared@4.10.10",
      "dependsOn": []
    }
  ]
}
```

### 21.2 Architectural Guidance

- Keep the authoritative SBOM as a generated file published with build artifacts, not only as documentation text.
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

What remains is a per-room timeline that separates revenue earned per night, maintenance and renovation, and issue-driven downtime, so room profitability and utilization can be read over time. The hotel manual is `docs/manual`. `deploy/build/manual.ps1` refreshes its pictures from a running desk and writes the HTML guide and the epub.

### How a stay is classified

Classification is computed from the booking fields each time a list is read. It is not stored as its own value. Import follows the same rule: it stores the dates and the status it was given, and the lists apply these predicates. A legacy checkout date is stored as `ActualDepartureDate`. When the source has no checkout, that field stays empty. The planned departure date is never treated as a checkout.

`ValidDates` means both dates exist and departure is after arrival. A stay, before the "today" window is applied, is a booking that is not cancelled, has a room, has `ActualArrivalDate`, and has `ActualGuestCount` greater than zero.

| State | Meaning | Derived when |
| --- | --- | --- |
| Reservation | Confirmed stay, not yet arrived | Not cancelled, valid dates, no `ActualArrivalDate` |
| Arrival | Due in the look-ahead window, not checked in | A reservation whose arrival is from today through today plus the look-ahead days |
| Stay | Checked in and still in house | The stay conditions above, arrival on or before today, and today before the planned departure |
| Departure | Due to leave today | A stay whose planned departure is today. Overdue mode uses departure on or before today |
| Departed | The stay is closed | `ActualDepartureDate` is set. The booking leaves the stay list and the departure list |
| No-show | Did not arrive by the cutoff | Not cancelled, no `ActualArrivalDate`, today is after arrival, and the status says no-show |
| Cancelled | Out of the active lists | The status contains cancel, void, or deleted, or the booking is in `cancelled_bookings` |

When `ActualDepartureDate` is empty, a checked-in booking is a stay while today is before the planned departure, a departure on that date, and an overdue departure after it. It is not checked out by the passage of the date.

Check-in sets `ActualArrivalDate` to today, sets `ActualGuestCount` to 1 when it is missing, and sets status to `CheckedIn` when status is empty. It keeps the room, the client, and the year. No-show sets the status and removes the booking from the arrival list. Check-out sets `ActualDepartureDate` to today and status to `CheckedOut`. `CheckedOutAt` and `CheckedOutByUserId` are not stored. The status and `ActualDepartureDate` are the markers in use.

The lists the desk reads are `GET /api/bookings/reservations`, `GET /api/bookings/arrivals` (with `lookAheadDays`), `GET /api/bookings/stays`, and `GET /api/bookings/departures`. The landing widgets and the booking page both use those four routes. The actions are `POST /api/bookings/{year}/{id}/check-in`, `check-out`, and `no-show`. A payment is a ledger journal on `POST /api/bookings/{year}/{id}/transactions`. `Layer4ApiTests` covers the four lists and the three actions. Still open are tests that an imported booking appears on the right list, and a client test that clicks check-in, check-out, and no-show.

## 23. Identity front

Keycloak is a deployment choice, not a compile-time dependency. `IdentityFrontProbe` calls `GET /api/system/identity-front`.

The result is a front when an identity provider is configured. For OpenID Connect that means `Identity:Provider` is `keycloak`, `entra`, `azuread`, `oidc`, or `ldap` and the API receives a discovery document from `Identity:Issuer`. For localhost Windows accounts, `Identity:Provider` is `windows`. The browser address of the admin console is `Identity:AdminConsoleUrl` and is not used for the probe. Compose maps these from `IDENTITY_PROVIDER`, `IDENTITY_ISSUER`, `IDENTITY_ADMIN_CONSOLE_URL`, and `IDENTITY_ADMINS`.

The identity provider proves who a caller is. It issues `sub`, `iss`, `preferred_username`, `email`, `email_verified`, and `azp`. It does not decide what the caller may do. HotelDruid owns every role. A personal access token is a second credential for the same caller, after Setup allows it. Section 27.

The realm to import is [deploy/container/keycloak/hoteldruid-realm.json](deploy/container/keycloak/hoteldruid-realm.json). It creates the realm `HotelDruid`, the clients `HotelDruid-api` and `HotelDruid-desk`, and the service client `HotelDruid-messages`. The clients need no role mapper. The messages client is a service account with no browser sign-in. Keycloak generates that client's secret at import. The hotel does not store it.

Sign-in is the identity provider. The hotel does not create login accounts and does not call an identity-provider admin API. Roles are assigned inside the hotel, on the Access page.

```mermaid
flowchart LR
  idp[Identity provider]
  token["Token: sub, name, email"]
  idp --> token
  token --> gate[DeskAccessMiddleware]
  gate --> dir["access_principals: roles"]
  dir --> claims[Claims]
  claims -->|checked per path and method| api[API endpoints]
  claims -->|GET /api/me| ui[Any UI]
```

### Access directory

Every caller with a valid token that reaches a guarded route is recorded in `collections/access_principals`, keyed by issuer and `sub`. The record keeps the username, email, client id, `lastSeenAt`, the last path refused with `403`, and the roles assigned in the hotel. A new caller has no roles and is refused, except under the administrator rule below. `lastSeenAt` is written at most once a minute unless the request was denied. The collection stays on this desk: a desk-to-desk export does not carry it.

The Access page lists these records by `lastSeenAt`, newest first. An administrator sees who just tried to sign in at the top and adds or removes roles there. A change takes effect on the caller's next request. Role checks on the request path use an in-memory mask that is replaced as soon as a role is saved.

Each route group or endpoint may declare `[HasRole(...)]` or `.HasRole(...)`. The caller may enter when the profile holds any of those roles. Administrator always passes. `GET /api/me` needs a signed-in caller and no role.

### Administrator rule

A caller is `administrator` when one of these holds:

- The caller matches `Identity:Admins` (`Identity__Admins` or `IDENTITY_ADMINS`), a comma-separated list of usernames, verified emails, or `sub` values. When this list is set, the first-user rule stays off.
- An identity provider is configured, no stored principal holds `administrator`, no `Identity:Admins` is set, the caller is a person, and `collections/access_principals/_bootstrap.json` does not exist. The grant is taken once, under a lock.
- No identity provider is configured (`!DeskAccessGate.Enforced`). The desk is open, as before.

### Roles and claims

A role is a set of claims such as `bookings:read`, `bookings:write`, `rooms:housekeeping`, or `reports:read`. Each API route declares the roles that may open it. `GET /api/me` returns the caller's roles and resolved claims, so any UI can adapt while the API enforces every call. Housekeeping changes a room through `PUT /api/rooms/{id}/condition`.

| Role | What that caller may do |
| --- | --- |
| `administrator` | The whole hotel, including setup and access |
| `clerk` | Reservations, guests, arrivals, stays, the cashier, and reports |
| `room-service` | Read stays and the calendar, change room condition, keep inventory |
| `reports` | Reports and ledger reads only |
| `messages` | The batch inbox, the outbox, and the message cursor. Not a person at the desk |

| What | Where it is kept | Who changes it |
| --- | --- | --- |
| Who may sign in | Identity-provider account, or a localhost Windows account | An identity administrator, or the Windows machine |
| Roles and claims | HotelDruid `access_principals` and role definitions | A hotel administrator, on the Access page |
| Administrator guarantee | `Identity:Admins` | Whoever sets the deployment environment |
| Name on a cash or ledger line | HotelDruid staff register: Users, groups, privileges | The hotel pages, from the imported PHP register |

The staff register is the old list of people who worked the desk. It does not grant access.

When `isFront` is true, the drawer shows Identity, Access, and the staff-register pages for a person whose role includes them. Those pages edit the register. They do not write to the identity provider. The probe does not sign a desk user in. The hotel checks the token.

When Keycloak is absent, or the probe fails, that whole segment stays out of the drawer. The desk is open: every other menu remains. An operator can still open `/identity` and see that no front is deployed.

The API data directory is `HOTELDRUID_DATAROOT`. The container image and compose file set that name. The older `HotelDruid_DATAROOT` spelling is not read on Linux.

The browser cannot read the operating-system account, and it cannot read a Keycloak session that lives on another origin. When a request arrives already authenticated, the API records `preferred_username`, then `name`, then `sub`. When it is not, the desk name stored in this browser under `hoteldruid.deskUser` is sent as `X-HotelDruid-Desk-User` and written on ledger lines that do not already name a person. The person sets that name on Profile. Each private browser keeps its own name, so several people can share one desktop. The footer links to that page and shows the name in force. A signed-in token replaces it. An unnamed caller is left blank. The fallback word admin is not written on a journal.

The host steps that sit beside this model are [Keycloak](docs/keycloak-setup.md), the [deployment runbook](docs/deployment-runbook.md), and [several hotels on one computer](docs/several-hotels.md). The desk chapters for these lists are Reservations and Check-out in the hotel manual.

## 24. Navigation

The drawer in `Layout/NavMenu.razor` is the menu. Rooms and Calendar are on it because the dashboard already works through those pages.

These groups stay because the ledger and the desk still use them:

- Rooms, calendar, bookings, booking costs, booking guests, cancelled bookings, tariffs, periods, assignment rules, extra costs.
- Clients and client data, and the reference lists (nations, regions, cities, document types, family relationships).
- Assets, warehouses, inventory, point of sale, cash registers.
- Expenses, money history, general ledger, chart of accounts. Money history is the cash journal. The ledger is the book. They are not two copies of the same screen.
- Messages, contract templates, external integrations, settings, and setup.

Users, user groups, privileges, group memberships, and user preferences are the imported staff register. A cash row still names a person from that register. They are not the login directory. Section 23 shows them in the drawer only while an identity front is configured. Sessions stays under Communication.

Access is the list of callers who signed in or tried to, newest first, with the roles assigned in the hotel. It is shown only while an identity front is configured and the caller holds `administrator`.

`Shared/NavMenu.razor` was an unused English-only menu and has been removed. `/home` was the unused Blazor template page and has been removed. The unused `/years` maintenance page and `/api/years` are gone; years now grow from the stays themselves. PHP `anni` tables are ignored on import. The desk home is `/`.

Resource keys used by the screens exist in English, Italian, and Spanish. A number of one-off buttons on the older maintenance pages are still literal English (`Add User`, `Change Password`, `Settle & Close Folio`, `Remove from Archive`, `Mark Read`, and similar). Load and Edit on those pages use the shared resource keys.

## 25. Backup and logs

The desk backup is a scheduled call to `POST /api/export/create`, then a download of that zip. The task is `HotelDruid Backup`. It runs as the Windows user who configured it, and only while that user is signed in, so the destination can be a OneDrive folder or a network share. The service account writes the working zip under `C:\ProgramData\HotelDruid\exports` and does not need rights to the destination. How to set the folder, the time, and the retention, and which log files to prune, is the Deploy chapter of [docs/manual](docs/manual/chapters/01-deploy.md).

Application logs are written to the process console. When `HOTELDRUID_LOGDIR` is set, the same lines are also one file per calendar day, `api-yyyyMMdd.log`, in that directory. On the installed desk the console is redirected to `api-startup.log`. A container group has no log directory, so `az container logs` is the console. Each export attempt appends one line to `backup.log`.

## 26. Hotel link

One hotel is one data root. The link stays off until Hotel link is saved, and nothing is written under `link/` until then. The procedures, the conflict table, the size of a first connection, and both fallbacks are [docs/link-replication.md](docs/link-replication.md).

### Desks

One node is the publisher. It is the only node that listens, and the only node that assigns a sequence. Every other node is a subscriber. Subscribers call the publisher. The publisher does not call them.

The call is HTTP. The body is gzip JSON. The shared secret travels in `X-HotelDruid-Link`. A subscriber sends its saves to `POST /api/link/push` and reads the feed with `GET /api/link/feed?after={seq}`. The feed request stays open for up to 25 seconds and returns when a record is committed. The sequence is the order the publisher committed. The time on a record is stored and is not the resume marker. The subscriber keeps the last applied sequence in `link/cursor.txt`.

A desk saves locally, then learns what the publisher did. The same transaction id is one commit. A repeat is not a second stay and not a second ledger line. A room already placed, a stay that overlaps, or a ledger line for a refused stay is refused. The refused stay remains on the desk that took it.

Rooms, stays, guests, money history, and ledger lines are sent. Users, tariffs, and the link settings are not.

A subscriber names the buildings it keeps. An empty list is every building. A phone keeps the guest cards, the rooms of its buildings, stays that have not ended, and the previous guest in each of those rooms. A guest name that is not on the desk is requested and stored under the same id, so a reservation can use it. That guest is not sent back as a new guest.

Hotel link on the publisher lists each subscriber, the last request time, and the sequence that desk has applied. On a subscriber it shows the sequence applied here, and the last time a page arrived that contained records. An empty poll does not move that time.

### Fall-back

The replacement continues the same sequence. Desks keep the publisher name. The name is what moves. The app does not change DNS and it does not run two publishers. The old machine must stop accepting stays before the name points at the new one.

**File backup and restore.** The data root is the backup: rooms, stays, guests, ledger, and `link/`, including the feed and the commit files. Copy it while the app is stopped, or from a disk snapshot, onto the new machine and start the app. The next record continues after the last sequence in that copy. This is the move to larger hardware and the move back, and it is the restore when a backup is the only copy. Stays saved after the backup are not in it. A desk that already applied a sequence past the restored head needs a fresh copy, because a higher cursor skips the new numbering.

**Hot standby.** A subscriber in another building ticks Hot standby. It keeps every building and stores the feed under the publisher’s sequence numbers. A booking is one feed record, pulled once. Heartbeats are not written into the feed. `GET /api/link/status` shows whether the publisher is answering, the sequence applied here, and `upstreamHead`, the publisher sequence from the last feed answer that arrived. Those match when the copy is caught up. `POST /api/link/promote` makes this desk the publisher and leaves the sequence where it is. The call is refused while the copy is behind. Promote reads the stored sequence and does not call the publisher, so the check still works after the publisher is down. A record accepted after that last answer, and never sent, is not on the standby. The SIEM calls promote. After it succeeds, the name moves to this building and the other desks follow it without a new address.

## 27. Add-ons

An add-on is a separate project beside the hotel API. The API loads it. A published desk copies it into its own folder. Personal access tokens and channel management are on `blazor`. Channel management includes the local agent, the hosted agent, the booking widget, the Google Hotels ARI connector, and the Booking.com Connectivity connector. **Assure secure path and storage** is the Setup switch that turns on encrypted storage, encrypted export, and TLS 1.3 for that path. Booking.com depends on that switch and on `HOTELDRUID_HOST_SECURE_PATH=true`. The hotel itself still completes Booking.com onboarding.

### Personal access tokens

The PAT add-on is `src/HotelDruid.Pat`. The API references that project. Desktop, self-contained, and build packages copy `HotelDruid.Pat.dll` into the `pat` folder beside the API.

The feature stays off until an administrator turns on **Allow personal access tokens** on Setup (`PersonalAccessTokensAllowed`). While it is off, every PAT is refused.

A token is a random secret. The hotel stores only a SHA-256 hash under `collections/personal_access_tokens`, with the owner, name, scopes, creation date, last use, expiry, and revoked state. The owner comes from the stored record that matches the hash. A new token is shown once, on `/profile`.

The hotel API accepts `Authorization: Basic` with Base64 of `:{PAT}` and an empty username. `/mcp` accepts `Authorization: Bearer <PAT>`. MCP then passes the same PAT to the hotel API as Basic. On every request the API hashes the PAT and checks expiry, revocation, scopes, and the owner's current roles. The caller gets those roles, limited by the token's scopes. A token never grants more than its user has.

Each API area has `read` and `write`. When a token is saved, only access the user currently has may be stored. The signed-in user creates, lists, changes, and revokes their own tokens on `/profile`, and can revoke all of their own tokens. The PAT section on that page appears only when the allowed feature is on. An administrator on Access can revoke all tokens of a user, or remove the user. Removing a user expires all of that user's tokens. When a user's roles are reduced, every token with more access than the remaining roles expires. A token that still fits stays valid. After roles are added again, the user can change an expired token's expiration or allowed access on Profile.

The operator notes are [docs/pat.md](docs/pat.md). MCP use is [docs/mcp.md](docs/mcp.md).

### Channel management

OTA and channel management is the add-on `HotelDruid.Channels`. PAT is a requirement for PAT sign-in of the local agent, and PAT is already in place.

Already on `blazor`, in the hotel itself:

- Slice 1: one booking path, `BookingService`, for desk saves, imports, the hotel link, and outside requests. An outside request waits as an Incoming booking on Received. Each booking gets a running `ConfirmationNumber`.
- Slice 2: tariff arrival days, minimum and maximum nights, a guest minimum, priority before specificity, and Daily, Weekly, and Monthly rate units. Version 4.10.10. Section 28.
- Slice 3: a Base58 confirmation code `XXX-XXX` from the running number, accepted with the booking dates, and a QR on confirmations.

The current MCP tools `submit_channel_request` and `confirm_channel_request` place an outside request on the inbox and confirm it. They use the shared booking path. They are the desk tools already in the API.

Slice 4 is the add-on itself. The library is `src/HotelDruid.Channels`. The local agent is `src/HotelDruid.Channels.Agent`. Desktop, self-contained, and build packages copy the agent into the `channels` folder beside the API. The feature stays off until an administrator turns on **Allow channel management** on Setup (`ChannelManagementAllowed`). Turning it on creates the hotel channel key pair and a stand-in channel.

The local agent runs every five minutes: a Windows scheduled task as Local Service, or a Linux systemd timer or cron job. It calls the hotel on loopback. Service-account mode sends `X-HotelDruid-Channel-Agent: local` and no PAT. PAT mode reads a token file readable only by that account and sends `Authorization: Basic` with Base64 of `:{PAT}`. Agent routes accept only loopback. The stand-in connector queues reservation-style requests; a tick stores them as deliveries.

Slice 5 stores room types and offers in the same file collections. A room type groups hotel rooms; a room belongs to one type. Rate plans stay the tariffs assigned to each room. An offer is a room type sold with one Daily tariff assigned to every room of that type. Weekly and Monthly tariffs stay on the desk.

Slice 6 stores channel sets and derives availability per channel. A set names the Daily offers one channel sells, with an optional allotment and a closed stop-sell. Free rooms come from occupying stays. Departure morning is free. Blocked and maintenance rooms are not sold. An agent tick writes a snapshot under `collections/channel_availability`.

Slice 7 saves incoming OTA reservations through `BookingService`. A tick assigns a free room of the offer. A reservation that needs approval stays Incoming on Received. An instant booking is confirmed when the channel does not need approval. A conflict waits on Received without a room. The same channel and booking reference is stored once. Availability is written again after the stay is saved.

Slice 8 adds MCP tools for channels, the unified Received inbox, and confirmation lookup. `MessageAutomation` stays. When it is on, `POST /api/dispatch/process` and `process_channel_inbox` confirm complete Incoming bookings from outside requests through `BookingService`. Incomplete stays and overlaps stay on Received. `list_channels`, `read_channel`, and `list_channel_bookings` read the channel add-on and say so when channel management is off. `list_inbox`, `confirm_inbox_booking`, `decline_inbox_booking`, and `find_booking_by_confirmation` work on the hotel booking path. The tools call the hotel HTTP API, so PAT scopes and roles still apply.

Slice 9 adds the landing widget. Home shows Channel bookings only while channel management is on. Each activated channel lists its last bookings. The count defaults to 3 and follows the same visible-count setting as the other landing widgets. The widget also shows the Incoming waiting-list count and opens Received.

Slice 10a adds the hosted agent `src/HotelDruid.Channels.Host` and an outbound bridge on the local agent. The hotel opens HTTPS WebSockets to the hosted agent with a hotel token. The hotel needs no inbound channel port. Envelopes are typed JSON events. Delivery state moves only after the hotel confirms the action. Availability and rate snapshots stay cached until they expire or a newer hash arrives. Instant bookings are refused while the hotel is offline. Reservation-style requests are encrypted with the hotel public key and stay pending until `pending.acked` or expiry. Tokens are SHA-256 hashes in three roles: hotel, OTA, and rate-limited web form. The availability horizon defaults to 90 nights and can be set up to 730. The container image is `deploy/container/Dockerfile.channels-host`.

Slice 10b adds the self-hosted booking widget on that hosted agent. A web-form token quotes a stay from the cached availability and daily offer rates. A missing or expired snapshot is refused. `/widget` and `/book` are the landing page, including Google Free Booking Links query parameters. `/widget/embed.js` mounts the widget on the hotel website. `AllowedWidgetOrigins` sets CORS. Submission reuses the hosted request path: online work waits for the hotel action, offline reservations stay encrypted as `pending_at_agent`, and offline instant bookings return `hotel_offline`. Guest details are not stored in readable form on the hosted agent.

Slice 10c adds the Google Hotels ARI connector on that hosted agent. An administrator stores one Google target per hotel as a JSON file: partner and account id, Google hotel id, channel, base URL, landing page, horizon, and property metadata. Google uses the same known horizon as Booking.com: 370 nights, minimum 365. When a changed availability or rate snapshot arrives, the hosted agent builds UTF-8 `Transaction`, `OTA_HotelInvCountNotifRQ`, `OTA_HotelRateAmountNotifRQ`, and `OTA_HotelAvailNotifRQ` messages from the cached snapshots. Consecutive identical nights are coalesced. Nightly amounts match `HostQuote`. Messages stay under 5 MB. A missing or expired snapshot is refused. The generated payload hash is compared with the last acknowledged hash. `lastPushedHash` and `lastSuccessUtc` move only after HTTP 2xx and an XML body with no `<Errors>` or `<Issues>`. Dry-run validates the XML and does not send it. `GET /api/host/google/landing-pages/{hotelId}` returns the `<PointsOfSale>` feed for `/book`.

Slice 10d adds the Booking.com Connectivity connector on that hosted agent. An administrator stores one Booking.com target per hotel as a JSON file: Booking.com hotel id, channel, room-type and rate-plan maps, endpoint base URLs, currency, horizon, `enabled`, and `dryRun`. Machine-account credentials come from `HOTELDRUID_HOST_BOOKING_USERNAME` and `HOTELDRUID_HOST_BOOKING_PASSWORD` (or host config). They are never written to the JSON files. When a changed availability or rate snapshot arrives, the hosted agent builds UTF-8 OTA 2003B `OTA_HotelInvCountNotifRQ`, `OTA_HotelRateAmountNotifRQ`, and `OTA_HotelAvailNotifRQ` messages from the cached snapshots, mapped to Booking.com room and rate ids. The Booking.com and Google channels publish 370 nights and never less than 365. The hotel default horizon stays 90 nights. A cached snapshot shorter than 365 nights is refused. Consecutive identical nights are coalesced. Nightly amounts match `HostQuote`. A missing or expired snapshot is refused. The generated payload hash is compared with the last acknowledged hash. `lastPushedHash` and `lastSuccessUtc` move only after HTTP 2xx and an XML body with no `<Errors>`, `<Error>`, or `<fault>`. Dry-run validates the XML and does not POST it.

The same connector polls `OTA_HotelResNotif` and `OTA_HotelResModifyNotif` for new bookings, modifications, and cancellations. Each reservation is handed to the existing hosted request path: online WebSocket pass-through while the hotel is connected, or the encrypted offline pending queue while it is offline. Instant bookings stay refused while the hotel is offline. The pair of channel id and booking reference, plus the event, is stored once. Booking.com is acknowledged only after the hotel action or durable encrypted persistence. A failed handoff leaves the reservation unacknowledged so Booking.com can retry. Guest details are not stored in readable form on the hosted agent.

The operator notes are [docs/channels.md](docs/channels.md). MCP use is [docs/mcp.md](docs/mcp.md).

Still planned:

- Later slices: further OTA connectors.

## 28. Tariffs

A room price is a tariff assigned to that room, for a stay and a guest count. Version 4.10.10 stores the rules on the tariff. Matching and pricing live in `TariffRules` and `TariffResolutionService`. The desk edits them on Tariffs. `GET /api/tariffs/resolve` and booking create, update, and check-in use the same resolution.

Collections: `tariffs`, `tariff_assignments`, `tariff_seasons`. An assignment binds a tariff to a room (`TargetType` `Room`). A quote needs an assigned active tariff on the room. Inactive tariffs are skipped. `GET /api/tariffs` lists by priority, highest first, then name.

### Matching

A stay matches when departure is after arrival, and all of these hold:

- **Arrival days.** `ArrivalDaysMask` when stored, otherwise the older `WeekdaysMask`. Bits are Monday 1, Tuesday 2, Wednesday 4, Thursday 8, Friday 16, Saturday 32, Sunday 64. Empty or 0 means any day. The mask applies to the arrival weekday.
- **Nights.** `MinNights` and `MaxNights` when greater than zero. Empty or zero means no bound.
- **Guests.** `MinGuestCount` when greater than zero. Guest count is at least 1.
- **Rate unit.** Daily matches any length. Weekly matches only when the nights are a multiple of 7. Monthly matches only when departure is arrival plus a whole number of calendar months. If the arrival day does not exist in a later month, for example 31 January, the month ends on the last day of that month.

`ApplicabilityMode` is stored and returned. The Tariffs page derives it from the arrival days, nights, and guest minimum. Matching uses the fields above.

When a Weekly or Monthly tariff does not match the stay length, that tariff is skipped. The next matching tariff by the order below applies, usually a Daily tariff.

### Order

Among matching tariffs assigned to the room, the highest `Priority` wins. Equal priority uses specificity: an exact night length (`MinNights` equal to `MaxNights`) first, then any length rule or a Weekly or Monthly unit, then a set arrival-day list, then a guest minimum. If those are still equal, tariff id order decides.

### Price

`RateUnit` is `Daily` (default), `Weekly`, or `Monthly`. An existing tariff without a rate unit is Daily. Existing tariffs keep their stored fields.

`PricePerNight` holds the unit price: per night when Daily, per week when Weekly, per month when Monthly. A Daily stay costs nights times that price. A Weekly stay of whole weeks costs weeks times the weekly price. A Monthly stay of whole calendar months costs months times the monthly price.

`PricePerPerson` stays per night for all three units. Extra guests are the guest count minus one. The extra-person charge is nights times extra guests times `PricePerPerson`.

A season on that tariff applies when the arrival date is inside `StartDate` through `EndDate`. The first such season in the store adjusts the unit price: `FixedOverride` replaces it, `AmountAdjustment` adds a flat amount, otherwise the value is a percentage. The extra-person price is unchanged. The stay charge posted on the booking is the computed total.

The desk chapters for these rules are [Rates](docs/manual/chapters/12-rates.md). `TariffRulesTests`, `TariffRateUnitApiTests`, and `TariffResolutionApiTests` cover matching, order, units, fall-through, extra-person pricing, and seasons.

## References

- [Architecture Decision Log](ARCHITECTURE.md) (this file)
- Implementation code in `src/HotelDruid.Api/`
- Personal access tokens in `src/HotelDruid.Pat/` and [docs/pat.md](docs/pat.md)
- Channel management in `src/HotelDruid.Channels/` and [docs/channels.md](docs/channels.md)
- Tariff rules in `src/HotelDruid.Api/Services/TariffRules.cs` and `TariffResolutionService.cs`

