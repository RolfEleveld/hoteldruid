# Desk scripts

These scripts run on the computer where the desk is installed.

- [Load-DemoHotel.ps1](Load-DemoHotel.ps1) loads Hotel Belvedere over the installed hotel. [How it is generated](Load-DemoHotel.md). `-Document` takes the pictures in the root README.
- [Load-DemoResort.ps1](Load-DemoResort.ps1) writes Demo Beachfront for a publisher and its desks. [How it is generated](Load-DemoResort.md). The desks are the hotel-link test: one publisher, a north desk for every building, and one desk per building.

`deploy/build/test.ps1` runs the unit, integration, and booking-finance Playwright suites. The GitHub Actions `windows-test` job runs that script on `windows-latest`. `deploy/build/test.ps1 -Performance` runs Hotel Belvedere and then Demo Beachfront, times a lookup of every entity and a change of a room, a guest, and a stay, and walks the same screens in a browser. The ordinary test run skips that. The GitHub Actions `performance` job runs the same script. On a pull request it measures Hotel Belvedere only (`-BelvedereOnly`) and writes `artifacts/performance/summary.md` plus the raw JSON. The desk writes daily request logs, with correlation ids and `/api/rooms` durations, under `artifacts/performance/logs`. A failed screen walk also saves a Playwright trace under `artifacts/performance/traces`. Demo Beachfront is included when the workflow is started by hand with `full_resort`.

The first lookup of each list is the cold read, after the desk has started and before that collection is in memory. The same lookup again is the warm read. A full guest list, stay-charge list, and ledger list no longer open one file per row on a generated hotel: each large collection keeps a derived `_cache.json` beside the individual entity files, and each ledger day keeps `_snapshot.json` beside the `_seq_*.json` lines. The entity files stay the source of truth. If a cache or snapshot is missing or stale, the desk rebuilds the read from those files.

[Load-DemoHotel.md](Load-DemoHotel.md) holds the measured CI numbers for Hotel Belvedere. [Load-DemoResort.md](Load-DemoResort.md) waits for a manual `full_resort` workflow dispatch or a local `deploy/build/test.ps1 -Performance` run. Those resort numbers are still empty. The root README lists the same todo. Do not invent the times.
