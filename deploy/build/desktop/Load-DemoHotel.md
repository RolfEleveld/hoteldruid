# Hotel Belvedere

`Load-DemoHotel.ps1` replaces the hotel on this computer with Hotel Belvedere, for training. It exports the current hotel first. The last line of the window is that export, under the current user's Temp folder. Run it in an administrator PowerShell on the desk that should receive the demo. Do not load it over a hotel that is already in use unless that export path has been kept.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Load-DemoHotel.ps1
```

`-Document` takes pictures after the demo is answering: the desk, the reservations, the rooms, the calendar, and the ledger. The files replace `docs/readme`, which the root `README.md` shows. Start the command in the checkout. The installed copy uses the current directory to find that checkout. The copy in this folder does the same when the generator is already installed under `C:\ProgramData\HotelDruid\app\scenario`.

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Load-DemoHotel.ps1 -Document
```

The range is taken from this computer's clock: five years back and six months ahead. The default is 20 rooms at about two thirds occupied. The rooms are split across two floors. The same seed writes the same pattern. Stays that have already left are checked out. Stays that began before today and are still open are in house. Today and later stay confirmed.

Each stay can carry breakfast, parking, a minibar, a bicycle, half board, a late checkout, a baby cot, and city tax. A few stays are cancelled, and some rooms are closed for maintenance. The generator is `HotelDruid.Scenario`, invoked as `--replace` with `--rooms`, `--occupancy`, and `--seed`.

Reload the browser after the script finishes. The open page still shows the previous hotel until it is reloaded.

## Performance

The GitHub Actions `performance` job writes the measured tables to `artifacts/performance/summary.md` and to the job summary. On a pull request that job measures Hotel Belvedere only. `deploy/build/test.ps1 -Performance` does the same locally, and continues with Demo Beachfront unless `-BelvedereOnly` is passed.

The first lookup is the cold read. The same lookup again is the warm read. Generated Hotel Belvedere writes a derived `_cache.json` in each collection and a `_snapshot.json` in each ledger day, so a full guest list, stay-charge list, and ledger list are not one file open per row. Individual guest, charge, and ledger line files stay on disk. A missing or stale cache is rebuilt from those files.

The section below holds the measured Hotel Belvedere tables copied from the GitHub Actions `performance` job artifact. A later run of that job writes updated tables to `artifacts/performance/summary.md`. Do not invent the times.

<!-- performance -->
## Performance

Taken on runnervm8z2it at 2026-12-28 19:53. `deploy/build/test.ps1 -Performance` starts Hotel Belvedere on its own port, measures lookup and change, stops it, then does the same for Demo Beachfront. The ordinary test run does not start these hotels and does not include these numbers.

Writing Hotel Belvedere took 13.00 s.

A lookup is the time until the whole list has arrived. The first lookup is the cold read. The same list is then asked again on the running desk. A change is the save and the following read of that same record. On the resort, the later columns are how long a subscriber took to show a change made on the publisher. A screen time starts when the desk is already open, except Home, which includes opening the program.

Generated hotels keep every guest, stay charge, and ledger line in its own file. A derived collection cache and a daily ledger snapshot let the cold full lists avoid one file open per row. If those derived files are missing or stale, the desk reads the row files and writes the derived files again.

### Lookup

| Entity | Belvedere |
| --- | --- |
| Rooms | 22 ms · 20 |
| Assets | 11 ms · 4 |
| Warehouses | 5 ms · 3 |
| Inventory | 11 ms · 30 |
| Tariffs | 10 ms · 1 |
| Tariff assignments | 2 ms · 0 |
| Tariff seasons | 3 ms · 0 |
| Cash registers | 4 ms · 1 |
| User groups | 2 ms · 0 |
| Users | 3 ms · 0 |
| Settings | 2 ms · 0 |
| Guests | 451 ms · 14281 |
| Periods | 4 ms · 0 |
| Extra costs | 2 ms · 0 |
| Assignment rules | 1 ms · 0 |
| Stays | 226 ms · 8937 |
| Stay groups | 39 ms · 0 |
| Stay charges | 272 ms · 22225 |
| Stay guests | 218 ms · 15340 |
| Cancelled stays | 18 ms · 734 |
| Expenses | 9 ms · 209 |
| Point of sale | 3 ms · 0 |
| Money history | 2 ms · 0 |
| Messages | 2 ms · 0 |
| Contract templates | 9 ms · 18 |
| Ledger accounts | 8 ms · 8 |
| Ledger lines | 645 ms · 69132 |

### The same lookup again

| Entity | Belvedere |
| --- | --- |
| Rooms | 3 ms · 20 |
| Assets | 1 ms · 4 |
| Warehouses | 1 ms · 3 |
| Inventory | 3 ms · 30 |
| Tariffs | 1 ms · 1 |
| Tariff assignments | 0 ms · 0 |
| Tariff seasons | 0 ms · 0 |
| Cash registers | 0 ms · 1 |
| User groups | 0 ms · 0 |
| Users | 0 ms · 0 |
| Settings | 0 ms · 0 |
| Guests | 9 ms · 14281 |
| Periods | 1 ms · 0 |
| Extra costs | 1 ms · 0 |
| Assignment rules | 0 ms · 0 |
| Stays | 24 ms · 8937 |
| Stay groups | 1 ms · 0 |
| Stay charges | 4 ms · 22225 |
| Stay guests | 4 ms · 15340 |
| Cancelled stays | 1 ms · 734 |
| Expenses | 0 ms · 209 |
| Point of sale | 1 ms · 0 |
| Money history | 0 ms · 0 |
| Messages | 0 ms · 0 |
| Contract templates | 4 ms · 18 |
| Ledger accounts | 1 ms · 8 |
| Ledger lines | 27 ms · 69132 |

### Change

| Change | Belvedere | Publisher | Seen on north | Seen on the building desk |
| --- | --- | --- | --- | --- |
| Room | 35 ms | — | — | — |
| Guest | 15 ms | — | — | — |
| Stay | 40 ms | — | — | — |

### Screens

| Screen | Belvedere |
| --- | --- |
| Home | 1.44 s |
| Rooms | 1.21 s, change 430 ms |
| Guests | 728 ms, change 115 ms |
| Stays | 526 ms, change 1.44 s |
| Calendar | 798 ms |
| Ledger | 608 ms |
| Extra costs | 440 ms |
| Assets | 408 ms |
| Warehouses | 441 ms |
| Hotel link | 435 ms |

### What was confirmed

- belvedere saved a room and the following read matched.
- belvedere saved a guest and the following read matched.
- belvedere saved a stay and the following read matched.
<!-- /performance -->
