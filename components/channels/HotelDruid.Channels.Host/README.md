# HotelDruid.Channels.Host

Hosted connectivity container. The hotel connects outbound over HTTPS WebSockets. This process loads the Booking.com, Google, Expedia, Airbnb, hotel website, and custom sample connectors. The website widget can also run as its own process and post to this agent.

The hotel needs no inbound channel port. See [components/README.md](../../README.md) and [HotelDruid.Channels/README.md](../HotelDruid.Channels/README.md).

The TLS extension can validate the local TLS setup in front of this container. Browser certificate trust stays the hotel's responsibility.

## Usage hierarchy

| Piece | Role |
| --- | --- |
| `channels` | Hotel bridge protocol and shared booking handoff |
| Host.Core | File store, options, quotes, and sample-connector shape |
| This hosted agent | Tokens, WebSocket, widget routes, and connector host |
| Booking.com, Google, Expedia, Airbnb | Partner push, poll, preview, and acknowledgement |
| Website | Hosted `/widget` and `/book`. The website process can also post here |
| `custom-api` | Sample connector on `/api/host/admin/custom/{hotelId}` |

Admin routes need `HOTELDRUID_HOST_ADMIN_TOKEN`. Live public channels need `HOTELDRUID_HOST_SECURE_PATH=true`. Partner passwords and tokens stay on this agent.

The custom API sample copies the same hosted route and admin token. It stays a sample until a hotel needs its own connector.

## Production runbook

Run these steps from the repository root. Use one hosted-agent instance per data volume; the agent stores individual files and has no database.

### 1. Prepare the hotel

Add the channel recipe on Setup or Channels. Turn on **Allow channel management** and **Assure secure path and storage**. For a hotel that is already deployed, follow [Export and restore](../../../docs/export-and-restore.md) before turning on the secure path. Check `GET /api/system/secure-path`. Configure room types, Daily offers, and the channel sets on Channels.

### 2. Build or load the image

~~~bash
docker build -f deploy/container/Dockerfile.channels-host -t hoteldruid-channels-host .
~~~

Alternatively, download the `hoteldruid-channels-host-<run>` artifact from a **Build and Publish Deployment Package** run and load it:

~~~bash
docker load -i hoteldruid-channels-host.tar
docker tag hoteldruid-channels-host:local hoteldruid-channels-host
~~~

CI keeps this image as an artifact for 14 days. Only the hotel image is published to GHCR.

### 3. Start the hosted agent with persistent storage

Create a private environment file outside the repository, for example `/etc/hoteldruid/channels-host.env` with mode `600`. Use a long random admin token and add only the partner credentials the hotel needs:

~~~text
HOTELDRUID_HOST_ADMIN_TOKEN=<long-random-admin-token>
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_DATA=/data
HOTELDRUID_HOST_WIDGET_ORIGINS=https://www.hotel.example
~~~

~~~bash
docker volume create hoteldruid-host-data
docker run -d --name hoteldruid-channels-host \
  --restart unless-stopped \
  --env-file /etc/hoteldruid/channels-host.env \
  -p 127.0.0.1:8081:8080 \
  -v hoteldruid-host-data:/data \
  hoteldruid-channels-host
curl -f http://127.0.0.1:8081/health
~~~

The container runs as the non-root `app` user. A new named volume inherits the writable `/data` folder. If a host folder is mounted instead, make it writable by that user. Do not leave the data folder unset: outside the container it defaults to a temporary folder.

### 4. Put TLS 1.3 in front of the agent

Terminate TLS 1.3 on a reverse proxy with a certificate that browsers trust. Keep the container port private to the proxy. The proxy must forward WebSocket upgrades for `/ws/hotel`. Example nginx configuration:

~~~nginx
server {
    listen 443 ssl;
    server_name channels.example;
    ssl_certificate     /etc/letsencrypt/live/channels.example/fullchain.pem;
    ssl_certificate_key /etc/letsencrypt/live/channels.example/privkey.pem;
    ssl_protocols       TLSv1.3;

    location / {
        proxy_pass http://127.0.0.1:8081;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Real-IP $remote_addr;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_set_header Upgrade $http_upgrade;
        proxy_set_header Connection $connection_upgrade;
        proxy_read_timeout 3600s;
    }
}
~~~

Add this mapping inside the nginx `http` block:

~~~nginx
map $http_upgrade $connection_upgrade {
    default upgrade;
    ''      close;
}
~~~

Landing pages can carry a web-form token in the query string. Avoid recording query strings in proxy access logs. Check `https://channels.example/health`. The hotel needs no inbound port.

### 5. Issue the hotel token and upload the hotel public key

~~~bash
curl -fsS https://channels.example/api/host/admin/tokens \
  -H "Authorization: Bearer $HOTELDRUID_HOST_ADMIN_TOKEN" \
  -H "Content-Type: application/json" \
  -d '{"role":"hotel","hotelId":"hotel","name":"hotel bridge"}'
~~~

The response contains the secret in `token`. It is shown once; the hosted agent stores only its hash. Save the secret itself, not the JSON response, as `<hotel-data>/channels/hosted.token`. Restrict that file so only the account running the bridge can read it. Use the same `hotelId` for the hotel's connector targets.

