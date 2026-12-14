# Desk scripts

These scripts run on the computer where the desk is installed.

- [Load-DemoHotel.ps1](Load-DemoHotel.ps1) loads Hotel Belvedere over the installed hotel. [How it is generated](Load-DemoHotel.md). `-Document` takes the pictures in the root README.
- [Load-DemoResort.ps1](Load-DemoResort.ps1) writes Demo Beachfront for a publisher and its desks. [How it is generated](Load-DemoResort.md). The desks are the hotel-link test: one publisher, a north desk for every building, and one desk per building.

`deploy/build/test.ps1 -Performance` runs Hotel Belvedere and then Demo Beachfront, times a lookup of every entity and a change of a room, a guest, and a stay, and walks the same screens in a browser. The ordinary test run skips that. The times are written into the two documents above.

TODO: The full performance check has not been written into those documents yet.

TODO: Upgrade the resort test and the Demo Beachfront data so a full guest list, stay-charge list, and ledger list are not one file open per row.
