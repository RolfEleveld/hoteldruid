# Channel management

Channel management is an add-on beside the hotel API, in the same way as personal access tokens. The library is `components/channels/HotelDruid.Channels`. The local agent is `components/channels/HotelDruid.Channels.Agent`. The hosted agent is `components/channels/HotelDruid.Channels.Host`. Booking.com is `components/channels/HotelDruid.Channels.BookingCom`. Google Hotels is `components/channels/HotelDruid.Channels.Google`. Expedia is `components/channels/HotelDruid.Channels.Expedia`. Airbnb is `components/channels/HotelDruid.Channels.Airbnb`. The hotel website widget is `components/channels/HotelDruid.Channels.Website`. Host.Core is `components/channels/HotelDruid.Channels.Host.Core`. Shared OTA XML is `components/channels/HotelDruid.Channels.OtaXml`. Secure storage and TLS are extensions in `components/extensions`. The API loads the library. Channel records stay in the hotel data folder as one JSON file each. There is no database.

A plain hotel runs with no channel components added. Adding a channel adds the components it needs. The catalog is [components.md](components.md). The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility.

The feature is off until an administrator turns on **Allow channel management** on Setup. While it is off, channel writes are refused and the agent tick does nothing.

**Assure secure path and storage** is a separate Setup switch. On, the hotel requires TLS 1.3, keeps a storage key outside the data folder, encrypts hotel files, and encrypts export packages. The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility. `GET /api/system/secure-path` reports TLS, disk encryption, folder encryption, and the storage key. The hosted agent uses the same rule when `HOTELDRUID_HOST_SECURE_PATH=true`. Booking.com depends on both switches. The hotel still completes its own Booking.com onboarding: property account, Connectivity agreement, and room and rate mapping. A hotel that is already deployed moves onto this path with the export and import steps in [Export and restore](export-and-restore.md).

PAT is a requirement when the agent signs in with a token. The PAT feature stays a separate switch.

## What this slice includes

- The `HotelDruid.Channels` project and its Setup switch
- A hotel key pair, created when channel management is turned on. The public key can later be given to a hosted agent. The private key stays in the hotel data folder.
- A stand-in connector. It queues reservation-style requests in the hotel files. The agent tick stores each one as a delivery and saves it through the shared booking path.
- Room types and offers. A room type groups hotel rooms. Rate plans stay assigned per room. An offer is a room type sold with one Daily tariff that is assigned to every room of that type. Weekly and Monthly tariffs stay on the desk.
- Channel sets and availability. A set names the Daily offers one channel sells. An offer is one room type and one Daily tariff, so the set is how the hotel enables rate plans on that channel, including the hotel website. Availability is counted from hotel stays. An agent tick writes a snapshot per channel.
- Incoming reservations. A tick assigns a free room of the offer, stores the stay as Incoming or confirmed, and puts a conflict on Received. The same channel and booking reference is stored once. A reservation with more than one room becomes one stay per room in a single stay group. The group id is the Booking.com reservation reference, or the first room booking reference when that reservation reference is missing. Confirm, modify, and cancel act on the whole group. A later modification of that reference updates the existing stay. A cancellation writes the cancelled-booking archive and releases the room.
- MCP tools for channels, Received, and confirmation lookup. Channel tools say so when channel management is off. Inbox tools use the shared booking path.
- A landing widget on Home. It appears only while channel management is on. Each activated channel shows its last bookings. The count defaults to 3 and is set on the widget menu. The widget also shows how many Incoming bookings wait on Received.
- A local agent that runs on a schedule and calls the hotel API on the same machine
- A hosted agent, `HotelDruid.Channels.Host`. The hotel connects outbound over HTTPS WebSockets. The hotel needs no inbound port.
- A hotel website sales channel. Adding the `website` recipe creates that channel. The website widget component serves the booking page, can tick and bridge like the local agent, and posts quotes and stay requests to the hosted agent. A web-form token quotes from the cached website availability and daily rates, then submits a booking or a reservation. The hotel website can embed the widget or link the landing page. Only offers the hotel enabled on the website channel set are quoted. Optional enabled offer ids and tariff ids keep only those rate plans. This channel does not follow the Booking.com connector set.
- A Google Hotels ARI connector on the hosted agent. Cached availability and daily rates are pushed as Hotel Center XML when a snapshot changes. Delivery state advances only after Google accepts the payload. The Channels page maps the Google hotel, property, landing page, room types, and offers. Channels also shows the latest Google Hotels delivery report.
- A Booking.com Connectivity connector on the hosted agent. Cached availability and daily rates are pushed as OTA 2003B XML. Reservations are polled and acknowledged only after the hotel or the encrypted offline queue has acted. The Channels page maps the Booking.com hotel, room types, and offers. A desk no-show on a Booking.com stay is reported back to Booking.com. Payment-detail exchange with the OTA stays off.
- An Expedia connector on the hosted agent. Cached availability and daily rates are pushed as OTA XML. Reservations are polled and acknowledged only after the hotel or the encrypted offline queue has acted. The Channels page maps the Expedia property, room types, and offers. Channels also shows the latest Expedia delivery report. Only hotel-enabled channel-set offers are published. A rate-plan map with rows keeps only those mapped offers.
- An Airbnb connector on the hosted agent. Cached availability and daily rates are pushed as calendar JSON. Reservations are polled and acknowledged only after the hotel or the encrypted offline queue has acted. The Channels page maps the Airbnb listing, room types, and offers. Channels also shows the latest Airbnb delivery report. The same hotel-enabled offer and rate-plan rules apply.

