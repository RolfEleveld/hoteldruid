# Hotel link

A hotel can run more than one desk. One node is the publisher. Every other node is a subscriber. Subscribers call the publisher. The publisher does not call them, so a phone, a tablet, or a desk behind a guest network can join as long as it can reach the publisher’s HTTP address.

The same channel carries hotel records and, later, log lines for a SIEM. A slow or distant link is normal. The publisher is the only node that decides the order of events.

While the link is off, a single hotel behaves as it does today. No folder is written, and no request waits on another machine.

## Roles

| | Publisher | Subscriber |
|---|---|---|
| Reachable on HTTP | Yes | No |
| Holds the feed | Yes | No |
| Applies a local save immediately | Yes | Yes |
| Decides conflicts | Yes | No |
| Opens connections | Listens | Outbound only |

A subscriber sends its own changes to `POST /api/link/push`. It learns everyone else’s changes, including its own coming back, from `GET /api/link/feed`. A heartbeat on `POST /api/link/heartbeat` is not a hotel record. It only proves the path is up.

The desk setup page is **Hotel link**, under Setup. It shows whether the publisher answers, which subscribers have been seen, and how many records were sent and received in the last minute. A count of zero is a quiet link, not a dead one. The colour of the connection is separate from the count: live when records moved, quiet when the path is up and the count is zero, down when the path has missed its window, waiting when a publisher has not yet seen a subscriber.

## What is sent

Each local save becomes one transaction. The id is chosen by the node that saved it and does not change when the transaction is sent again.

| Kind | Meaning | Applied to the hotel files |
|---|---|---|
| `upsert` | Create or replace a document, keeping its id | Yes |
| `delete` | Remove a document | Yes |
| `ledger` | One ledger line, keeping its id | Yes, append only |
| `log` | A line for shipping or a SIEM | No. Filed under `link/siem` |
| `resolution` | The publisher refused a transaction | No. Shown to the desk that sent it |

The first records on the channel are rooms, bookings, clients, and money history, plus every ledger line those saves produce. Users, settings, tariffs, and the link settings themselves stay on the node that wrote them. Adding another collection later is a new row in that list, not a new channel.

A save that arrived from the feed is written with replication suspended. The store and the ledger do not put that write back on the outbox. A subscriber that applies another desk’s booking does not publish it again.

## Acknowledgement and resend

The publisher appends an accepted transaction to the feed and sends that same record back on the push response. The subscriber treats that echo, or the same transaction id on a later feed read, as the acknowledgement. The local save is not the acknowledgement.

Until the echo or a resolution arrives, the transaction stays in `link/outbox`. The next attempt uses the same transaction id. The publisher remembers the id. A repeat is the same commit, not a second booking and not a second ledger line.

If the HTTP call fails, the next attempt is immediate. If the publisher answered but the echo was not in that answer, the subscriber waits the acknowledgement timeout (default 20 seconds) and sends it again. A resolution is final: the transaction is not sent again.

Push and feed bodies are gzip when the other side accepts it. A batch holds at most 100 transactions. The feed is resumed with `after={seq}`, so a dropped connection continues from the last sequence that was applied. A long poll (up to 25 seconds) lets a quiet distant link hold one connection instead of hammering the publisher.

## Conflicts

The publisher is the authority. Each desk saves locally so the desk keeps working while the link is slow, then learns what the publisher did.

The check ignores the same document id, so a repeat or an edit of the same stay is not a conflict with itself.

| Case | Publisher | What the subscriber is told |
|---|---|---|
| Same transaction id again | Return the original feed entry | Echo. The outbox entry is done |
| Room name and house already used by another id | Refuse | `room-place-taken`, with the room that kept the name |
| Booking overlaps another stay on the same room | Refuse | `booking-overlap`, with the stay that kept the room |
| Ledger line whose booking was refused, or is not on the publisher | Refuse | `booking-rejected` |
| Ledger line id already stored | Keep the stored line | Echo. Nothing is appended |
| Two edits of the same client | Both are ordered. The later sequence is the stored client | Echo each edit. The earlier text remains in the feed |
| Delete, then a later edit of that id | The later sequence wins | Echo |

A refused booking is left on the desk that took it, with the reason on Hotel link. It is not on the publisher and it is not sent to the other desks. The desk can see who won. This slice does not delete the local stay on its own: the guest may already have been told, and removing it is a clerk’s decision.

Cancelled and no-show stays do not occupy the room.

Clients are last-writer-wins in publisher order. They are not refused. Guest records are shared on purpose; see sharding.

## Sharding

A chain has one publisher for every building. A subscriber names the house numbers it keeps (`HouseNumber` on the room, the same free text the desk already uses, such as `A` or `B1`). An empty list means every building.

