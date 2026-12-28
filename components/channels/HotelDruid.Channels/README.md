# HotelDruid.Channels

Generic channel management. Room types, offers, sets, availability, the shared booking path, the component catalog, and the hosted bridge protocol live here.

A plain hotel loads this library and leaves channel management off until an administrator adds a component or turns the Setup switch on.

The catalog and recipes are [components/README.md](../../README.md). Channel behaviour is described below.

## Usage hierarchy

| Piece | Role |
| --- | --- |
| This library | Loaded by the hotel API. Holds room types, Daily offers, channel sets, availability, and the shared booking path |
| `local-agent` | Calls this library's hotel routes on loopback |
| Hosted bridge | Publishes availability, rates, and mapping to the hosted agent |
| Channel recipes | Add this component first, then the connector pieces |

Every later channel component depends on this library. Incoming reservations use the shared booking path.

## Channel management reference

Channel management is an add-on beside the hotel API, in the same way as personal access tokens. The library is `components/channels/HotelDruid.Channels`. The local agent is `components/channels/HotelDruid.Channels.Agent`. The hosted agent is `components/channels/HotelDruid.Channels.Host`. Booking.com is `components/channels/HotelDruid.Channels.BookingCom`. Google Hotels is `components/channels/HotelDruid.Channels.Google`. Expedia is `components/channels/HotelDruid.Channels.Expedia`. Airbnb is `components/channels/HotelDruid.Channels.Airbnb`. The hotel website widget is `components/channels/HotelDruid.Channels.Website`. Host.Core is `components/channels/HotelDruid.Channels.Host.Core`. Shared OTA XML is `components/channels/HotelDruid.Channels.OtaXml`. Secure storage and TLS are extensions in `components/extensions`. The API loads the library. Channel records stay in the hotel data folder as one JSON file each. There is no database.

A plain hotel runs with no channel components added. Adding a channel adds the components it needs. The catalog is [components/README.md](../../README.md). The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility.

The feature is off until an administrator turns on **Allow channel management** on Setup. While it is off, channel writes are refused and the agent tick does nothing.

**Assure secure path and storage** is a separate Setup switch. On, the hotel requires TLS 1.3, keeps a storage key outside the data folder, encrypts hotel files, and encrypts export packages. The TLS extension can validate the local TLS setup. Browser certificate trust stays the hotel's responsibility. `GET /api/system/secure-path` reports TLS, disk encryption, folder encryption, and the storage key. The hosted agent uses the same rule when `HOTELDRUID_HOST_SECURE_PATH=true`. Booking.com depends on both switches. The hotel still completes its own Booking.com onboarding: property account, Connectivity agreement, and room and rate mapping. A hotel that is already deployed moves onto this path with the export and import steps in [Export and restore](../../../docs/export-and-restore.md).

PAT is a requirement when the agent signs in with a token. The PAT feature stays a separate switch.

### Channel features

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

### Storage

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

### Desk

Setup has the allowed-feature switch. **Channels** shows the agent sign-in, the last tick, the stand-in channel, incoming reservations, room types, rate plans per room, offers, channel sets, Booking.com mapping, Booking.com delivery state, and availability. An administrator can queue a stand-in request and run a tick from that page when the browser is on the hotel computer.

Home shows a **Channel bookings** widget while channel management is on. Each activated channel lists its last bookings, three by default. The widget menu sets how many bookings to show. Inactive channels stay off the widget. The same widget shows the Incoming waiting-list count and opens Received, where those stays are confirmed or declined. When channel management is off, the widget is hidden.

### Room types and offers

A room type is a named group of rooms. A room belongs to one type. The type can set a maximum guest count. Room files themselves stay unchanged.

Each room keeps the tariffs assigned to it. `GET /api/channels/rate-plans` lists those rate plans per room.

An offer names a room type and one Daily tariff. The tariff must be active and assigned to every room of the type. A Weekly or Monthly tariff is refused. An offer that is in a channel set cannot be deleted.

### Channel sets and availability

A channel set is one JSON file. It names a channel and the Daily offers that channel sells. An optional allotment caps how many rooms the set publishes on a night. Closed stops the sale: published availability is zero.

Availability is derived. A room is free on a night when no occupying stay holds it and the room is not blocked or in maintenance. Departure morning is free for the next arrival. An incoming reservation that holds a room reduces the count.

### Incoming reservations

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

MCP can read the same records. `list_channels` returns each channel, whether it is active, the approval rule, and the Daily offers in its sets. `read_channel` adds room types and the last availability snapshot. `list_channel_bookings` lists stays from a channel. When **Allow channel management** is off, those tools say so. `list_inbox`, `confirm_inbox_booking`, `decline_inbox_booking`, `find_booking_by_confirmation`, and `process_channel_inbox` work on Received and the booking path. See [MCP](../../../docs/mcp.md).

`GET /api/channels/availability` needs `from` and `to` (`yyyy-MM-dd`, `to` after `from`). `channelId` is optional. An agent tick writes `collections/channel_availability/<channelId>.json`. The hotel default horizon stays 90 nights and is `AvailabilityHorizonDays` on the agent settings, up to 730 nights. A snapshot is rewritten only when its hash changes.

Known OTA channels use their own horizon. A `booking.com` or `google` channel publishes 370 nights and never less than 365. That rule does not change the stand-in or hotel default.

### Channel API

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