The bridge does not upload the hotel public key automatically. Call `GET /api/channels/public-key` on the hotel API, then send the returned `publicKeyPem` to the hosted agent:

~~~bash
curl -fsS -X PUT https://channels.example/api/host/hotel/public-key \
  -H "Authorization: Bearer $HOTEL_TOKEN" \
  -H "Content-Type: application/json" \
  --data @public-key.json
~~~

`public-key.json` is a JSON object with one property, `publicKeyPem`, containing the public key returned by the hotel. Alternatively, use `PUT /api/host/admin/hotels/{hotelId}/public-key` with the admin token. Never upload the private key. Without the public key, offline reservations fail with `hotel-key-missing`.

For the website or Google landing pages, also issue a `web-form` token for the relevant channel, as described in the [website README](../HotelDruid.Channels.Website/README.md).

### 6. Run the bridge on the hotel computer

Leave the existing five-minute `tick` in place: the Windows task **HotelDruid Channels**, or `hoteldruid-channels.timer` or cron on Linux. The bridge is a separate, continuously running process. It reconnects automatically after a dropped connection. Use the same hotel data folder and hotel URL as the installed tick.

Linux, as `/etc/systemd/system/hoteldruid-channels-bridge.service`:

~~~ini
[Unit]
Description=HotelDruid hosted channel bridge
After=network-online.target hoteldruid-desk.service
Wants=network-online.target

[Service]
Type=simple
ExecStart=/var/lib/hoteldruid/channels/HotelDruid.Channels.Agent bridge --data /var/lib/hoteldruid/houses/<house>/data --url http://127.0.0.1:<http-port> --hosted https://channels.example
Restart=always
RestartSec=5

[Install]
WantedBy=multi-user.target
~~~

~~~bash
sudo systemctl daemon-reload
sudo systemctl enable --now hoteldruid-channels-bridge
sudo journalctl -u hoteldruid-channels-bridge -f
~~~

Windows, in an elevated PowerShell. This creates a separate startup task for the bridge, running as Local Service like the tick:

~~~powershell
$exe  = 'C:\ProgramData\HotelDruid\app\channels\HotelDruid.Channels.Agent.exe'
$data = 'C:\ProgramData\HotelDruid\data'
$q = [char]34
$arguments = 'bridge --data ' + $q + $data + $q + ' --url https://127.0.0.1:5001 --hosted https://channels.example'
$action = New-ScheduledTaskAction -Execute $exe -Argument $arguments
$trigger = New-ScheduledTaskTrigger -AtStartup
$principal = New-ScheduledTaskPrincipal -UserId 'NT AUTHORITY\LOCAL SERVICE' -LogonType ServiceAccount -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)
Register-ScheduledTask -TaskName 'HotelDruid Channels Bridge' -Action $action -Trigger $trigger -Principal $principal -Settings $settings
Start-ScheduledTask -TaskName 'HotelDruid Channels Bridge'
~~~

Adjust the paths and ports to the installation. If only the `.dll` is installed, run it with `dotnet`. Run the website widget's `bridge` only as an alternative to the local agent's bridge for the same hotel.

### 7. Configure and verify channels

Map Booking.com, Google Hotels, Expedia, and Airbnb on Channels, following each connector's README. Keep OTA connectors in dry-run until partner certification is complete. Confirm that the bridge connects, that a preview or dry-run succeeds, and that the website widget returns a quote. The website needs no partner certification.

### 8. Back up, update, and restore

Stop the hosted agent briefly for a consistent backup, then copy the whole `/data` volume to protected storage:

~~~bash
mkdir -p /srv/hoteldruid-host-backup
docker stop hoteldruid-channels-host
docker run --rm -v hoteldruid-host-data:/data:ro -v /srv/hoteldruid-host-backup:/backup alpine tar -czpf /backup/hoteldruid-host-data.tgz -C /data .
docker start hoteldruid-channels-host
~~~

Protect the backup because it contains token hashes and encrypted pending requests. Store the environment file separately in protected secret storage. Keep the hotel's own backup and storage key as well.

To update, back up, build or load the new image, run `docker rm -f hoteldruid-channels-host`, and start the new image with the same command and the same volume. Do not delete the volume. To restore, stop and remove the container, restore the archive into the volume, and start the container again:

~~~bash
docker run --rm -v hoteldruid-host-data:/data -v /srv/hoteldruid-host-backup:/backup:ro alpine tar -xzpf /backup/hoteldruid-host-data.tgz -C /data
~~~

The bridge reconnects when the hosted agent returns.

### Environment variables

Each variable below can also be set with the configuration key shown. Configuration values take precedence over environment variables; see [HostOptions.cs](../HotelDruid.Channels.Host.Core/HostOptions.cs).