| Record | Scope | Who receives it |
|---|---|---|
| Client, money history, log line | Shared | Every subscriber |
| Room with a house, booking in that room, ledger line of that booking | House | The publisher, subscribers with an empty list, and subscribers that named that house |
| Room with no house, booking whose room is unknown, ledger line with no booking | Hotel | The publisher and subscribers with an empty list |

A booking or a ledger line does not store a house. The house is copied onto the transaction when it is queued, from the room on the booking. A subscriber never asks the publisher for another building’s stays. Shared guests still arrive, so a guest known at one house can be found at another. That split can change later without changing the feed: guests would move from shared to house, and old sequences would stay as they were.

The publisher still stores every building. It is the chain copy.

## How a desk joins

1. On the publisher, open Hotel link, choose Publisher, set a shared secret, leave buildings empty, and save.
2. On each other desk, choose Subscriber, set the same secret, set the publisher’s address (`https://hotel.example/`), and list the house numbers that desk keeps. Leave the list empty only for a desk that should hold every building.
3. The subscriber calls the publisher. The publisher’s Hotel link page lists it. A green or amber dot with a zero count means the path is up and idle.

The channel routes accept the shared secret in `X-HotelDruid-Link`. They do not use a desk login. When Keycloak is on, those four routes stay open to the secret and the setup routes stay administrator-only:

- `POST /api/link/push`
- `GET /api/link/feed`
- `POST /api/link/heartbeat`
- `POST /api/link/log`

`GET` and `PUT /api/link/settings`, `GET /api/link/status`, and `POST /api/link/sync` are the desk. Sync runs one push and one pull immediately. The background worker does the same on the poll interval.

The secret is compared by its SHA-256, so the check does not stop at the first different character. The status payload never includes the secret. The settings payload does, because the administrator copies it to the other desks.

## Files

Under the hotel data root, only when the link is on:

| Path | Role |
|---|---|
| `link/settings.json` | This node’s role, secret, publisher address, houses |
| `link/outbox/` | Transactions not yet acknowledged |
| `link/feed/` | Publisher only. One file per sequence |
| `link/commit/` | Publisher only. Transaction id to the feed entry, so a resend is idempotent |
| `link/cursor.txt` | Last applied sequence |
| `link/peers.json` | Publisher’s last sight of each subscriber |
| `link/conflicts.json` | Resolutions for this node |
| `link/siem/` | Log lines pulled from the feed |

Documents keep the id they had on the desk that created them. Replication uses `Put`, which writes that id, because `Create` would mint a new one and split the stay in two.

## Single hotel

`Enabled` defaults to false. The store and the ledger wrappers check that flag and return. Existing API tests, which never turn the link on, still create bookings, post ledger lines, and read them back from the one data root.

## Tested scenario

The scenario starts three API processes on this machine, each with its own data root:

- Publisher on `http://127.0.0.1:18771`
- North desk (subscriber, all buildings) on `http://127.0.0.1:18772`
- East wing (subscriber, house `East` only) on `http://127.0.0.1:18773`

They speak only over HTTP, with gzip, the shared secret, and the sync route. The test is `LinkReplicationTests` in the API test project.

What it checks:

1. Before any hotel record, the north desk heartbeats. Both sides show a quiet connection: sent and received in the last minute are 0, and the connection is up. The publisher lists the north desk.
2. The north desk’s first sync is aimed at a closed port. The room stays pending. After the address is corrected, the same transaction is accepted once.
3. The north desk creates the East room, the West room, a guest, and a stay in the East room. The publisher and the east wing receive the East room, the guest, the stay, and the ledger lines of that stay. The east wing does not receive the West room.
4. The east wing books the same East room on the same nights. The publisher refuses it with `booking-overlap` and refuses that stay’s ledger lines with `booking-rejected`. The east wing shows the conflict and the stay that won. The publisher and the north desk do not take the losing stay.
5. A second sync from the east wing does not append those applied records again. The publisher’s feed length stays the same.
6. A log line posted on the north desk is filed on the east wing and is not a hotel document.
7. With the link left off, creating a room writes no `link` folder. The existing booking, stay, ledger, and role-token suites still pass.

The stay in the scenario carries a prepaid amount, so the ledger lines are the deposit. A booking with no price and no prepayment posts no lines; that is the desk’s normal rule, and the link does not invent any.

The scenario passed on this branch: the quiet connection, the resend, the East-only desk, the single accepted stay, the same ledger line ids, the refused overlap, a second sync that does not lengthen the feed, the log line, and a hotel with the link left off.

## Later

- More collections (tariffs, cash, documents) join the same feed once their conflict rule is written down.
- Guests can move from shared to a house without a new protocol.
- The feed can be trimmed after every subscriber’s cursor has passed a sequence. Until then the publisher keeps it, so a desk that was off for days can catch up.
- A refused stay is still waiting for a clerk. A later step can offer “drop this stay” once the desk has shown the winner.