## Local agent sign-in

The agent calls the hotel on loopback.

- **Service account.** The scheduled task (Windows Local Service) or the systemd timer or cron job (Linux) runs the agent. The agent sends `X-HotelDruid-Channel-Agent: local` and no PAT. The hotel accepts that call only from this computer.
- **PAT.** When personal access tokens are allowed, Channels can be set to PAT sign-in. The token is stored in a file readable only by the service account, default `<data>/channels/agent.pat`. The agent sends `Authorization: Basic` with Base64 of `:{PAT}`. The token needs `channels:write` for a tick, and the owner must be an administrator.

A service-account tick is accepted only from this computer. A PAT tick is the other choice, including when the desk requires sign-in.

## Schedule

Windows install registers the task `HotelDruid Channels`. It runs every five minutes as Local Service.

Linux install registers `hoteldruid-channels.timer`, or a cron line every five minutes when systemd is not available.

The agent exits cleanly when channel management is off.

## Storage

```
<data>/collections/channels/<id>.json
<data>/collections/channel_agent/settings.json
<data>/collections/channel_agent/state.json
<data>/collections/channel_keys/hotel.json
<data>/collections/channel_standin/<id>.json
<data>/collections/channel_deliveries/<id>.json
<data>/collections/channel_room_types/<id>.json
<data>/collections/channel_offers/<id>.json
<data>/collections/channel_sets/<id>.json
<data>/collections/channel_availability/<channelId>.json
<data>/channels/agent.pat
```

The hotel key file holds the private key. Export of the public key is `GET /api/channels/public-key`.

## Desk

Setup has the allowed-feature switch. **Channels** shows the agent sign-in, the last tick, the stand-in channel, incoming reservations, room types, rate plans per room, offers, channel sets, Booking.com mapping, Booking.com delivery state, and availability. An administrator can queue a stand-in request and run a tick from that page when the browser is on the hotel computer.

Home shows a **Channel bookings** widget while channel management is on. Each activated channel lists its last bookings, three by default. The widget menu sets how many bookings to show. Inactive channels stay off the widget. The same widget shows the Incoming waiting-list count and opens Received, where those stays are confirmed or declined. When channel management is off, the widget is hidden.

## Room types and offers

A room type is a named group of rooms. A room belongs to one type. The type can set a maximum guest count. Room files themselves stay unchanged.

Each room keeps the tariffs assigned to it. `GET /api/channels/rate-plans` lists those rate plans per room.

An offer names a room type and one Daily tariff. The tariff must be active and assigned to every room of the type. A Weekly or Monthly tariff is refused. An offer that is in a channel set cannot be deleted.

## Channel sets and availability

A channel set is one JSON file. It names a channel and the Daily offers that channel sells. An optional allotment caps how many rooms the set publishes on a night. Closed stops the sale: published availability is zero.

Availability is derived. A room is free on a night when no occupying stay holds it and the room is not blocked or in maintenance. Departure morning is free for the next arrival. An incoming reservation that holds a room reduces the count.

## Incoming reservations

An incoming reservation is saved through `BookingService`, the same path as the desk. The hotel creates the guest, assigns a running confirmation number, and shows the Base58 `XXX-XXX` code.

