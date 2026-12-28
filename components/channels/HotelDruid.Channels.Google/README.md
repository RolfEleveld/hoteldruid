# HotelDruid.Channels.Google

Google Hotels ARI connector. Availability, rates, inventory, the hotel list, and the landing-page feed live here.

Adding the `google` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

## Usage hierarchy

The hotel desk maps the Google hotel and property. The hosted agent pushes ARI, serves the hotel list and landing-page feed, and uses the booking widget for `/book`. Incoming stays use the shared booking path.

## Component set

A live Google Hotels hotel uses this set. The recipe adds every missing piece and leaves a piece that is already present as it is.

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent and hosted bridge on the hotel computer |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted pass-through. The hotel connects outbound |
| `ota-xml` | `components/channels/HotelDruid.Channels.OtaXml` | Shared OTA XML helpers |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `google` | this project | Google Hotels ARI push, hotel list, landing-page feed |
| Desk mapping | Channels | Google hotel id, partner or account, property, landing page, room-type map, offer map, enabled, dry run |
| Desk delivery report | Channels | Latest Google Hotels push from the hosted agent |
| Hotel list | Hosted agent | Property XML for Hotel Center, built from the stored mapping |
| Landing-page feed | Hosted agent | Points of sale XML that lands on `/book` with the same dates and price |
| Preview | Hosted agent | ARI messages, hotel list, and landing-page feed, built and validated, not posted |
| Booking widget | Hosted agent | `/book` quote and stay request. Nightly amounts match the ARI rates |
| Reservation handoff | Hosted agent and hotel | A stay booked from the Google landing page uses the shared booking path |

These software pieces are in place. Adding the recipe, turning on **Allow channel management** and **Assure secure path and storage**, and setting the hosted-agent secure-path flag prepares the hotel for a later live request.

## Pass-through

The hosted agent is the pass-through.

1. HotelDruid connects outbound to the hosted agent.
2. The hosted agent connects outbound to Google Hotel Center.
3. Google never connects to the hotel. The hotel needs no inbound channel port.

Google authenticates ARI uploads by IP allowlisting. Give Hotel Center the public addresses of the hosted agent. There is no machine-account password on the hotel files.

```
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_ADMIN_TOKEN=...
```

The desk stores the Google hotel, partner or account, property, landing page, room types, and offers. The hotel sends that mapping out on the hosted connection.

## Certification

Hotel Center certification is a request to Google. HotelDruid cannot grant it. A live hotel that wants production Google Hotels traffic needs that partner onboarding. Google currently onboards connectivity partners rather than a single property acting alone. The certification can be obtained later, including as a paid service by the hosting service, when a live hotel asks for it.

Certification is not current product work. Current work is to keep this component set complete, including dry-run and preview, so a later live request can use the same connector without building it at that moment.

The hosting service validates a certification run with the pieces already on the hosted agent:

1. Map the Google hotel, partner or account, property, landing page, room types, and offers on Channels.
2. Confirm the cached availability and rate snapshots cover at least 365 nights.
3. `GET /api/host/admin/google/{hotelId}/preview` returns the ARI messages, the hotel list, and the landing-page feed. Nothing is posted.
4. `GET /api/host/admin/google/{hotelId}/listings` returns the hotel-list XML.
5. `GET /api/host/google/landing-pages/{hotelId}` returns the landing-page feed.
6. Dry-run builds and validates the XML and does not post it. Use that for preparation and for the later certification run.
7. Open `/book` with the landing-page dates, room, offer, and language. The quote must match the ARI nightly amount.

Live posts need the partner account, IP allowlisting of the hosted agent, mapped room types and rate plans, a horizon of at least 365 nights, HTTPS on the hosted agent, and the secure-path switches. Point `baseUrl` at a staging or mock host for the same checks.

## Later live-hotel request

When a live hotel asks for Google Hotels:

1. Confirm this component set is added.
2. Map the Google hotel, property, landing page, room types, and offers on Channels.
3. Give Hotel Center the hosted-agent public addresses, the hotel list, and the landing-page feed.
4. Run preview and dry-run, then request Hotel Center certification as a hosting-service job.
5. Turn dry-run off only after Google accepts the certified connection.
