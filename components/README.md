# Components

HotelDruid keeps the hotel in `src/` as individual files. There is no database. Optional work lives here.

| Folder | What it holds |
| --- | --- |
| [channels](channels/README.md) | Channel components. A channel recipe adds the channel pieces it needs. |
| [extensions](extensions/README.md) | Extensions that channels can depend on, including secure storage and TLS. |

A plain hotel runs with none of these added. The catalog is this README.

## Usage hierarchy

```
plain hotel (src/)
  optional PAT add-on (src/HotelDruid.Pat)
  optional channel components (components/channels)
    channels
      local-agent
      hosted-connectivity
        Host.Core
        ota-xml
        booking-com, google, expedia, airbnb
        website widget
        custom-api sample
    extensions
      secure-storage
        tls
```

A recipe adds every missing piece and leaves a piece that is already present as it is. Public channels need the channel set and both extensions. The hotel still enables which Daily offers each channel sells with a channel set.

## Component catalog and recipes

HotelDruid 4.10.12 splits optional work into two folders. Channel components live in [components/channels](channels/README.md). Extensions live in [components/extensions](extensions/README.md). A channel can depend on an extension. A plain on-site hotel runs with none of them added. Adding a channel adds the channel components and the extensions that channel needs. A piece that is already present is left as it is.

The catalog is `GET /api/channels/components`. An administrator adds one piece with `POST /api/channels/components/{id}`, or adds a channel recipe with `POST /api/channels/recipes/{recipe}`. Setup and Channels show the same list.

### Plain hotel

A desk with no added components keeps the current hotel: rooms, stays, guests, ledger, export, and the rest of the desk. Channel writes stay refused while **Allow channel management** is off.

### Channel components

| Component | Project | Role |
| --- | --- | --- |
| `channels` | [components/channels/HotelDruid.Channels](channels/HotelDruid.Channels/README.md) | Room types, offers, sets, availability, shared booking path |
| `local-agent` | [components/channels/HotelDruid.Channels.Agent](channels/HotelDruid.Channels.Agent/README.md) | Local agent on the hotel computer |
| `hosted-connectivity` | [components/channels/HotelDruid.Channels.Host](channels/HotelDruid.Channels.Host/README.md) | External container. The hotel connects outbound |
| `ota-xml` | [components/channels/HotelDruid.Channels.OtaXml](channels/HotelDruid.Channels.OtaXml/README.md) | Shared OTA 2003/05 helpers |
| `booking-com` | [components/channels/HotelDruid.Channels.BookingCom](channels/HotelDruid.Channels.BookingCom/README.md) | Booking.com Connectivity connector. Certification is a later live-hotel request |
| `google` | [components/channels/HotelDruid.Channels.Google](channels/HotelDruid.Channels.Google/README.md) | Google Hotels ARI connector. Certification is a later live-hotel request |
| `expedia` | [components/channels/HotelDruid.Channels.Expedia](channels/HotelDruid.Channels.Expedia/README.md) | Expedia connector. Certification is a later live-hotel request |
| `airbnb` | [components/channels/HotelDruid.Channels.Airbnb](channels/HotelDruid.Channels.Airbnb/README.md) | Airbnb connector. Certification is a later live-hotel request |
| `website` | [components/channels/HotelDruid.Channels.Website](channels/HotelDruid.Channels.Website/README.md) | Hotel website booking widget. Ticks like the local agent and posts to the hosted agent |
| `custom-api` | [components/channels/HotelDruid.Channels.Host](channels/HotelDruid.Channels.Host/README.md) | Sample custom API connector |

### Extensions

| Extension | Project | Depends on |
| --- | --- | --- |
| `secure-storage` | [components/extensions/HotelDruid.Extensions.SecureStorage](extensions/HotelDruid.Extensions.SecureStorage/README.md) | none |
| `tls` | [components/extensions/HotelDruid.Extensions.Tls](extensions/HotelDruid.Extensions.Tls/README.md) | `secure-storage` |

TLS depends on secure storage. Booking.com needs the channel set and both of those extensions.

### Channel recipes

| Recipe | Added when missing |
| --- | --- |
| `stand-in` | channels, local-agent |
| `booking.com` | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls, booking-com |
| `google` | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls, google |
| `expedia` | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls, expedia |
| `airbnb` | channels, local-agent, hosted-connectivity, secure-storage, tls, airbnb |
| `website` | channels, local-agent, hosted-connectivity, secure-storage, tls, website |
| `custom` | channels, local-agent, hosted-connectivity, custom-api |

Expedia, Airbnb, and the hotel website use the same hosted admin token and `/api/host/admin/{name}/{hotelId}` routes. A custom API copies the sample connector. The hotel still enables which Daily offers and rate plans each channel sells with a channel set on Channels.

Adding a recipe turns on channel management and creates the channel record when it is missing. It does not turn on **Assure secure path and storage**. Live Booking.com, Google, Expedia, Airbnb, and the hotel website still need that switch, and the hosted agent still needs `HOTELDRUID_HOST_SECURE_PATH=true`.

### TLS

The TLS extension can validate the local TLS setup: the localhost HTTPS listener and TLS 1.3. Browser certificate trust is visible to people and stays the hotel's responsibility. A reverse proxy may terminate TLS when `HOTELDRUID_TRUST_PROXY=true`.

### Same route and security

Every hosted connector uses the hosted admin token. The hotel still connects outbound. Incoming reservations still use the shared booking path. Payment-detail exchange stays off.

Channel behaviour is described in the [channel components](channels/README.md) and each component's README.