The channel names a Daily offer, or the first offer in an open set for that channel. A free sellable room of that type is assigned. A requested room is kept when it belongs to the type and is free. Departure morning is free.

A reservation-style request, or a channel that needs approval, stays Incoming on Received. An instant booking is confirmed when the channel does not need approval and a room was assigned.

When no room is free, the set is closed, the allotment is already used, or the guest count is above the type, the stay is Incoming without a room. It waits on Received. It does not hold a room.

The pair of channel id and booking reference is stored once. A repeat returns the stay already saved.

After each reservation the availability snapshot is written again.

```
GET    /api/channels/reservations
POST   /api/channels/reservations
```

MCP can read the same records. `list_channels` returns each channel, whether it is active, the approval rule, and the Daily offers in its sets. `read_channel` adds room types and the last availability snapshot. `list_channel_bookings` lists stays from a channel. When **Allow channel management** is off, those tools say so. `list_inbox`, `confirm_inbox_booking`, `decline_inbox_booking`, `find_booking_by_confirmation`, and `process_channel_inbox` work on Received and the booking path. See [MCP](mcp.md).

`GET /api/channels/availability` needs `from` and `to` (`yyyy-MM-dd`, `to` after `from`). `channelId` is optional. An agent tick writes `collections/channel_availability/<channelId>.json`. The hotel default horizon stays 90 nights and is `AvailabilityHorizonDays` on the agent settings, up to 730 nights. A snapshot is rewritten only when its hash changes.

Known OTA channels use their own horizon. A `booking.com` or `google` channel publishes 370 nights and never less than 365. That rule does not change the stand-in or hotel default.

## Hosted agent

`components/channels/HotelDruid.Channels.Host` is a separate ASP.NET Core service. It keeps one JSON file per record under a data folder. There is no database. Cached availability, rate plans, token hashes, and delivery state stay until they expire or a later publish replaces them.

The hotel never accepts inbound channel traffic. `HotelDruid.Channels.Agent bridge` opens `wss://` to the hosted agent with the hotel token. Loopback `ws://` is allowed for tests. Local `tick` stays the default when no hosted URL is set.

Communication is event envelopes on that socket: `availability.published`, `rates.published`, `booking.mapping.published`, `booking.state.published`, `booking.report.requested`, `booking.report.processed`, `reservation.requested`, `reservation.processed`, `pending.pickup`, `pending.acked`, and `heartbeat`. Delivery state changes only after the hotel reports the action.

### Tokens

The hosted agent stores only a SHA-256 hash of each token, the same way as a personal access token. The secret is shown once.

- **Hotel token.** Opens `/ws/hotel` and the hotel publish routes.
- **OTA token.** Scoped to one channel. It reads that channel's cached availability and rates, submits requests, and reads its own delivery status.
- **Web-form token.** Scoped to one channel. It submits requests and may read public availability and rates. It is rate-limited per token and address, and it can be revoked or replaced.

Admin routes need `HOTELDRUID_HOST_ADMIN_TOKEN` (or `--admin-token`). They create, list, revoke, and replace tokens, and they store the hotel RSA public key.

### Online and offline

An OTA or web form posts `POST /api/host/requests`. The hosted agent reads the cached availability and does not rewrite it. While the hotel socket is open, the request is forwarded as `reservation.requested` and stays `forwarded` until the hotel sends `reservation.processed` with the confirmation code and status.

While the hotel is offline, an instant booking (`requestType: booking`) is refused with HTTP 503 and `hotel_offline`. A reservation-style request is encrypted with the hotel public key (RSA-OAEP-SHA256 wrapping AES-GCM) and stored as `pending_at_agent`. The unencrypted file holds only the request id, channel, booking reference, dates, status, and expiry. When the hotel reconnects, the hosted agent sends `pending.pickup`. The local agent decrypts with the private key in `ChannelKeys`, posts `POST /api/channels/reservations`, and sends `pending.acked` only after that save. The encrypted file is deleted after that ack, or after the pending expiry.

```
HotelDruid.Channels.Agent bridge --data <folder> --hosted https://channels.example
```

The hotel token file defaults to `<data>/channels/hosted.token`.

## Booking widget

The hosted agent serves a booking widget with no npm or CDN runtime. `/widget` and `/book` are the landing page. `/widget/embed.js` mounts a responsive iframe on the hotel website.

