# Deploy

Everything used to put HotelDruid on a computer is in this folder. The hotel keeps its records as individual files in the data folder. There is no database.

| Folder | What it is |
| --- | --- |
| [build](build/README.md) | Scripts that build the package, install a development copy, run tests, and refresh the manual. |
| [container](container/README.md) | The hotel image, and the plain, Keycloak, proxy, and public scenarios. |
| [azure](azure/README.md) | One Azure Container Instance group. Two names on one address, the hotel on a file share. |
| [winget](winget/HotelDruid.HotelDruid.yaml) | The Windows Package Manager manifest. The GitHub build fills the zip hash. |

A desk computer does not need this folder. The install command is in the root [README](../README.md). Booking.com needs **Assure secure path and storage** on the hotel and `HOTELDRUID_HOST_SECURE_PATH=true` on the hosted agent, with TLS 1.3 on the public path. The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility. The component list is [components/README.md](../components/README.md). A hotel that is already deployed follows the export and import steps in [Export and restore](../docs/export-and-restore.md). That install opens `https://localhost:5001/` on the same computer. The port and the data folder, for that one hotel and for several hotels on this machine, are the two sections below.

Windows leaves PowerShell script files disabled. The install command is downloaded text, so that setting does not block the command itself, and the installer starts the hotel script with a bypass for that run. If the window says `HotelDruid.ps1` cannot be loaded because running scripts is disabled, run this in the same window and then run the install command again:

```powershell
Set-ExecutionPolicy -Scope Process Bypass -Force
```

That change lasts only for the open window.

## One hotel

The install is one hotel. It listens at `https://localhost:5001/` and keeps the files in `C:\ProgramData\HotelDruid\data`. The HTTP port beside that address is 5000. The desktop icon opens the HTTPS address. The setup page shows the folder and the listen address of the running process. The next start is where those two change.

Choose another port or another folder from the installed folder, in an administrator PowerShell:

```powershell
.\HotelDruid.cmd Install -HttpPort 5000 -HttpsPort 5003 -DataRoot D:\Hotels\Annunziata
```

The desk stops and starts at `https://localhost:5003/`. Run the same command again to change the ports or the folder. A later install that leaves out `-HttpPort`, `-HttpsPort`, and `-DataRoot` keeps the values already saved. The previous hotel stays in the old folder. Copy that folder onto the new path when the same records should open there. A folder outside `C:\ProgramData\HotelDruid` stays on disk when the desk is uninstalled, after the export is written.

The program reads the folder from `HOTELDRUID_DATAROOT`, then from the `DataRoot` setting, then from a folder under the temp directory. The installed desk passes `--urls` to the program.

The copy folder is that same hotel with nothing installed. Unzip `HotelDruid-selfcontained-win-x64.zip` and run `Start-HotelDruid.cmd`. On Linux, unzip `HotelDruid-selfcontained-linux-x64.zip` and run `./start-hoteldruid.sh`. With no arguments the address is `http://127.0.0.1:8080/` and the hotel is the `data` folder next to the command. Close the window to stop it. `-Port` and `-Data` choose that one hotel. Logs are a `logs` folder next to the data folder.

```powershell
.\Start-HotelDruid.cmd -Port 8080 -Data C:\Hotels\Annunziata\data
```

```sh
./start-hoteldruid.sh -Port 8080 -Data /var/hotels/annunziata/data
```

The command sets `HOTELDRUID_DATAROOT`, `HOTELDRUID_LOGDIR`, and `ASPNETCORE_URLS`, then starts the program.

## Several hotels on one machine

Each hotel is its own process, its own port, and its own data folder. One restart stops that hotel and leaves the others running. Each process uses only its own folder. Unzip the copy folder once, then start it once per hotel.

```powershell
.\Start-HotelDruid.cmd -Port 8080 -Data C:\Hotels\Annunziata\data
.\Start-HotelDruid.cmd -Port 8081 -Data C:\Hotels\Second\data
```

```sh
./start-hoteldruid.sh -Port 8080 -Data /var/hotels/annunziata/data
./start-hoteldruid.sh -Port 8081 -Data /var/hotels/second/data
```

Open `http://127.0.0.1:8080/` and `http://127.0.0.1:8081/`. These addresses answer on this computer. The first visit to each hotel is that hotel's setup. The installed desk can run beside these processes. Install registers one startup task, so a further hotel is another copy-folder start.

Names for those ports, a hosts file, local DNS, and one container per hotel are in [Several hotels](../docs/several-hotels.md).

## Other computers on the same network

This is the step after a single computer using localhost. A few other computers can open the desk by the desk computer's own name. There is no domain and no central certificate service.

The install, including the one-command install, copies this script to the desk computer:

`C:\ProgramData\HotelDruid\app\desk-certificate.ps1`

On the desk computer, after HotelDruid is installed, run this in an administrator PowerShell:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramData\HotelDruid\app\desk-certificate.ps1"
```

The script reads this computer's name. It issues a certificate for that name, trusts it on this computer, and writes the public certificate on the desktop. It also lets other computers reach the desk. From then on, the desktop icon on this computer opens `https://` plus the computer's name. `https://localhost:5001/` still opens the same desk.

Copy `C:\ProgramData\HotelDruid\app\desk-certificate.ps1` and the public certificate file from the desktop into one folder on each other computer. Run the same command there, with the path of that copied script. The script finds the certificate file beside itself and adds it to that computer's trusted list. Open the address the desk computer printed. The browser accepts it.

The other computers find the desk by its Windows name. A name typed into the hosts file on the desk computer is not seen by them. Use the computer's own name.
