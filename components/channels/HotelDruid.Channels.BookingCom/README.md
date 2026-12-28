# HotelDruid.Channels.BookingCom

Booking.com Connectivity connector. Availability, rates, reservation poll, modify, cancel, and no-show reporting live here.

Adding the `booking.com` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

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
