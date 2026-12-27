# Channel components

These projects add channels. Shared channel management, the local agent, the hosted container, OTA XML, Booking.com, Google Hotels, Expedia, Airbnb, the hotel website widget, and the custom sample live here.

A channel can depend on extensions in [../extensions](../extensions/README.md). Public channels need the channel set and the secure-storage and TLS extensions. The hotel enables which rate plans a channel sells with a channel set.

See [docs/components.md](../../docs/components.md).

## Usage hierarchy

| Component | Project | Depends on | Used by |
| --- | --- | --- | --- |
| `channels` | [HotelDruid.Channels](HotelDruid.Channels/README.md) | hotel API | every channel recipe |
| `local-agent` | [HotelDruid.Channels.Agent](HotelDruid.Channels.Agent/README.md) | `channels` | every channel recipe |
| `hosted-connectivity` | [HotelDruid.Channels.Host](HotelDruid.Channels.Host/README.md) | `channels`, Host.Core | Booking.com, Google, Expedia, Airbnb, website, custom API |
| Host.Core | [HotelDruid.Channels.Host.Core](HotelDruid.Channels.Host.Core/README.md) | `channels` | hosted agent and hosted connectors |
| `ota-xml` | [HotelDruid.Channels.OtaXml](HotelDruid.Channels.OtaXml/README.md) | `hosted-connectivity` | Booking.com, Google, Expedia |
| `booking-com` | [HotelDruid.Channels.BookingCom](HotelDruid.Channels.BookingCom/README.md) | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls | `booking.com` recipe |
| `google` | [HotelDruid.Channels.Google](HotelDruid.Channels.Google/README.md) | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls | `google` recipe |
| `expedia` | [HotelDruid.Channels.Expedia](HotelDruid.Channels.Expedia/README.md) | channels, local-agent, hosted-connectivity, ota-xml, secure-storage, tls | `expedia` recipe |
| `airbnb` | [HotelDruid.Channels.Airbnb](HotelDruid.Channels.Airbnb/README.md) | channels, local-agent, hosted-connectivity, secure-storage, tls | `airbnb` recipe |
| `website` | [HotelDruid.Channels.Website](HotelDruid.Channels.Website/README.md) | channels, local-agent, hosted-connectivity, secure-storage, tls | `website` recipe |
| `custom-api` | [HotelDruid.Channels.Host](HotelDruid.Channels.Host/README.md) | channels, local-agent, hosted-connectivity | `custom` recipe |

The website widget does not follow the Booking.com connector set. It ticks like the local agent and posts quotes and stays to the hosted agent. Partner certification stays a later live-hotel request.