A quote reads the cached availability snapshot and the cached daily offer rates. If either snapshot is missing or expired, the hosted agent refuses the quote and does not invent availability. A stay uses every night from arrival up to, but not including, departure. A closed set or a stop-sell night is not sold. The total is the sum of the cached nightly prices, plus `PricePerPerson` for each extra guest on each night.

```
GET  /api/widget/quotes?arrival=YYYY-MM-DD&departure=YYYY-MM-DD&guests=2
POST /api/widget/requests
```

`/api/host/widget/quotes` and `/api/host/widget/requests` are the same routes. Both need a web-form token (`Authorization: Bearer`, or `token` / `access_token` on the query). The token is scoped to one channel, rate-limited, and can be revoked or replaced. The quote returns nightly prices, the stay total, currency, occupancy, `booking` or `reservation`, and whether the hotel socket is open.

The landing page accepts `arrival` or `checkin`, `departure` or `checkout`, `guests` or `adults`, `roomType`, `offer` or `rate`, `lang` (`en`, `de`, `es`, `it`), and `token`. Those values are HTML-escaped. Google Free Booking Links can land on `/book` with the same dates and the matching price.

Issue a web-form token:

```
POST /api/host/admin/tokens
Authorization: Bearer <admin>
{ "role": "web-form", "channelId": "website", "name": "website" }
```

Allow the hotel website to call the hosted agent from the browser:

```
HOTELDRUID_HOST_WIDGET_ORIGINS=https://villa-annunziata.example
```

The same list can be set as `HostAllowedWidgetOrigins`. Only those origins receive CORS headers.

Embed on the hotel site:

```
<div id="book"></div>
<script src="https://channels.example/widget/embed.js"
        data-host="https://channels.example"
        data-token="hdweb_..."
        data-lang="en"
        data-target="#book"></script>
```

Or link the landing page:

```
https://channels.example/book?checkin=2026-07-01&checkout=2026-07-04&adults=2&lang=en&token=hdweb_...
```

While the hotel is online, the widget waits for the hotel action and then shows the `XXX-XXX` confirmation code, or the Incoming / waiting-list status. While the hotel is offline, an instant booking is refused with `hotel_offline`. A reservation is encrypted with the hotel public key and stored as `pending_at_agent`. The hosted agent still keeps no readable guest name, email, phone, or notes.

The hotel bridge publishes daily offer rates from `GET /api/channels/offer-rates` together with room types, currency, and whether the channel needs approval.

## Google Hotels ARI

The hosted agent can push Availability, Rates, and Inventory to Google Hotel Center. The hotel still connects outbound over HTTPS WebSockets. Google never calls the hotel. Configuration and delivery state are one JSON file each under the hosted-agent data folder. There is no database. The hosted agent still stores no readable guest name, email, phone, or notes.

Admin routes use the same admin token as the other hosted-agent admin routes.

```
PUT    /api/host/admin/google/{hotelId}
GET    /api/host/admin/google/{hotelId}
DELETE /api/host/admin/google/{hotelId}
POST   /api/host/admin/google/{hotelId}/push
GET    /api/host/admin/google/{hotelId}/preview
GET    /api/host/admin/google/{hotelId}/listings
GET    /api/host/google/landing-pages/{hotelId}
```

`PUT` stores `partnerId` or `accountId`, `googleHotelId`, `channelId`, `baseUrl` (default `https://www.google.com`), `landingPageBaseUrl`, property name, address, city, country, currency, latitude, longitude, phone, `horizonDays` (default 370, minimum 365), `roomTypeMap`, `ratePlanMap`, `enabled`, and `dryRun`. A cached snapshot shorter than 365 nights is refused. The desk can store the same mapping at `PUT /api/channels/google-mapping`. Files:

```
<data>/collections/host_google_ari/<hotelId>.json
<data>/collections/host_google_ari_state/<hotelId>.json
```

When the hotel publishes a changed availability or rate snapshot, or when an administrator posts the push route, the hosted agent reads the cached snapshots for that channel. A missing or expired snapshot is refused and nothing is sent. The connector builds:

- `Transaction` property data with `<RoomData>` and `<PackageData>` to `/travel/hotels/uploads/property_data`
- `OTA_HotelInvCountNotifRQ` inventory counts to `/travel/hotels/uploads/ota/hotel_inv_count_notif`
- `OTA_HotelRateAmountNotifRQ` nightly rates to `/travel/hotels/uploads/ota/hotel_rate_amount_notif`
- `OTA_HotelAvailNotifRQ` open/close and stay rules to `/travel/hotels/uploads/ota/hotel_avail_notif`

