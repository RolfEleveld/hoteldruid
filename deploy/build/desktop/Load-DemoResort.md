# Demo Beachfront

`Load-DemoResort.ps1` writes a resort a publisher can share with other desks. It does not stop the installed HotelDruid service and it does not replace `C:\ProgramData\HotelDruid\data`. The files go to `C:\ProgramData\HotelDruid\demo-resort` unless another folder is passed.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Load-DemoResort.ps1
```

That writes the hotel and then starts every desk: the publisher, the north desk, and one server for each building. `-FilesOnly` writes the folders and leaves them stopped. The process ids are in `demo-resort.pids`. Stop them with:

```powershell
Get-Content "$env:ProgramData\HotelDruid\demo-resort\demo-resort.pids" | ForEach-Object { Stop-Process -Id $_ }
```

The same seed writes the same hotel. A full run is five buildings, one hundred rooms in each, ten years back and six months ahead. That is a large folder. `-Buildings`, `-RoomsPerBuilding`, `-Years`, and `-AheadMonths` shrink it.

## How the hotel is generated

The hotel is Demo Beachfront. The buildings are Dune, Palm, Reef, Cove, and Pier.

| Building | What it is |
|---|---|
| Dune | Beachfront rooms with a terrace on the sand |
| Palm | Garden wing, one row back from the beach |
| Reef | Family wing beside the pool |
| Cove | Quieter rooms above the cove |
| Pier | Suites toward the jetty, where the water toys leave |

Each building has rooms `101`–`150` and `201`–`250`, named `Dune-101` and so on. Most rooms sleep two. Every fifth room sleeps three, and every tenth sleeps four.

Nights up to today are filled to about 78%. June through September run nearly full. November through March are quieter. April, May, and October sit between them. The generator scales that shape until the history lands on 78%. Stays are mostly a week, with a spread from two nights to two weeks. Months still ahead of today are thinner: the book is not full half a year out.

Twenty percent of a year's stays belong to guests who come back. Each of those guests has one stay a year, in the same building, within a few days of the same date, for about the same length. The other stays are new guests. A party is two, three, or four people.

Rentals are charged on the stay: beach chair, terrace chair, beach umbrella, towel, jet ski, paddle board, kayak, snorkel set, cabana, and bicycle. Jet skis, boards, kayaks, snorkels, and cabanas are summer hires. Breakfast is on some stays. Tourist tax is on every stay. The beach hut holds the chairs and towels. The water-sports store is on Pier.

The price of a night is kept on the stay. A checked-out stay is paid. A stay that has not left can carry a deposit of about thirty percent.

## The desks

This is the hotel-link test, with one wing desk for every building. The automated test starts three hotels: a publisher on `127.0.0.1:18771`, a north desk on `18772` that keeps every building, and an east wing on `18773` that keeps only the house `East`. North creates a room and a stay, the east wing receives that stay and not the other building, and a second stay on the same nights is refused. The shared secret on every desk is what lets them in. The test leaves the secret as `test-secret` and uses the sync route.

This demo uses that same shape. The secret here is `demo-beachfront`. The publisher listens on port `5080`. North is the next port and names no building, so it keeps Dune, Palm, Reef, Cove, and Pier. Each building then has its own desk, the way East keeps only East:

| Desk | Role | Buildings | Port |
|---|---|---|---|
| publisher | Publisher | Every building | 5080 |
| north | Subscriber | Every building | 5081 |
| dune | Subscriber | Dune | 5082 |
| palm | Subscriber | Palm | 5083 |
| reef | Subscriber | Reef | 5084 |
| cove | Subscriber | Cove | 5085 |
| pier | Subscriber | Pier | 5086 |

The publisher folder holds the rooms, the guests, the stays, the rentals, the ledger, and the feed. A wing desk starts empty and calls the publisher. It receives the guests, its own rooms and stays, and not another building's rooms. North receives every building. A stay the publisher already has on those nights is refused on the desk that sent it, and the other desks do not take it.

The feed is what a subscriber reads from the first sequence. `-SkipFeed` writes the hotel without that history, so a new desk only sees records saved after it connects.

## Performance

The GitHub Actions `performance` job measures Demo Beachfront when the workflow is started by hand with `full_resort`. A pull request measures Hotel Belvedere only, because the full resort needs a large disk and a long run. `deploy/build/test.ps1 -Performance` writes both hotels. The job artifact `hoteldruid-performance-<run>` holds `summary.md` and the raw JSON.

The first lookup is the cold read. The same lookup again is the warm read. Demo Beachfront writes one JSON file per guest, stay, stay charge, and ledger line, and also writes a derived `_cache.json` in each collection and a `_snapshot.json` in each ledger day. A cold full guest list, stay-charge list, and ledger list then reads those derived files instead of opening every row. The row files stay the source of truth. If a cache or snapshot is missing or stale, the desk rebuilds the read from the row files.

Paste the publisher and desk columns from a `full_resort` run into the section below. Leave the section empty until those live numbers are copied. Do not invent them.

<!-- performance -->
The resort performance check has not been copied into this document yet. Take the numbers from a GitHub Actions `performance` run with `full_resort`.
<!-- /performance -->
