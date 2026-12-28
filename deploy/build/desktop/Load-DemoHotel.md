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

Paste the Belvedere columns from the job artifact into the section below. Leave the section empty until those live numbers are copied. Do not invent them.

<!-- performance -->
The performance check has not been copied into this document yet. Take the numbers from the GitHub Actions `performance` job artifact.
<!-- /performance -->
