# Components

HotelDruid 4.10.12 splits optional work into two folders. Channel components live in [components/channels](../components/channels/README.md). Extensions live in [components/extensions](../components/extensions/README.md). A channel can depend on an extension. A plain on-site hotel runs with none of them added. Adding a channel adds the channel components and the extensions that channel needs. A piece that is already present is left as it is.

The catalog is `GET /api/channels/components`. An administrator adds one piece with `POST /api/channels/components/{id}`, or adds a channel recipe with `POST /api/channels/recipes/{recipe}`. Setup and Channels show the same list.

## Plain hotel

A desk with no added components keeps the current hotel: rooms, stays, guests, ledger, export, and the rest of the desk. Channel writes stay refused while **Allow channel management** is off.

## Usage hierarchy

```
plain hotel
  PAT add-on
  channels
    local-agent
    hosted-connectivity
      Host.Core
      ota-xml
      booking-com / google / expedia / airbnb
      website widget
      custom-api sample
    secure-storage
      tls
```

A recipe walks this list and adds every missing piece. The website widget ticks like the local agent and posts to the hosted agent. It does not follow the Booking.com connector set.

## Channel components

| Component | Project | Role |
| --- | --- | --- |
| `channels` | [components/channels/HotelDruid.Channels](../components/channels/HotelDruid.Channels/README.md) | Room types, offers, sets, availability, shared booking path |
| `local-agent` | [components/channels/HotelDruid.Channels.Agent](../components/channels/HotelDruid.Channels.Agent/README.md) | Local agent on the hotel computer |
| `hosted-connectivity` | [components/channels/HotelDruid.Channels.Host](../components/channels/HotelDruid.Channels.Host/README.md) | External container. The hotel connects outbound |
| `ota-xml` | [components/channels/HotelDruid.Channels.OtaXml](../components/channels/HotelDruid.Channels.OtaXml/README.md) | Shared OTA 2003/05 helpers |
| `booking-com` | [components/channels/HotelDruid.Channels.BookingCom](../components/channels/HotelDruid.Channels.BookingCom/README.md) | Booking.com Connectivity connector. Certification is a later live-hotel request |
| `google` | [components/channels/HotelDruid.Channels.Google](../components/channels/HotelDruid.Channels.Google/README.md) | Google Hotels ARI connector. Certification is a later live-hotel request |
| `expedia` | [components/channels/HotelDruid.Channels.Expedia](../components/channels/HotelDruid.Channels.Expedia/README.md) | Expedia connector. Certification is a later live-hotel request |
| `airbnb` | [components/channels/HotelDruid.Channels.Airbnb](../components/channels/HotelDruid.Channels.Airbnb/README.md) | Airbnb connector. Certification is a later live-hotel request |
| `website` | [components/channels/HotelDruid.Channels.Website](../components/channels/HotelDruid.Channels.Website/README.md) | Hotel website booking widget. Ticks like the local agent and posts to the hosted agent |
| `custom-api` | [components/channels/HotelDruid.Channels.Host](../components/channels/HotelDruid.Channels.Host/README.md) | Sample custom API connector |

## Extensions

| Extension | Project | Depends on |
| --- | --- | --- |
| `secure-storage` | [components/extensions/HotelDruid.Extensions.SecureStorage](../components/extensions/HotelDruid.Extensions.SecureStorage/README.md) | none |
| `tls` | [components/extensions/HotelDruid.Extensions.Tls](../components/extensions/HotelDruid.Extensions.Tls/README.md) | `secure-storage` |

TLS depends on secure storage. Booking.com needs the channel set and both of those extensions.

## Channel recipes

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

## TLS

The TLS extension can validate the local TLS setup: the localhost HTTPS listener and TLS 1.3. Browser certificate trust is visible to people and stays the hotel's responsibility. A reverse proxy may terminate TLS when `HOTELDRUID_TRUST_PROXY=true`.

## Same route and security

Every hosted connector uses the hosted admin token. The hotel still connects outbound. Incoming reservations still use the shared booking path. Payment-detail exchange stays off.

The channel notes are [channels.md](channels.md).
