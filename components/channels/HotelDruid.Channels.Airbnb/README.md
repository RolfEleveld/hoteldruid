# HotelDruid.Channels.Airbnb

Airbnb connector. Calendar push, reservation poll, modify, and cancel live here.

Adding the `airbnb` recipe adds this component and the shared components it needs. See [components/README.md](../../README.md) and [HotelDruid.Channels/README.md](../HotelDruid.Channels/README.md).

## Usage hierarchy

The hotel desk maps the Airbnb listing. The hosted agent pushes the calendar and polls reservations. Incoming stays use the shared booking path.

## Component set

A live Airbnb hotel uses this set. The recipe adds every missing piece and leaves a piece that is already present as it is.

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent and hosted bridge on the hotel computer |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted pass-through. The hotel connects outbound |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `airbnb` | this project | Airbnb calendar push, reservation poll, and acknowledgement |
| Desk mapping | Channels | Airbnb listing id, room-type map, offer map, enabled, dry run |
| Desk delivery report | Channels | Latest push and reservation poll from the hosted agent |
| Partner credentials | Hosted agent | Client id and access token used when the hosted agent calls Airbnb |
| Reservation handoff | Hosted agent and hotel | New, modified, and cancelled stays use the shared booking path |

Only offers the hotel enabled on the Airbnb channel set are published. A rate-plan map with rows keeps only those mapped offers.

These software pieces are in place. Adding the recipe, turning on **Allow channel management** and **Assure secure path and storage**, and setting the hosted-agent secure-path flag prepares the hotel for a later live request.

## Pass-through

The hosted agent is the pass-through.

1. HotelDruid connects outbound to the hosted agent.
2. The hosted agent connects outbound to Airbnb.
3. Airbnb never connects to the hotel. The hotel needs no inbound channel port.

The client id and access token are the Airbnb Connectivity credentials. They are not a login on the hotel computer. The hosted agent uses them when it pushes the calendar, polls reservations, and acknowledges a reservation. The token stays on the hosted agent:

```
HOTELDRUID_HOST_AIRBNB_CLIENT_ID=...
HOTELDRUID_HOST_AIRBNB_TOKEN=...
HOTELDRUID_HOST_AIRBNB_POLL_SECONDS=60
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_ADMIN_TOKEN=...
```

The desk may store an optional client-id override. The token stays off the hotel files.

## Certification

Airbnb certification is a request to Airbnb. HotelDruid cannot grant it. A live hotel that wants production Airbnb traffic needs that Connectivity Partner certification. Airbnb currently onboards connectivity partners rather than a single property acting alone. The certification can be obtained later, including as a paid service by the hosting service, when a live hotel asks for it.

Certification is not current product work. Current work is to keep this component set complete, including dry-run and preview, so a later live request can use the same connector without building it at that moment.

The hosting service validates a certification run with the pieces already on the hosted agent:

1. Map the Airbnb listing, room types, and offers on Channels.
2. Confirm the cached availability and rate snapshots cover at least 365 nights.
3. `GET /api/host/admin/airbnb/{hotelId}/preview` returns the calendar JSON. Nothing is posted.
4. Dry-run builds the calendar and does not post it. Use that for preparation and for the later certification run.
5. Dry-run poll records the poll time and does not call Airbnb.

Live posts need the partner agreement, the client id and access token, mapped room types and rate plans, a horizon of at least 365 nights, HTTPS on the hosted agent, and the secure-path switches. Point `baseUrl` at a staging or mock host for the same checks.

## Later live-hotel request

When a live hotel asks for Airbnb:

1. Confirm this component set is added.
2. Map the Airbnb listing, room types, and offers on Channels.
3. Put the client id and access token on the hosted agent.
4. Run preview and dry-run, then request Airbnb certification as a hosting-service job.
5. Turn dry-run off only after Airbnb accepts the certified connection.

## Airbnb reference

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

Airbnb certification is a later request to Airbnb, made when a live hotel asks for production traffic. The software component set is already in place, including preview and dry-run. The hosting service can run that validation as a later live-hotel job. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Do not commit access tokens. The certification notes are in components/channels/HotelDruid.Channels.Airbnb/README.md.