| Environment variable | Configuration key | Default | Purpose |
| --- | --- | --- | --- |
| `HOTELDRUID_HOST_DATA` | `HostData` | Temporary `hoteldruid-host` folder; `/data` in the container | File storage folder |
| `HOTELDRUID_HOST_ADMIN_TOKEN` | `HostAdminToken` | Empty | Admin routes; admin access is refused when empty |
| `HOTELDRUID_HOST_SECURE_PATH` | `HostSecurePath` | Off | Set to `true` to allow live public channels |
| `HOTELDRUID_HOST_PENDING_HOURS` | `HostPendingHours` | 48 | Lifetime of encrypted offline requests |
| `HOTELDRUID_HOST_PENDING_SECONDS` | `HostPendingSeconds` | 0 | Overrides the pending lifetime when greater than 0 |
| `HOTELDRUID_HOST_CACHE_HOURS` | `HostCacheHours` | 168 | Lifetime of cached availability and rates |
| `HOTELDRUID_HOST_WEBFORM_LIMIT` | `HostWebFormLimit` | 20 | Web-form requests per minute |
| `HOTELDRUID_HOST_ONLINE_WAIT` | `HostOnlineWait` | 25 | Seconds to wait for the online hotel to process a request |
| `HOTELDRUID_HOST_WIDGET_ORIGINS` | `HostAllowedWidgetOrigins` | Empty | Origins allowed to call the hosted agent from a browser |
| `HOTELDRUID_HOST_BOOKING_USERNAME` | `HostBookingUsername` | Empty | Booking.com machine-account username |
| `HOTELDRUID_HOST_BOOKING_PASSWORD` | `HostBookingPassword` | Empty | Booking.com machine-account password |
| `HOTELDRUID_HOST_BOOKING_POLL_SECONDS` | `HostBookingPollSeconds` | 60 | Booking.com poll interval; 0 turns background polling off |
| `HOTELDRUID_HOST_EXPEDIA_USERNAME` | `HostExpediaUsername` | Empty | Expedia partner username |
| `HOTELDRUID_HOST_EXPEDIA_PASSWORD` | `HostExpediaPassword` | Empty | Expedia partner password |
| `HOTELDRUID_HOST_EXPEDIA_POLL_SECONDS` | `HostExpediaPollSeconds` | 60 | Expedia poll interval; 0 turns background polling off |
| `HOTELDRUID_HOST_AIRBNB_CLIENT_ID` | `HostAirbnbClientId` | Empty | Airbnb client id |
| `HOTELDRUID_HOST_AIRBNB_TOKEN` | `HostAirbnbToken` | Empty | Airbnb access token |
| `HOTELDRUID_HOST_AIRBNB_POLL_SECONDS` | `HostAirbnbPollSeconds` | 60 | Airbnb poll interval; 0 turns background polling off |

## Hosted agent reference

`components/channels/HotelDruid.Channels.Host` is a separate ASP.NET Core service. It keeps one JSON file per record under a data folder. There is no database. Cached availability, rate plans, token hashes, and delivery state stay until they expire or a later publish replaces them.

The hotel never accepts inbound channel traffic. `HotelDruid.Channels.Agent bridge` opens `wss://` to the hosted agent with the hotel token. Loopback `ws://` is allowed for tests. Local `tick` stays the default when no hosted URL is set.

Communication is event envelopes on that socket: `availability.published`, `rates.published`, `booking.mapping.published`, `booking.state.published`, `booking.report.requested`, `booking.report.processed`, `reservation.requested`, `reservation.processed`, `pending.pickup`, `pending.acked`, and `heartbeat`. Delivery state changes only after the hotel reports the action.

#### Tokens

The hosted agent stores only a SHA-256 hash of each token, the same way as a personal access token. The secret is shown once.

- **Hotel token.** Opens `/ws/hotel` and the hotel publish routes.
- **OTA token.** Scoped to one channel. It reads that channel's cached availability and rates, submits requests, and reads its own delivery status.
- **Web-form token.** Scoped to one channel. It submits requests and may read public availability and rates. It is rate-limited per token and address, and it can be revoked or replaced.

Admin routes need `HOTELDRUID_HOST_ADMIN_TOKEN` (or `--admin-token`). They create, list, revoke, and replace tokens, and they store the hotel RSA public key.

#### Online and offline

An OTA or web form posts `POST /api/host/requests`. The hosted agent reads the cached availability and does not rewrite it. While the hotel socket is open, the request is forwarded as `reservation.requested` and stays `forwarded` until the hotel sends `reservation.processed` with the confirmation code and status.

While the hotel is offline, an instant booking (`requestType: booking`) is refused with HTTP 503 and `hotel_offline`. A reservation-style request is encrypted with the hotel public key (RSA-OAEP-SHA256 wrapping AES-GCM) and stored as `pending_at_agent`. The unencrypted file holds only the request id, channel, booking reference, dates, status, and expiry. When the hotel reconnects, the hosted agent sends `pending.pickup`. The local agent decrypts with the private key in `ChannelKeys`, posts `POST /api/channels/reservations`, and sends `pending.acked` only after that save. The encrypted file is deleted after that ack, or after the pending expiry.

```
HotelDruid.Channels.Agent bridge --data <folder> --hosted https://channels.example
```

The hotel token file defaults to `<data>/channels/hosted.token`.