Each message is UTF-8 `application/xml` and stays under 5 MB. Consecutive nights with the same count, price, or restriction are written as one `Start`/`End` range. Nightly amounts match the `/book` quote: the cached room price, plus `PricePerPerson` for each extra guest.

The payload hash is compared with `lastPushedHash`. An unchanged hash is not sent again. Google can answer HTTP 200 with `<Errors>` or `<Issues>` in the XML body. That counts as a failed delivery. `lastPushedHash` and `lastSuccessUtc` move only after HTTP 2xx and a clean XML body. A failure is stored with its time, and the next snapshot event or manual push retries the unacknowledged state.

`DryRun` builds and validates the XML and does not POST it. `GET /api/host/admin/google/{hotelId}/preview` returns the same ARI messages, plus the hotel list and the landing-page feed. Use that for Hotel Center certification before the first live push. Point `baseUrl` at a staging or mock host for the same checks.

The landing-page feed is Google `<PointsOfSale>` XML. The URL is the hotel `/book` page with the web-form token and Google variables `(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)`, `(CHECKOUTYEAR)-(CHECKOUTMONTH)-(CHECKOUTDAY)`, `(NUM-ADULTS)`, `(ROOM-ID)`, `(RATE-PLAN-ID)`, and `(USER-LANGUAGE)`. Those names match the `/book` query parameters `checkin`, `checkout`, `adults`, `roomType`, `offer`, and `lang`. `GET /api/host/admin/google/{hotelId}/listings` returns the hotel-list XML built from the stored property metadata.

Hotel Center onboarding still needs the partner account, the hotel list, and this landing-page feed. Google authenticates ARI uploads by IP allowlisting. Give Hotel Center the public addresses of the hosted agent. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Certification is a later request to Google, made when a live hotel asks for production traffic. The software component set is already in place, including preview and dry-run. The hosting service can run that validation as a later live-hotel job. The certification notes are in [components/channels/HotelDruid.Channels.Google/README.md](../components/channels/HotelDruid.Channels.Google/README.md).

## Booking.com Connectivity

The hosted agent can push Availability, Rates, and Inventory to Booking.com and poll reservations. The hotel still connects outbound over HTTPS WebSockets. Booking.com never calls the hotel. Configuration and delivery state are one JSON file each under the hosted-agent data folder. There is no database. The hosted agent still stores no readable guest name, email, phone, or notes.

Admin routes use the same admin token as the other hosted-agent admin routes.

```
PUT    /api/host/admin/booking/{hotelId}
GET    /api/host/admin/booking/{hotelId}
DELETE /api/host/admin/booking/{hotelId}
POST   /api/host/admin/booking/{hotelId}/push
POST   /api/host/admin/booking/{hotelId}/poll
POST   /api/host/admin/booking/{hotelId}/report
GET    /api/host/admin/booking/{hotelId}/preview
```

The Channels page stores the Google Hotels mapping on the hotel: Google hotel id, partner or account, landing page, room-type map, offer map, enabled, and dry run. The hosted agent publishes the latest Google push state back to the hotel, and Channels shows that delivery report.

The Channels page stores the same mapping on the hotel: Booking.com hotel id, channel, optional machine-account username, currency, room-type map, offer map, enabled, and dry run. The machine-account password stays on the hosted agent. When the hotel bridge connects, it publishes that mapping as `booking.mapping.published`, and the hosted agent stores it as the Booking.com target.

Payment-detail exchange with Booking.com is a locked setting and stays off. The connector notices a guarantee on a reservation and can build an invalid-card report, and it does not read, store, or send card numbers, CVC, or expiry. A save that asks to turn payment-detail exchange on is stored as off. The Channels checkbox is shown disabled.

When the desk marks a Booking.com stay as a no-show, the hotel queues a report. The hosted bridge sends `booking.report.requested`. The hosted agent posts Booking.com B.XML to `/hotels/xml/reporting` with `is_no_show`, including the room reservation id when the stay has one. Dry run builds that XML and does not post it. Booking.com does not put the room back on sale by itself, so the hotel also rewrites availability. The same stay is reported once.

Each channel does not keep its own latest-state report. The stand-in channel already shows the last local agent tick. Booking.com delivery happens on the hosted agent, so that agent publishes `booking.state.published` with the last availability push, reservation poll, and no-show report. The hotel stores that copy, and Channels shows it. Google Hotels keeps its own hosted delivery state and does not use this Booking.com report.

