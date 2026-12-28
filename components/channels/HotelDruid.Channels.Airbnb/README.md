# HotelDruid.Channels.Airbnb

Airbnb connector. Calendar push, reservation poll, modify, and cancel live here.

Adding the `airbnb` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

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
