# HotelDruid.Channels.BookingCom

Booking.com Connectivity connector. Availability, rates, reservation poll, modify, cancel, and no-show reporting live here.

Adding the `booking.com` recipe adds this component and the shared components it needs. See [components/README.md](../../README.md) and [HotelDruid.Channels/README.md](../HotelDruid.Channels/README.md).

## Usage hierarchy

The hotel desk maps the Booking.com hotel. The local agent or website-style tick publishes availability. The hosted agent pushes ARI and polls reservations. Incoming stays use the shared booking path.

## Component set

A live Booking.com hotel uses this set. The recipe adds every missing piece and leaves a piece that is already present as it is.

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent and hosted bridge on the hotel computer |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted pass-through. The hotel connects outbound |
| `ota-xml` | `components/channels/HotelDruid.Channels.OtaXml` | Shared OTA XML helpers |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `booking-com` | this project | Booking.com ARI push, reservation poll, acknowledgement, no-show report |
| Desk mapping | Channels | Booking.com hotel id, room-type map, offer map, enabled, dry run |
| Desk delivery report | Channels | Latest push, poll, and no-show report from the hosted agent |
| Machine-account credentials | Hosted agent | Username and password used when the hosted agent calls Booking.com |
| Reservation handoff | Hosted agent and hotel | New, modified, and cancelled stays use the shared booking path |

Payment-detail exchange stays locked off. The connector is prepared for those fields and does not store or send card data.

These software pieces are in place. Adding the recipe, turning on **Allow channel management** and **Assure secure path and storage**, and setting the hosted-agent secure-path flag prepares the hotel for a later live request.

## Pass-through

The hosted agent is the pass-through.

1. HotelDruid connects outbound to the hosted agent.
2. The hosted agent connects outbound to Booking.com.
3. Booking.com never connects to the hotel. The hotel needs no inbound channel port.

The machine account is the Booking.com Connectivity credential. It is not a login on the hotel computer. The hosted agent uses that username and password when it pushes availability, polls reservations, acknowledges a reservation, and reports a no-show. The password stays on the hosted agent:

```
HOTELDRUID_HOST_BOOKING_USERNAME=...
HOTELDRUID_HOST_BOOKING_PASSWORD=...
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_ADMIN_TOKEN=...
```

The desk may store an optional username override. The password stays off the hotel files.

## Certification

Booking.com certification is a request to Booking.com. HotelDruid cannot grant it. A live hotel that wants production Booking.com traffic needs that Connectivity Partner certification. Booking.com currently onboards channel managers and PMS partners rather than a single property. The certification can be obtained later, including as a paid service, when a live hotel asks for it.

Certification is not current product work. Current work is to keep this component set complete, including dry-run, so a later live request can use the same connector without building it at that moment.

Dry-run builds and validates the XML and does not post it. Use that for preparation and for the later certification run. Live posts need the partner agreement, the machine account, mapped room types and rate plans, a horizon of at least 365 nights, HTTPS on the hosted agent, and the secure-path switches.

## Later live-hotel request

When a live hotel asks for Booking.com:

1. Confirm this component set is added.
2. Map the Booking.com hotel, room types, and offers on Channels.
3. Put the machine-account credentials on the hosted agent.
4. Run dry-run, then request Booking.com certification.
5. Turn dry-run off only after Booking.com accepts the certified connection.

## Booking.com Connectivity reference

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

Booking.com Connectivity Partner requirements still apply. Access needs a Connectivity Partner agreement, a machine account, mapped room types and rate plans, and at least a 12-month availability horizon. Booking.com currently onboards channel managers and PMS partners rather than a single property. Certification is a later request to Booking.com, made when a live hotel asks for production traffic. The software component set is already in place, including dry-run. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Do not commit machine-account passwords. The certification notes are in components/channels/HotelDruid.Channels.BookingCom/README.md.