`PUT` stores `bookingHotelId`, `channelId`, `username` (optional override), `baseUrl` (default `https://supply-xml.booking.com`), `secureBaseUrl` (default `https://secure-supply-xml.booking.com`), `currencyCode`, `horizonDays` (default 370, minimum 365, up to 730), `roomTypeMap`, `ratePlanMap`, `enabled`, and `dryRun`. A cached snapshot shorter than 365 nights is refused. Files:

```
<data>/collections/host_booking/<hotelId>.json
<data>/collections/host_booking_state/<hotelId>.json
<data>/collections/host_booking_reservations/<id>.json
```

Machine-account credentials stay out of those files:

```
HOTELDRUID_HOST_BOOKING_USERNAME=...
HOTELDRUID_HOST_BOOKING_PASSWORD=...
HOTELDRUID_HOST_BOOKING_POLL_SECONDS=60
```

The same values can be set as `HostBookingUsername`, `HostBookingPassword`, and `HostBookingPollSeconds`. A poll interval of 0 turns the background poll off. Live posts use HTTP Basic authentication.

When the hotel publishes a changed availability or rate snapshot, or when an administrator posts the push route, the hosted agent reads the cached snapshots for that channel. A missing or expired snapshot is refused and nothing is sent. The connector builds:

- `OTA_HotelInvCountNotifRQ` inventory counts to `/hotels/ota/OTA_HotelInvCountNotif`
- `OTA_HotelRateAmountNotifRQ` nightly rates to `/hotels/ota/OTA_HotelRateAmountNotif`
- `OTA_HotelAvailNotifRQ` open/close, min stay, and CTA to `/hotels/ota/OTA_HotelAvailNotif`

Each message is UTF-8 `application/xml`. Consecutive nights with the same count, price, or restriction are written as one `Start`/`End` range. Nightly amounts match the `/book` quote: the cached room price, plus `PricePerPerson` for each extra guest. Room type and offer ids are mapped through `roomTypeMap` and `ratePlanMap`.

The payload hash is compared with `lastPushedHash`. An unchanged hash is not sent again unless the push is forced. Booking.com can answer HTTP 200 with `<Errors>`, `<Error>`, or `<fault>` in the XML body. That counts as a failed delivery. `lastPushedHash` and `lastSuccessUtc` move only after HTTP 2xx and a clean XML body. A failure is stored with its time, and the next snapshot event or manual push retries the unacknowledged state.

`DryRun` builds and validates the XML and does not POST it. `GET /api/host/admin/booking/{hotelId}/preview` returns the same messages. Point `baseUrl` at a staging or mock host for the same checks.

Reservation poll posts `OTA_HotelResNotifRQ` and `OTA_HotelResModifyNotifRQ` to the secure base URL. New bookings, modifications, and cancellations are parsed for reservation id, guest details, dates, room type, rate plan, occupancy, price, currency, status, and notes. Each one is handed to the hosted request path with its event. While the hotel socket is open, the request is forwarded and Booking.com is acknowledged only after `reservation.processed`. A new reservation is stored once for that channel and booking reference. A reservation with more than one room stores one stay per room in a stay group. The group id is the Booking.com reservation reference, or the first room booking reference when that reservation reference is missing. A one-room reservation stays a single stay with no group. A modification updates that same stay or every room in the group: dates, guest, occupancy, and room when the new nights are free. If the new nights are taken, the original stay stays in place and the delivery is marked conflict. A cancellation archives the stay, or every stay in the group, and frees the room. While the hotel is offline, a reservation, modification, or cancellation is encrypted with the hotel public key and stored as `pending_at_agent`, then acknowledged. An instant booking is refused with `hotel_offline` and is not acknowledged. A failed handoff is not acknowledged, so Booking.com keeps the reservation for retry. The same channel, booking reference, and event is stored once.

Booking.com Connectivity Partner requirements still apply. Access needs a Connectivity Partner agreement, a machine account, mapped room types and rate plans, and at least a 12-month availability horizon. Booking.com currently onboards channel managers and PMS partners rather than a single property. Certification is a later request to Booking.com, made when a live hotel asks for production traffic. The software component set is already in place, including dry-run. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Do not commit machine-account passwords. The certification notes are in [components/channels/HotelDruid.Channels.BookingCom/README.md](../components/channels/HotelDruid.Channels.BookingCom/README.md).

Container:

