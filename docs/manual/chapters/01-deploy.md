# Deploy

A new computer gets one program and one data folder. Employees open the desktop icon, or a bookmark.

## Windows desk

On the desk computer, in PowerShell, run the install command from the HotelDruid release. The repository name is filled in on that release:

```powershell
iex (irm https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.ps1)
```

Approve the administrator prompt. That downloads `HotelDruid-desktop.zip`, installs the ASP.NET Core 10 runtime when it is missing, copies the program to `C:\ProgramData\HotelDruid\app`, keeps the hotel in `data` and the log in `logs`, and starts it at every boot. The install also registers the channel agent task, which runs as Local Service. Open the desktop icon. The first page is [House settings](03-house.md).

The same zip can be copied onto a computer that has no internet. Unzip it and run `HotelDruid.cmd`.

The address is `https://localhost:5001/`. The install creates a certificate for `localhost`. The private key stays in the machine personal store. The public certificate is added to the machine trusted root store.

## Copy folder

Two other downloads sit on the same release. The runtime is already in the folder. The desk listens at `http://127.0.0.1:8080/`. The hotel is the `data` folder next to the start command. These copies do not register a startup task and do not create a certificate.

`HotelDruid-selfcontained-win-x64.zip` is the Windows folder. Unzip it and run `Start-HotelDruid.cmd`. Close the window to stop it.

`HotelDruid-selfcontained-linux-x64.zip` is the Linux folder for Ubuntu, Debian, Fedora, or RHEL. Unzip it and run `./start-hoteldruid.sh`.

With no arguments the desk listens at `http://127.0.0.1:8080/` and the hotel is the `data` folder next to the command. Another hotel is another port and another folder: `Start-HotelDruid.cmd -Port 8081 -Data C:\Hotels\Second\data`, or `./start-hoteldruid.sh -Port 8081 -Data /var/hotels/second/data`. The installed desk is one hotel. Change its ports and folder with `HotelDruid.cmd Install -HttpPort 5000 -HttpsPort 5003 -DataRoot D:\Hotels\Annunziata`. The setup page shows the folder and the address. Saving that page does not change them. The scenarios, including names for those ports, are in [Several hotels](../../several-hotels.md).

## Language model

The language model is a second program. It is not copied into the hotel's data folder, and removing the hotel does not remove it.

Leave it out by installing as usual. The desk has no question bar.

This computer:

```powershell
.\HotelDruid.cmd Install -Ask Local -AskModel qwen3:4b
```

That installs Ollama when this computer does not already have it, downloads the named model, and turns the question bar on. The model name is yours. Run the same command again and an already downloaded model is left in place. If the download fails, the hotel is still installed and the bar stays off. The reason is on Setup and in `C:\ProgramData\HotelDruid\logs\ask-install.log`.

An address you already run, on this computer or elsewhere:

```powershell
.\HotelDruid.cmd Install -Ask Remote -AskUrl http://127.0.0.1:8088/v1 -AskInterface openai -AskModel my-model
```

Nothing is installed. `-AskInterface` is `openai` or `ollama`. A remote OpenAI-compatible address can take `-AskKey`.

Setup changes the choice later: not used, on this computer, or at an address. The interface, the address, and the model name are free text except the interface, which is one of those two. The question bar reads that saved choice when the desk opens. It contacts the model when someone asks, or when Setup tests the address. It does not contact the model on every page.

## Nightly copy

The install can schedule an export. There is no default folder for that copy. Name one:

```powershell
.\HotelDruid.cmd Install -BackupFolder "$env:OneDrive\HotelDruid-backups" -BackupAt 02:00
```

The task `HotelDruid Backup` runs at 02:00 and writes `hoteldruid-yyyyMMdd-HHmmss.zip` in that folder. The desk also keeps `export_HotelDruid_yyyyMMdd_HHmmss_<eight characters>_v1.zip` in `C:\ProgramData\HotelDruid\exports`. Run the same command again to change the folder, the time, the interval, or how many days to keep. `.\HotelDruid.cmd Backup` takes one copy now.

The task runs as the person who set it, and only while that person is signed in, so the folder can be OneDrive. The zip format, and restoring it onto a second desk, are in [Export and restore](../../export-and-restore.md).

Logs are `C:\ProgramData\HotelDruid\logs\api-yyyyMMdd.log`. Copies and daily logs older than 30 days are removed. `api-startup.log` is the start-up console and is kept.

## Remove

`.\HotelDruid.cmd Uninstall` writes an export into the current user's Temp folder, then removes the program, the task, and the icon. It does not remove Ollama or a model you installed.

## Updates

After the Manager is installed, `/setup` shows the installed build and the latest available build. A newer build downloads and stages on a side port. An administrator switches now or at a chosen time. The longer notes are in [Deployment and updates](../../deployment-updates.md).

## Linux install

```sh
curl -fsSL https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/install.sh | sh
```

That installs the Manager with a systemd timer, or cron, creates a certificate with `desk-certificate.sh` when none exists, and starts the first house. The same install registers the channel agent timer. The agent does nothing until Setup allows channel management.

## Container

The hotel runs as one image. Open `http://localhost:8080/`. The hotel files are the `/data` mount. `HOTELDRUID_PORT` changes the host port. The commands for each scenario are in the container notes beside the compose files.

### Plain

`docker compose -f deploy/container/compose/plain.yml up --build`. `down -v` deletes the named volume.

### Keycloak

The same hotel image, plus the sign-in service. The steps are in the container notes.

### Reverse proxy

The same hotel image, behind the proxy on ports 80 and 443. The proxy needs the certificate files.

### Public

The proxy and Keycloak together. A certificate and the sign-in finish are in the [deployment runbook](../../deployment-runbook.md) and [Keycloak](../../keycloak-setup.md).

Next: [Demo hotel](02-demo.md).
