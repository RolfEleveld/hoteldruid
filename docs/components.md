# Components

HotelDruid 4.11.0 splits channel work into components. A plain on-site hotel runs with none of them added. Adding a channel adds the components that channel needs. A component that is already present is left as it is.

The catalog is `GET /api/channels/components`. An administrator adds one component with `POST /api/channels/components/{id}`, or adds a channel recipe with `POST /api/channels/recipes/{recipe}`. Setup and Channels show the same list.

## Plain hotel

A desk with no added components keeps the current hotel: rooms, stays, guests, ledger, export, and the rest of the desk. Channel writes stay refused while **Allow channel management** is off.

## Shared components

| Component | Project | Role |
| --- | --- | --- |
| `channels` | [src/HotelDruid.Channels](../src/HotelDruid.Channels/README.md) | Room types, offers, sets, availability, shared booking path |
| `local-agent` | [src/HotelDruid.Channels.Agent](../src/HotelDruid.Channels.Agent/README.md) | Local agent on the hotel computer |
| `hosted-connectivity` | [src/HotelDruid.Channels.Host](../src/HotelDruid.Channels.Host/README.md) | External container. The hotel connects outbound |
| `ota-xml` | [src/HotelDruid.Channels.OtaXml](../src/HotelDruid.Channels.OtaXml/README.md) | Shared OTA 2003/05 helpers |
| `secure-path` | `src/HotelDruid.Api/Services/SecurePath` | Storage key and encrypted files. The Setup switch stays the operator control |
| `tls` | deploy | Public path encryption. **Not tested** in this build. The hotel sets up TLS and runs its own integration tests |
| `pat` | [src/HotelDruid.Pat](../src/HotelDruid.Pat) | Optional token sign-in for the agent |

The hosted container also uses [src/HotelDruid.Channels.Host.Core](../src/HotelDruid.Channels.Host.Core/README.md) for the file store, options, and hotel id rule.

## Channel recipes

| Recipe | Components added when missing |
| --- | --- |
| `stand-in` | channels, local-agent |
| `booking.com` | channels, local-agent, hosted-connectivity, ota-xml, secure-path, booking-com |
| `google` | channels, local-agent, hosted-connectivity, ota-xml, secure-path, google |
| `expedia` | channels, local-agent, hosted-connectivity, ota-xml, secure-path, expedia |
| `airbnb` | channels, local-agent, hosted-connectivity, secure-path, airbnb |
| `custom` | channels, local-agent, hosted-connectivity, custom-api |

Booking.com lives in [src/HotelDruid.Channels.BookingCom](../src/HotelDruid.Channels.BookingCom/README.md). Google Hotels lives in [src/HotelDruid.Channels.Google](../src/HotelDruid.Channels.Google/README.md). Expedia and Airbnb are sample connectors in [src/HotelDruid.Channels.Expedia](../src/HotelDruid.Channels.Expedia/README.md) and [src/HotelDruid.Channels.Airbnb](../src/HotelDruid.Channels.Airbnb/README.md). They use the same hosted admin token and the same `/api/host/admin/{name}/{hotelId}` routes. Live Expedia and Airbnb traffic is not implemented. A custom API copies that sample.

Adding a recipe turns on channel management and creates the channel record when it is missing. It does not turn on **Assure secure path and storage**. Live Booking.com and Google still need that switch, and the hosted agent still needs `HOTELDRUID_HOST_SECURE_PATH=true`.

## TLS

TLS 1.3 on the public desk and on the hosted agent is **not tested** in CI. The hotel is responsible for setting up TLS and for running its own integration tests. A reverse proxy may terminate TLS when `HOTELDRUID_TRUST_PROXY=true`.

## Same route and security

Every hosted connector uses the hosted admin token. The hotel still connects outbound. Incoming reservations still use the shared booking path. Payment-detail exchange stays off.

The channel notes are [channels.md](channels.md).