```
docker build -f deploy/container/Dockerfile.channels-host -t hoteldruid-channels-host .
docker run --rm -p 8080:8080 -e HOTELDRUID_HOST_ADMIN_TOKEN=... -v host-data:/data hoteldruid-channels-host
```

```
GET    /api/channels/room-types
POST   /api/channels/room-types
DELETE /api/channels/room-types/{id}
GET    /api/channels/offers
POST   /api/channels/offers
DELETE /api/channels/offers/{id}
GET    /api/channels/rate-plans
GET    /api/channels/offer-rates
GET    /api/channels/sets
POST   /api/channels/sets
DELETE /api/channels/sets/{id}
GET    /api/channels/availability
GET    /api/channels/availability/snapshots
GET    /api/channels/reservations
POST   /api/channels/reservations
GET    /api/channels/booking-status
POST   /api/channels/booking-status
GET    /api/channels/booking-reports
POST   /api/channels/booking-reports/{id}/acked
GET    /api/channels/components
POST   /api/channels/components/{id}
POST   /api/channels/recipes/{recipe}
```

## Expedia

The hosted agent can push Availability, Rates, and Inventory to Expedia and poll reservations. The hotel still connects outbound over HTTPS WebSockets. Expedia never calls the hotel. Configuration and delivery state are one JSON file each under the hosted-agent data folder. There is no database. The hosted agent still stores no readable guest name, email, phone, or notes.

Admin routes use the same admin token as the other hosted-agent admin routes.

```
PUT    /api/host/admin/expedia/{hotelId}
GET    /api/host/admin/expedia/{hotelId}
DELETE /api/host/admin/expedia/{hotelId}
POST   /api/host/admin/expedia/{hotelId}/push
POST   /api/host/admin/expedia/{hotelId}/poll
GET    /api/host/admin/expedia/{hotelId}/preview
POST   /api/host/admin/expedia/{hotelId}/reservations
```

`PUT` stores `propertyId`, `channelId`, `username` (optional override), `baseUrl` (default `https://services.expediapartnercentral.com`), `currencyCode`, `horizonDays` (default 370, minimum 365), `roomTypeMap`, `ratePlanMap`, `enabled`, and `dryRun`. A cached snapshot shorter than 365 nights is refused. The desk can store the same mapping at `PUT /api/channels/expedia-mapping`. Files:

```
<data>/collections/host_expedia/<hotelId>.json
<data>/collections/host_expedia_state/<hotelId>.json
<data>/collections/host_expedia_reservations/<id>.json
```

Partner credentials stay out of those files:

```
HOTELDRUID_HOST_EXPEDIA_USERNAME=...
HOTELDRUID_HOST_EXPEDIA_PASSWORD=...
HOTELDRUID_HOST_EXPEDIA_POLL_SECONDS=60
```

The same values can be set as `HostExpediaUsername`, `HostExpediaPassword`, and `HostExpediaPollSeconds`. A poll interval of 0 turns the background poll off. Live posts use HTTP Basic authentication.

When the hotel publishes a changed availability or rate snapshot, or when an administrator posts the push route, the hosted agent reads the cached snapshots for that channel. A missing or expired snapshot is refused and nothing is sent. The connector builds inventory, rates, and availability XML to `/eqc/ar/inv`, `/eqc/ar/rate`, and `/eqc/ar/avail`. Nightly amounts match the `/book` quote. Room type and offer ids are mapped through `roomTypeMap` and `ratePlanMap`.

The payload hash is compared with `lastPushedHash`. An unchanged hash is not sent again. `lastPushedHash` and `lastSuccessUtc` move only after Expedia accepts the payload. `DryRun` builds and validates the XML and does not POST it. `GET /api/host/admin/expedia/{hotelId}/preview` returns the same messages.

Reservation poll posts `OTA_ReadRQ` to `/eqc/br`. New bookings, modifications, and cancellations use the shared booking path. Expedia is acknowledged at `/eqc/bc` only after the hotel or the encrypted queue has acted. The same channel, booking reference, and event is stored once.

Expedia certification is a later request to Expedia, made when a live hotel asks for production traffic. The software component set is already in place, including preview and dry-run. The hosting service can run that validation as a later live-hotel job. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Do not commit partner passwords. The certification notes are in [components/channels/HotelDruid.Channels.Expedia/README.md](../components/channels/HotelDruid.Channels.Expedia/README.md).

## Airbnb

