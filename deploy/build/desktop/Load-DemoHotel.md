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

TODO: Run the full performance check (`deploy/build/test.ps1 -Performance`) and write the measured times into this document and into Load-DemoResort.md.

TODO: Upgrade the resort test and the Demo Beachfront data so a full guest list, stay-charge list, and ledger list are not one file open per row.
