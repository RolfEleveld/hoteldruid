# HotelDruid

HotelDruid 4.10.12 is updated work from the original HotelDruid. The desk is Blazor. The hotel is an ASP.NET program. The people at the desk use a browser. The hotel itself is a set of individual files on that computer. There is no database.

## Description

The desk is a Blazor WebAssembly client. The program behind it is an ASP.NET Core API. Both are .NET. The API keeps the rooms, the stays, the guests, and the ledger in individual files. There is no database. Guests, stays, stay charges, stay guests, and ledger lines stay in memory after the first read. A write clears that copy. A desk install and a container run that same API. The client is served from it.

One hotel is one data folder and one listen port. Several hotels on one computer are one process each, each with its own folder and its own port. The commands are in [Port and data folder](#port-and-data-folder). The same steps, for one desk and for several hotels, are in [deploy/README.md](deploy/README.md).

## Desk

These pictures are Hotel Belvedere, the demo hotel. [Load-DemoHotel.ps1](deploy/build/desktop/Load-DemoHotel.ps1) `-Document` loads that hotel and takes them again. The files are in [docs/readme](docs/readme). Home is English. Reservations are English. Rooms are Spanish. The calendar is Italian. The ledger is German.

![Home](docs/readme/desk.png)

Home is the day's arrivals, the stays in house, and the departures.

![Reservations](docs/readme/reservations.png)

Reservations are the stays.

![Rooms](docs/readme/rooms.png)

Rooms are the doors of the hotel.

![Calendar](docs/readme/calendar.png)

The calendar is one month, one row per room. Occupied nights, arrivals, and reserved stays are on that grid. The month list and the building filter choose what is shown. Profile keeps the home property in the browser. The month and the buildings stay for the session. **Export HTML** downloads a standalone page for the selected month and buildings. Open that file in a browser, or import it into Excel: reservation states keep the Calendar colors, each stay uses a different tone of that color, and the staying guest name and reservation tags sit on the merged nights.

![Ledger](docs/readme/ledger.png)

The ledger is the money posted to the hotel.

## Architecture

One hotel is one data root of individual files on one machine. There is no database. A large hotel keeps new files in smaller folders. The link is off until **Hotel link** is saved, and that hotel then behaves as a single desk.

A chain has one publisher. Every other desk is a subscriber and calls the publisher over HTTP. The publisher does not call back. Bodies are gzip JSON. The shared secret is the header `X-HotelDruid-Link`. A subscriber pushes its own saves and holds one feed request open; a new record ends that request. The place marker is a sequence number, `after={seq}`, kept in `link/cursor.txt`. It is not a timestamp.

Rooms, stays, guests, money history, and ledger lines travel. Users, tariffs, and the link settings stay on the desk that wrote them. A subscriber can keep every building or only the ones it names. A phone keeps the guest cards, its rooms, the open stays, and the previous guest in each room. A guest name that is not on the desk is asked of the publisher and then kept, so a new reservation can use that guest. The Hotel link page shows, on the publisher, each subscriber’s last request and sequence, and on a subscriber its own sequence and the last time a page arrived with records.

Sign-in stays with the identity provider. Watching the channel stays with a SIEM. The log lines already travel on `POST /api/link/log`.

## Authentication and authorization

The identity provider proves who a caller is. HotelDruid decides what that caller may do.

When no identity provider is configured, the desk stays open and every caller is an administrator. The desk still asks for a name on Profile before any other page opens, and that name is written on ledger entries. When a provider is configured, a guarded API call needs a proven identity, and the signed-in name is used instead. OpenID Connect covers Keycloak, Azure AD / Microsoft Entra ID, and LDAP through Keycloak federation or an OIDC bridge. On localhost Windows, `Identity:Provider=windows` accepts the Windows account. The hotel stores that caller in `collections/access_principals` under issuer `windows-local`.

HotelDruid keeps every role in its own store. Token roles, groups, and identity-provider admin APIs are not used. A new caller is recorded even when the API answers `403`. The Access page lists callers by last seen, newest first, and an administrator assigns `administrator`, `clerk`, `room-service`, `reports`, or `messages` there.

A caller is `administrator` when the name, verified email, or `sub` is in `IDENTITY_ADMINS` / `Identity:Admins`; or when no environment admin is set, no local administrator exists yet, the caller is the first person, and the bootstrap marker is absent; or when no identity provider is configured. `GET /api/me` returns the caller's roles and claims. Route groups declare the roles that may open them with `[HasRole(...)]` or `.HasRole(...)`. Housekeeping changes a room through `PUT /api/rooms/{id}/condition`.

The longer model is [ARCHITECTURE.md](ARCHITECTURE.md) sections 23 and 24. Keycloak setup is [docs/keycloak-setup.md](docs/keycloak-setup.md). Personal access tokens are the [PAT add-on](docs/pat.md).

## Add-ons

An add-on is a separate project beside the hotel API. The API loads it. A published desk copies it into its own folder. Each add-on stays off until an administrator turns it on in Setup.

Personal access tokens are `HotelDruid.Pat`. A token is limited by its scopes and by the owner's current roles. The notes are [docs/pat.md](docs/pat.md).

Channel work is a set of components in [components/channels](components/channels/README.md). Extensions live in [components/extensions](components/extensions/README.md). A plain hotel runs with none of them added. Adding Booking.com, Google Hotels, Expedia, Airbnb, the hotel website, or a custom API adds the channel components that channel needs. Those public channels also need the secure-storage and TLS extensions. The hotel still enables which rate plans each channel sells with a channel set. A piece that is already present is left as it is. Booking.com and Google publish 370 nights and never less than 365. The hotel default horizon stays 90 nights. Incoming channel reservations use the same booking path as the desk. The component list is [components/README.md](components/README.md). The channel notes are [HotelDruid.Channels/README.md](components/channels/HotelDruid.Channels/README.md).

The TLS extension can validate the local TLS setup. Browser certificate trust is visible to people and stays the hotel's responsibility.

**Assure secure path and storage** is the Setup switch for that channel path. Off, the hotel keeps the current files and export. On, the hotel creates a storage key outside the data folder, encrypts hotel files and export packages, and requires TLS 1.3 on the public path. A trusted proxy may terminate that TLS. The same check reports disk encryption, folder encryption, the storage key, and TLS. Booking.com and Google stay closed until the switch is on.

HotelDruid can run the Booking.com connector. The hotel itself still onboards with Booking.com: the property account, the Connectivity agreement, room and rate mapping, and the hotel's own policies. That hotel step is separate from the Setup switches. Card payments stay a later add-on.

A hotel that is already deployed moves onto the secured path like this. Leave the switch off until the import is finished.

1. Update this build and keep the current data folder.
2. Confirm the public desk uses TLS 1.3. `GET /api/system/secure-path` shows whether that check is ready.
3. Export while the switch is still off. That package is a plain zip. Keep the zip and a copy of the data folder.
4. Import the plain zip if the secured hotel is a new desk. Skip the import if the same desk stays in place.
5. Turn on **Assure secure path and storage** and save. The hotel writes `storage.key` beside the data folder and encrypts the files.
6. Check `GET /api/system/secure-path` again before enabling Booking.com or Google.
7. On Setup, show the storage key and download the QR image. Keep that image in a safe place.
8. On a new hotel, upload the `.zip.hdenc` package first, then give that same key. The new hotel stores the key for local storage.

The longer restore notes are in [Export and restore](docs/export-and-restore.md). The deploy dependency is in [Deployment and updates](docs/deployment-updates.md).

When the publisher machine is lost, or is the wrong size, the replacement continues the same sequence and the desks keep the publisher name. The app does not change DNS. The old machine must stop accepting stays before the name moves.

- **File backup and restore.** Copy the publisher’s data root, including `link/feed`, onto the new machine and start the app. The next record continues after the last one in that copy. Stays saved after the backup are not in it.
- **Hot standby.** A subscriber in another building keeps every building and a copy of the feed under the same sequence numbers. `POST /api/link/promote` makes it the publisher when its sequence matches the last publisher sequence it heard. The call is refused while that copy is behind. Promote does not call the publisher, so it still works after the publisher is down.

The model of the store, the ledger, and the desk is [ARCHITECTURE.md](ARCHITECTURE.md). The channel, the conflicts, the phone, and both fallbacks are [Hotel link](docs/link-replication.md).

### OTA status

OTA implementation is complete. The following items are parked for later:

- **Partner certification and live onboarding** for Booking.com, Google Hotels, Expedia, and Airbnb. Dry-run stays on until a live hotel needs them.
- **Card-payments add-on.** OTA payment-detail exchange stays locked off.

### Optional add-ons

Features a hotel does not need ship in the same package but stay unloaded and inactive until enabled:

- **Italian FatturaPA add-on** ([src/HotelDruid.Billing.FatturaPA](src/HotelDruid.Billing.FatturaPA/README.md)): unloaded and inactive until enabled with a valid Italian Partita IVA and SDI registration ID. SDI transmission stays dry-run. Italy-specific city tax (`N1`) and virtual stamp duty (*bollo*) rules live exclusively inside this add-on.

### Billing and dunning modes

HotelDruid stays purely event-based ("no events, no compute, everything stored"): nothing inside the app runs on a timer. Dunning on overdue invoices supports two operating modes, both calling the same idempotent one-shot action (`POST /api/billing/dunning/run`, using `IBillingClock`, persisting a run record to file storage; notices are never emailed automatically):

- **Manual (default):** an administrator opens `/dunning` in the desk UI to review overdue invoices by level, preview or generate notices, advance levels, pause disputes, view/print notices, and record when a notice was sent.
- **Automated via external scheduler:** schedule `HotelDruid.Manager dunning-run` with an Administrator Personal Access Token (`HOTELDRUID_URL` and `HOTELDRUID_PAT`):
  - **Linux `cron`** (daily at 08:00):
    ```cron
    0 8 * * * HOTELDRUID_URL=https://desk.hotel.local HOTELDRUID_PAT=<admin-pat> /opt/hoteldruid/manager/HotelDruid.Manager dunning-run >> /var/log/hoteldruid-dunning.log 2>&1
    ```
  - **Windows Task Scheduler** (daily at 08:00):
    ```powershell
    $action = New-ScheduledTaskAction -Execute "C:\ProgramData\HotelDruid\manager\HotelDruid.Manager.exe" -Argument "dunning-run --url https://desk.hotel.local"
    $trigger = New-ScheduledTaskTrigger -Daily -At 8am
    Register-ScheduledTask -TaskName "HotelDruid-Dunning" -Action $action -Trigger $trigger
    ```
    (Set `HOTELDRUID_PAT` in the task account's environment or pass `--token <admin-pat>`.)
  - **Container / Kubernetes `CronJob`**:
    ```yaml
    apiVersion: batch/v1
    kind: CronJob
    metadata:
      name: hoteldruid-dunning
    spec:
      schedule: "0 8 * * *"
      jobTemplate:
        spec:
          template:
            spec:
              restartPolicy: OnFailure
              containers:
                - name: dunning
                  image: curlimages/curl:latest
                  env:
                    - name: HOTELDRUID_PAT
                      valueFrom:
                        secretKeyRef:
                          name: hoteldruid-dunning-pat
                          key: token
                  command: ["sh", "-c", "curl -fsS -X POST -H \"Authorization: Bearer $HOTELDRUID_PAT\" https://hoteldruid/api/billing/dunning/run"]
    ```

## Where it came from

HotelDruid was written by Marco Maria Francesco De Santis (`marco@digitaldruid.net`). The original notices run from 2001. Version 3.0.7 is still on the `php` branch, in `hoteldruid/`. His own line for it, in `hoteldruid/doc/README.italiano`, is a program for hotel rooms and for weekly and daily apartment lets. The pages are in Italian, English, and Spanish, and the program is published at [www.hoteldruid.com](http://www.hoteldruid.com). It keeps the hotel in PostgreSQL, MySQL, or SQLite.

This solution is that program, now at version 4.10.12. Version 4.10.1 was the first release of this line on .NET 10. The desk runs in Blazor. The hotel runs in ASP.NET, and it is stored as files. Version 4.10.2 adds the self-contained Windows and Linux copies beside the desk install. Version 4.10.3 adds German beside English, Spanish, and Italian. The invoice in that language is the Rechnung. Version 4.10.4 adds the German and Austrian registration card, the booker who receives the invoice, a business e-invoice when that booker has a VAT number, and a mail queue the desk can send by hand. Version 4.10.5 installs the desk as an app on a phone or a computer, uses the official mark, and prints a code that opens the stay. Version 4.10.6 hosts that desk as one Linux container group: two names on one address, and the hotel on a file share. Version 4.10.7 applies the Keycloak roles to each desk folder and the API behind it. Version 4.10.8 lets more than one desk share one hotel: one publisher keeps the order, the other desks call it, and a restored data root or a hot standby continues that same sequence. Version 4.10.9 keeps each JSON file on disk and, after the first read, keeps guests, stays, stay charges, stay guests, and ledger lines in memory. A write clears that copy. A large hotel stores new files in smaller folders. The Calendar shows one month and the buildings that are selected. Profile keeps the home property in the browser, and the Calendar month and buildings stay for the session. Version 4.10.10 changes tariffs: arrival days, minimum and maximum nights, priority before specificity, and a Daily, Weekly, or Monthly rate unit. Existing tariffs become Daily. There is no migration. Version 4.10.11 is the architectural review: channel components and extensions are separate sets, a plain hotel still runs without them, and local TLS setup can be validated. Version 4.10.12 adds Expedia, Airbnb, and the hotel website as channel components. The hotel still enables which rate plans each channel sells.

The original thanks Stan Khodjaev of icojam.com for the Marmalade, Blue Bits, and Blueberry icons, which he released into the public domain.

## License

Thank you, Marco Maria Francesco De Santis, for HotelDruid, and for releasing it under the GNU Affero General Public License, version 3.

This is updated work from that program. On 22 November 2026 I published version 4.10.1, the first release of this line on .NET 10. Version 4.10.2 is that program with the desk install, the Windows copy folder, and the Linux copy folder. Version 4.10.3 adds German as a desk language. Version 4.10.4 adds the registration card, the booker, the business e-invoice, and the mail queue. Version 4.10.5 installs the desk as an app. Version 4.10.6 hosts that desk as one Linux container group. Version 4.10.7 applies the Keycloak roles to each desk folder and the API behind it. Version 4.10.8 lets more than one desk share one hotel: one publisher keeps the order, the other desks call it, and a restored data root or a hot standby continues that same sequence. Version 4.10.9 keeps the JSON files on disk and holds guests, stays, stay charges, stay guests, and ledger lines in memory after the first read. A write clears that copy. A large hotel uses smaller folders. The Calendar filters by month and buildings. Profile keeps the home property in the browser, and the Calendar month and buildings stay for the session. Version 4.10.10 changes tariffs: arrival days, minimum and maximum nights, priority before specificity, and a Daily, Weekly, or Monthly rate unit. Existing tariffs become Daily. There is no migration. Version 4.10.11 is the architectural review: channel components and extensions are separate sets, a plain hotel still runs without them, and local TLS setup can be validated. Version 4.10.12 adds Expedia, Airbnb, and the hotel website as channel components. The hotel still enables which rate plans each channel sells. The desk runs in Blazor and the hotel runs in ASP.NET. I comply with that license, and I distribute this solution with it. The terms are in [LICENSE](LICENSE), and they cover this program as they cover the original. A later version applies only when you accept it, as the original program says.

## How to deploy

Updates after that install are in [docs/deployment-updates.md](docs/deployment-updates.md). Larger deployments are in [docs/enterprise-deployment.md](docs/enterprise-deployment.md).

The port and the data folder are arguments of the start. [Port and data folder](#port-and-data-folder) is the short form: one installed desk, or several hotels from the copy folder. [deploy/README.md](deploy/README.md) walks both on one machine.

### Desktop

On the computer that will run the hotel, in PowerShell:

```powershell
iex (irm https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.ps1)
```

Approve the administrator prompt. The command downloads one zip, installs the ASP.NET Core 10 runtime when it is missing, copies the hotel to `C:\ProgramData\HotelDruid`, and starts it at every boot. The desktop icon opens the desk.

Windows leaves PowerShell script files disabled. The install command is downloaded text, so that setting does not block the command itself, and the installer starts the hotel script with a bypass for that run. If the window says `HotelDruid.ps1` cannot be loaded because running scripts is disabled, run this in the same window and then run the install command again:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
```

That change lasts only for the open window.

The install creates a certificate for `localhost`. The private key stays in the machine certificate store. The public certificate is added to the machine's trusted root store. The desk address is `https://localhost:5001/`. The hotel files are `C:\ProgramData\HotelDruid\data`. Another port or folder is [Port and data folder](#port-and-data-folder).

A computer with no network unzips `HotelDruid-desktop.zip` and runs `HotelDruid.cmd`.

### Copy folder

The same release also carries two copy folders. The runtime is already inside each one. Nothing else is installed. With no arguments the desk listens at `http://127.0.0.1:8080/`. The hotel is the `data` folder next to the start command.

- `HotelDruid-selfcontained-win-x64.zip`. Unzip it and run `Start-HotelDruid.cmd`. Close the window to stop it.
- `HotelDruid-selfcontained-linux-x64.zip`. This is for glibc Linux (Ubuntu, Debian, Fedora, or RHEL). Unzip it and run `./start-hoteldruid.sh`.

A second hotel is the same command with another port and another folder. See [Port and data folder](#port-and-data-folder).

Build both from the repository:

```powershell
./deploy/build/package-selfcontained.ps1
```

The folders are `artifacts/selfcontained/win-x64` and `artifacts/selfcontained/linux-x64`. `build.ps1` is unchanged and still produces the smaller package that the install command downloads.

Backup, removal, and the first setup are in [Deploy](docs/manual/chapters/01-deploy.md).

### Container

The GitHub build publishes one hotel image, `ghcr.io/<owner>/hoteldruid:blazor`. Each scenario runs that image. The commands are in [deploy/container](deploy/container/README.md).

Plain, on this computer, built from the repository:

```powershell
docker compose -f deploy/container/compose/plain.yml up --build
```

Open `http://localhost:8080/`. The hotel is the `/data` mount. `HOTELDRUID_PORT` changes the host port. `HOTELDRUID_DATA` points `/data` at a folder.

Keycloak adds sign-in. The reverse proxy publishes ports 80 and 443. The public stack is both of those together. A certificate and the sign-in finish are in the [deployment runbook](docs/deployment-runbook.md).

## Port and data folder

The setup page shows the data folder and the listen address of the running process. The next start is where those two change. The program reads the folder from `HOTELDRUID_DATAROOT`, then from the `DataRoot` setting, then from a folder under the temp directory. The copy folder sets the address with `ASPNETCORE_URLS`. The installed desk passes `--urls` to the program. One desk, and several hotels on one machine, are written out in [deploy/README.md](deploy/README.md).

One installed desk on this computer:

```powershell
.\HotelDruid.cmd Install -HttpPort 5000 -HttpsPort 5003 -DataRoot D:\Hotels\Annunziata
```

Run the same command again to change the ports or the folder. The desk stops and starts at `https://localhost:5003/`. The previous hotel stays in the old folder. Copy that folder over the new path when the same hotel should open there. A folder outside `C:\ProgramData\HotelDruid` stays on disk when the desk is uninstalled, after the export is written. A later install with no `-HttpPort`, `-HttpsPort`, or `-DataRoot` keeps the ports and the folder already saved.

Several hotels on one computer use the copy folder. Each start is its own process, its own port, and its own folder. The address answers only on this computer (`127.0.0.1`).

```powershell
Start-HotelDruid.cmd -Port 8080 -Data C:\Hotels\Annunziata\data
Start-HotelDruid.cmd -Port 8081 -Data C:\Hotels\Second\data
```

```sh
./start-hoteldruid.sh -Port 8080 -Data /var/hotels/annunziata/data
./start-hoteldruid.sh -Port 8081 -Data /var/hotels/second/data
```

Logs are a `logs` folder next to that data folder. Close the window to stop that hotel. The other hotel keeps running. Names for those ports are in [Several hotels](docs/several-hotels.md).

## How to get started

Build a development copy and start it:

```powershell
./deploy/build/build.ps1
./deploy/build/deploy.ps1
```

The desk listens at `https://localhost:5001/`. The command creates a localhost certificate for the current user and trusts it. If the browser still says the address is not secure, run `./deploy/build/trust-dev-cert.ps1` once from an administrator PowerShell. That copies the public certificate into the machine's trusted root store. The first page asks for the hotel name, the currency, and the chart of accounts.

## How to set up the demo

On an installed desk, in an administrator PowerShell, run `Load-DemoHotel.ps1` from the installed folder. It is also in [deploy/build/desktop](deploy/build/desktop/Load-DemoHotel.ps1). The current hotel is exported first. The last line of the window is that path. Reload the browser. The demo is Hotel Belvedere. The details are in [Demo hotel](docs/manual/chapters/02-demo.md).

Add `-Document` to replace the pictures in [Desk](#desk). Start that command in this checkout. The installed copy finds the checkout from the current directory.

## Manual

The picture guide for the desk is [docs/manual](docs/manual/README.md). Open [HotelDruid.html](docs/manual/HotelDruid.html). Refresh it with `./deploy/build/manual.ps1`.

## Source tree

| Path | What it is |
| --- | --- |
| [src](src/README.md) | The client, the API, the shared contracts, the Manager, and the PAT add-on. |
| [deploy](deploy/README.md) | Build scripts, the container, the winget manifest, and the port and data folder for one hotel or several on one machine. |
| [docs](docs/README.md) | The hotel manual and the notes for people who host the program. |
| [tests](tests) | API, Client, Manager, MCP, PAT, Channels, Channels.Host, Migration, and booking-finance Playwright tests. Run them with `./deploy/build/test.ps1`. |
| [tools/HotelDruid.Migration](tools/HotelDruid.Migration/README.md) | Read a PHP HotelDruid MySQL or SQLite database into a running desk. The steps are in [Import a PHP hotel](docs/import-from-php.md). |

## CI artefacts

A push or a pull request to `blazor` runs [the build](.github/workflows/build-deployment-package.yml), which calls `./deploy/build/build.ps1`. The jobs are `build-deployment-package`, `test` (Linux), `playwright`, `windows-test`, `container`, `performance`, and `publish-release` on a push. The same run times Hotel Belvedere. The numbers are on the job summary.

A push also updates the `blazor-latest` release:

- `install.ps1`, the desktop command above, with the repository name filled in
- `HotelDruid-desktop.zip`, the package that command downloads
- `HotelDruid-selfcontained-win-x64.zip`, the Windows copy folder. Unzip it and run `Start-HotelDruid.cmd`
- `HotelDruid-selfcontained-linux-x64.zip`, the Linux copy folder. Unzip it and run `./start-hoteldruid.sh`
- `HotelDruid.HotelDruid.yaml`, the winget manifest with the desktop zip hash filled in
- the SBOM files (API, client and country packs)

`winget install HotelDruid.HotelDruid` works after that manifest is accepted into the Windows Package Manager community repository. The source is [deploy/winget/HotelDruid.HotelDruid.yaml](deploy/winget/HotelDruid.HotelDruid.yaml).

The GitHub Actions run also keeps these artifacts for 14 days.

- `hoteldruid-deployment-package-<run>` is the development copy. Start it with `deploy.ps1`. Parameters are in [deploy/build](deploy/build/README.md).
- `hoteldruid-selfcontained-win-x64-<run>` is the Windows copy folder. Unzip it and run `Start-HotelDruid.cmd`.
- `hoteldruid-selfcontained-linux-x64-<run>` is the Linux copy folder. Unzip it and run `./start-hoteldruid.sh`.
- `hoteldruid-container-<run>` is the hotel image as a file. `docker load -i hoteldruid-container.tar` loads it. The same image is published to `ghcr.io/<owner>/hoteldruid:blazor` on a push, which is the address a host uses. The scenarios that add Keycloak or the proxy are in [deploy/container](deploy/container/README.md).
- `hoteldruid-performance-<run>` is the Hotel Belvedere timing. A manual run can also time Demo Beachfront. These files stay for 30 days.
- `hoteldruid-playwright-results-<run>` is the booking-finance browser test report. A failed run also keeps traces and screenshots in `hoteldruid-playwright-artifacts-<run>`.
- `hoteldruid-windows-test-results-<run>` is the Windows `deploy/build/test.ps1` report. A failed run also keeps traces and screenshots in `hoteldruid-windows-playwright-artifacts-<run>`.
- `hoteldruid-sbom-<run>` is the CycloneDX SBOM from `build.ps1`: `HotelDruid.Api.sbom.cdx.json`, `HotelDruid.Client.sbom.cdx.json` and one `HotelDruid.Compliance.<Country>.sbom.cdx.json` per country pack. Those files are the source of truth. Third-party license texts for bundled add-on dependencies are in `third-party-licenses/` in the package.
- `hoteldruid-test-results-<run>` is the Linux xUnit report.

## Todo

The Demo Beachfront (full resort) benchmark numbers in [deploy/build/desktop/Load-DemoResort.md](deploy/build/desktop/Load-DemoResort.md) are still empty. They need a manual run of **Build and Publish Deployment Package** with `full_resort` turned on, or a local `./deploy/build/test.ps1 -Performance`. Do not invent those times.

## Privacy and GDPR

HotelDruid includes a core, Administrator-only GDPR privacy API (`/api/privacy/...`), MCP `privacy` area, and Blazor **Privacy requests** screen (`/privacy`):

- Search for a data subject by name, email, phone, document number, tax code, or VAT number and inspect a complete data map across every store collection.
- Export all data for a subject as structured JSON or a ZIP of CSV files without inventing placeholder data.
- Rectify personal fields without mutating immutable issued invoice snapshots.
- Preview and execute retention-aware, idempotent erasure that respects legal holds and keeps accounting invariants intact. Erasure replaces the guest with an anonymous guest and a stable ANON- reference, clears other personal fields, and keeps bookings and invoices linked to that client. Issued invoice snapshots remain unchanged.
- Track privacy requests in file storage with automatic one-month due dates and on-read overdue highlighting (no background timers).
- Core ships conservative retention defaults, configurable in SystemConfiguration.Privacy and editable by administrators on the Privacy requests and Setup screens (10 years for invoices, accounting records, and dunning notices; active registration standard for guest registrations); country compliance add-ons can contribute national rules via `IRetentionRuleProvider`.
- Core ships conservative configurable retention defaults (10 years for invoices, accounting records, and dunning notices; active registration standard for guest registrations); country compliance add-ons can contribute national rules via `IRetentionRuleProvider`.

## Retention Cleanup and Data Maintenance

Routine retention cleanup is separate from GDPR erasure (which anonymizes a guest on request while keeping retained documents):

- **Admin screen (`/maintenance`) & API (`/api/maintenance/...`)**: Preview expired booking/POS chains, guests to remove vs. repeat guests kept, blocked open items, carry-forward fiscal years, and index/cache health; run batched, resumable maintenance with persisted checkpoints and run history; validate and rebuild collection `_index.json`, `_cache.json`, per-booking `_ledger_index.json`, and in-memory caches.
- **Accounting integrity**: Open/unpaid items and disputes are never purged. Purged fiscal years leave a single balanced carried-forward opening balance per account (and per debtor where receivables exist), keeping trial balances and billing invariants identical.
- **MCP**: Reachable under the `maintenance` area in compact mode.
- **Scheduling (event-based, no internal timers)**: Invoke `HotelDruid.Manager data-maintenance` from an external scheduler with an Administrator PAT:
  - **Linux `cron`** (monthly on the 1st at 03:00):
    ```cron
    0 3 1 * * HOTELDRUID_URL=https://desk.hotel.local HOTELDRUID_PAT=<admin-pat> /opt/hoteldruid/manager/HotelDruid.Manager data-maintenance --batch-size 100 >> /var/log/hoteldruid-maintenance.log 2>&1
    ```
  - **Windows Task Scheduler** (weekly/monthly at 03:00):
    ```powershell
    $action = New-ScheduledTaskAction -Execute "C:\ProgramData\HotelDruid\manager\HotelDruid.Manager.exe" -Argument "data-maintenance --url https://desk.hotel.local --batch-size 100"
    $trigger = New-ScheduledTaskTrigger -Weekly -DaysOfWeek Sunday -At 3am
    Register-ScheduledTask -TaskName "HotelDruid-DataMaintenance" -Action $action -Trigger $trigger
    ```
  - **Container / Kubernetes `CronJob`**:
    ```yaml
    command: ["/app/HotelDruid.Manager", "data-maintenance", "--batch-size", "100"]
    env:
      - name: HOTELDRUID_URL
        value: "https://desk.hotel.local"
      - name: HOTELDRUID_PAT
        valueFrom:
          secretKeyRef:
            name: hoteldruid-admin-pat
            key: token
    ```
    Pass `--dry-run` to preview without modifying data, or `--resume-token <token>` to continue a batched run.


### Integration Publish/Subscribe API (`/api/events`)

HotelDruid exposes an event-driven publish/subscribe API for external integrators without requiring inbound connections to the hotel desktop application and with **zero internal timers or background services**:

- **Pull by timestamp & format**: `GET /api/events?type=booking.*&since=2027-01-01T00:00:00Z&format=json|xml|csv` collects matching stored events on demand.
- **Outbound webhooks & inbound events**: Subscribe via `POST /api/events/subscriptions` (`pull` or `webhook` mode, JSON/XML/CSV) or send external events via `POST /api/events/inbound`. Outbound webhooks run inline at event time with optional HMAC-SHA256 signing (`X-HotelDruid-Signature`).
- **One-shot webhook retries (cron / Task Scheduler / CronJob)**: Invoke `HotelDruid.Manager events-retry` with an Administrator PAT (`events:write`):
  ```cron
  */15 * * * * HOTELDRUID_URL=https://desk.hotel.local HOTELDRUID_PAT=<admin-pat> /opt/hoteldruid/manager/HotelDruid.Manager events-retry >> /var/log/hoteldruid-events-retry.log 2>&1
  ```
- **Add-on visibility, MCP & Admin UI**: Add-on event types (`fatturapa.*`, `channel.*`) appear only when their add-on is enabled. Every endpoint is reachable in MCP under the `events` area and managed at `/events`.
