# Deployment and updates

A fresh install stays one command. After that, the HotelDruid Manager checks `version.json` on the moving `blazor-latest` release, stages a newer build, and switches when an administrator asks or when auto update is on.

## Version file

CI uploads the packages first and `version.json` last:

```
https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/version.json
```

The file names the version, the CI build number, the label (`4.10.9.412`), the commit, the package SHA-256 hashes, and the container image digest. An installed build is older when its build number is lower.

## Fresh install

Windows:

```powershell
iex (irm https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.ps1)
```

Linux:

```sh
curl -fsSL https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.sh | sh
```

The Windows install keeps the Local Service startup task for the desk. That task starts the build `manager.json` records as installed, so a reboot keeps the switched build. The Manager is a scheduled task under the account that ran the install, like the nightly backup task. With the interactive logon type, that Manager task runs while that user is signed in. A check at 03:00 waits until the next sign-in if the user was signed out. The desk itself still starts at boot as Local Service.

Linux uses a systemd timer, or cron when systemd is not available. Those services start at boot without a signed-in user.

## Existing installs

An existing Windows install has no update console. Run the new one-line installer once. It reads `install-meta.json`, keeps the data folder, ports, certificate, `ask\settings.json`, exports, imports, and the backup task, copies the data folder to `backups`, installs the Manager, and starts the house on the same ports. The Local Service startup task then starts the installed build recorded by the Manager.

Copy-folder hotels have no `install-meta.json`. Add each one once on `/setup`, with its port and data folder. The folder stays where it is.

## Booking.com and the secure path switch

Booking.com depends on **Assure secure path and storage**. The hotel Setup switch and the hosted-agent setting `HOTELDRUID_HOST_SECURE_PATH=true` both have to be on before a Booking.com or Google connector can be enabled. The public desk and the hosted agent need TLS 1.3. A reverse proxy may terminate that TLS when `HOTELDRUID_TRUST_PROXY=true`. The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility.

The storage key is not inside the data folder. For a data folder `...\data`, the key is `...\data.keys\storage.key`. A deploy, a backup, and a move keep that key folder with the hotel. `GET /api/system/secure-path` reports TLS, disk encryption, folder encryption, and whether the key is present.

A hotel that is already running stays on the plain path until an administrator exports it and turns the switch on. Those steps are in [Export and restore](export-and-restore.md).

The hotel still completes its own Booking.com onboarding. The connector does not replace the property account, the Connectivity agreement, or the room and rate mapping.

## Certificates

A certificate belongs to names, not to ports. The same certificate works on 5001, 5003, or a staged build on 15001.

Windows: `HotelDruid.cmd Install` creates the certificate. Other computers use `desk-certificate.ps1`.

Linux: `desk-certificate.sh` creates a self-signed certificate for `localhost` and the machine name. The Manager passes that file to every house, including staged builds. nginx can also hold one certificate and forward to each hotel HTTP port, as in [several hotels](several-hotels.md).

Other computers trust the public certificate file.

## Update dashboard

`/setup` on any house of the machine lists every house and port. An administrator can check now, switch one house or all houses, set a switch time, change the daily check or an interval of at least one hour, and turn auto update on. Auto update is off by default. Independent houses is the default mode. Resort mode moves every house together and flags a mixed result.

The house offers a local-only trigger that needs no login. The update page calls it for Check now. The trigger only starts the Manager task. Activate, the trigger, and the other local-only update endpoints accept a direct call from this machine. A request that carries `X-Forwarded-For`, `Forwarded`, or `X-Real-IP` is not treated as local, even when the TCP connection comes from `127.0.0.1`. A reverse proxy in front of the house must forward those headers. Direct local calls, including `/setup` dashboard actions and the Manager's own activate call, do not send them.

## Containers

Blue-green update behind the existing nginx proxy:

```sh
./deploy/container/blue-green.sh
```

Green starts in standby, blue turns off, green leaves standby while it keeps running, and nginx points at green. Activate is called from inside the container, without forwarded headers. If the smoke test through the proxy fails, nginx points back at blue. The proxy must forward `X-Forwarded-For`, `Forwarded`, or `X-Real-IP` so a public caller cannot use the local-only endpoints.

A plain container without the proxy replaces the old container on the same published port.

## Switch and rollback

The Manager copies the data folder, stops the staged build and the old build, starts the new build on the public port, and checks `/health` and `/api/status`. A failed check on an independent house rolls that house back. A resort flags the mixed state for the administrator.

Only the current and previous builds stay on the machine.