The hosted agent can push the calendar to Airbnb and poll reservations. The hotel still connects outbound over HTTPS WebSockets. Airbnb never calls the hotel. Configuration and delivery state are one JSON file each under the hosted-agent data folder. There is no database. The hosted agent still stores no readable guest name, email, phone, or notes.

Admin routes use the same admin token as the other hosted-agent admin routes.

```
PUT    /api/host/admin/airbnb/{hotelId}
GET    /api/host/admin/airbnb/{hotelId}
DELETE /api/host/admin/airbnb/{hotelId}
POST   /api/host/admin/airbnb/{hotelId}/push
POST   /api/host/admin/airbnb/{hotelId}/poll
GET    /api/host/admin/airbnb/{hotelId}/preview
POST   /api/host/admin/airbnb/{hotelId}/reservations
```

`PUT` stores `listingId`, `channelId`, `clientId` (optional override), `baseUrl` (default `https://api.airbnb.com`), `currencyCode`, `horizonDays` (default 370, minimum 365), `roomTypeMap`, `ratePlanMap`, `enabled`, and `dryRun`. A cached snapshot shorter than 365 nights is refused. The desk can store the same mapping at `PUT /api/channels/airbnb-mapping`. Files:

```
<data>/collections/host_airbnb/<hotelId>.json
<data>/collections/host_airbnb_state/<hotelId>.json
<data>/collections/host_airbnb_reservations/<id>.json
```

Partner credentials stay out of those files:

```
HOTELDRUID_HOST_AIRBNB_CLIENT_ID=...
HOTELDRUID_HOST_AIRBNB_TOKEN=...
HOTELDRUID_HOST_AIRBNB_POLL_SECONDS=60
```

The same values can be set as `HostAirbnbClientId`, `HostAirbnbToken`, and `HostAirbnbPollSeconds`. A poll interval of 0 turns the background poll off. Live posts use a Bearer token.

When the hotel publishes a changed availability or rate snapshot, or when an administrator posts the push route, the hosted agent reads the cached snapshots for that channel. A missing or expired snapshot is refused and nothing is sent. The connector posts calendar JSON to `/v2/calendar`. Nightly amounts match the `/book` quote. Room type and offer ids are mapped through `roomTypeMap` and `ratePlanMap`.

The payload hash is compared with `lastPushedHash`. An unchanged hash is not sent again. `lastPushedHash` and `lastSuccessUtc` move only after Airbnb accepts the payload. `DryRun` builds the calendar and does not POST it. `GET /api/host/admin/airbnb/{hotelId}/preview` returns the same calendar.

Reservation poll reads `/v2/reservations`. New bookings, modifications, and cancellations use the shared booking path. Airbnb is acknowledged at `/v2/reservations/{code}/confirm` only after the hotel or the encrypted queue has acted. The same channel, booking reference, and event is stored once.

Airbnb certification is a later request to Airbnb, made when a live hotel asks for production traffic. The software component set is already in place, including preview and dry-run. The hosting service can run that validation as a later live-hotel job. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Do not commit access tokens. The certification notes are in [components/channels/HotelDruid.Channels.Airbnb/README.md](../components/channels/HotelDruid.Channels.Airbnb/README.md).

## Hotel website

The hotel website widget is `components/channels/HotelDruid.Channels.Website`. It does not follow the Booking.com mapping, poll, or certification set. The process can tick and bridge like the local agent. It can also serve `/widget` and `/book`, then post quotes and stay requests to the hosted agent.

```
HotelDruid.Channels.Website tick --data <folder> --url https://127.0.0.1:8443
HotelDruid.Channels.Website bridge --data <folder> --hosted https://channels.example
HotelDruid.Channels.Website serve --hosted https://channels.example --token hdweb_...
HotelDruid.Channels.Website quote --hosted https://channels.example --token hdweb_... --arrival 2026-07-01 --departure 2026-07-04
HotelDruid.Channels.Website request --hosted https://channels.example --token hdweb_... --body stay.json
```

The hosted agent still serves the same widget and uses the same hosted admin token as the other hosted channels. The hotel still enables which Daily offers that channel sells with a channel set.

```
PUT    /api/host/admin/website/{hotelId}
GET    /api/host/admin/website/{hotelId}
DELETE /api/host/admin/website/{hotelId}
```

The website target can list `enabledOfferIds` and `enabledTariffIds`. When those lists have rows, the widget quotes only those offers and tariffs. An empty list leaves the website channel set in charge.
