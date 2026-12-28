# HotelDruid.Channels.Expedia

Expedia connector. Availability, rates, reservation poll, modify, and cancel live here.

Adding the `expedia` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

## Usage hierarchy

The hotel desk maps the Expedia property. The hosted agent pushes ARI and polls reservations. Incoming stays use the shared booking path.

## Component set

A live Expedia hotel uses this set. The recipe adds every missing piece and leaves a piece that is already present as it is.

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent and hosted bridge on the hotel computer |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted pass-through. The hotel connects outbound |
| `ota-xml` | `components/channels/HotelDruid.Channels.OtaXml` | Shared OTA XML helpers |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `expedia` | this project | Expedia ARI push, reservation poll, and acknowledgement |
| Desk mapping | Channels | Expedia property id, room-type map, offer map, enabled, dry run |
| Desk delivery report | Channels | Latest push and reservation poll from the hosted agent |
| Partner credentials | Hosted agent | Username and password used when the hosted agent calls Expedia |
| Reservation handoff | Hosted agent and hotel | New, modified, and cancelled stays use the shared booking path |

Only offers the hotel enabled on the Expedia channel set are published. A rate-plan map with rows keeps only those mapped offers.

These software pieces are in place. Adding the recipe, turning on **Allow channel management** and **Assure secure path and storage**, and setting the hosted-agent secure-path flag prepares the hotel for a later live request.

## Pass-through

The hosted agent is the pass-through.

1. HotelDruid connects outbound to the hosted agent.
2. The hosted agent connects outbound to Expedia.
3. Expedia never connects to the hotel. The hotel needs no inbound channel port.

The partner account is the Expedia Connectivity credential. It is not a login on the hotel computer. The hosted agent uses that username and password when it pushes availability, polls reservations, and acknowledges a reservation. The password stays on the hosted agent:

```
HOTELDRUID_HOST_EXPEDIA_USERNAME=...
HOTELDRUID_HOST_EXPEDIA_PASSWORD=...
HOTELDRUID_HOST_EXPEDIA_POLL_SECONDS=60
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_ADMIN_TOKEN=...
```

The desk may store an optional username override. The password stays off the hotel files.

## Certification

Expedia certification is a request to Expedia. HotelDruid cannot grant it. A live hotel that wants production Expedia traffic needs that Connectivity Partner certification. Expedia currently onboards connectivity partners rather than a single property acting alone. The certification can be obtained later, including as a paid service by the hosting service, when a live hotel asks for it.

Certification is not current product work. Current work is to keep this component set complete, including dry-run and preview, so a later live request can use the same connector without building it at that moment.

The hosting service validates a certification run with the pieces already on the hosted agent:

1. Map the Expedia property, room types, and offers on Channels.
2. Confirm the cached availability and rate snapshots cover at least 365 nights.
3. `GET /api/host/admin/expedia/{hotelId}/preview` returns the ARI messages. Nothing is posted.
4. Dry-run builds and validates the XML and does not post it. Use that for preparation and for the later certification run.
5. Dry-run poll records the poll time and does not call Expedia.

Live posts need the partner agreement, the partner credentials, mapped room types and rate plans, a horizon of at least 365 nights, HTTPS on the hosted agent, and the secure-path switches. Point `baseUrl` at a staging or mock host for the same checks.

## Later live-hotel request

When a live hotel asks for Expedia:

1. Confirm this component set is added.
2. Map the Expedia property, room types, and offers on Channels.
3. Put the partner credentials on the hosted agent.
4. Run preview and dry-run, then request Expedia certification as a hosting-service job.
5. Turn dry-run off only after Expedia accepts the certified connection.
