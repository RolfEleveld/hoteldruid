# HotelDruid.Channels.Host

Hosted connectivity container. The hotel connects outbound over HTTPS WebSockets. This process loads the Booking.com, Google, Expedia, Airbnb, hotel website, and custom sample connectors. The website widget can also run as its own process and post to this agent.

The hotel needs no inbound channel port. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

The TLS extension can validate the local TLS setup in front of this container. Browser certificate trust stays the hotel's responsibility.

## Usage hierarchy

| Piece | Role |
| --- | --- |
| `channels` | Hotel bridge protocol and shared booking handoff |
| Host.Core | File store, options, quotes, and sample-connector shape |
| This hosted agent | Tokens, WebSocket, widget routes, and connector host |
| Booking.com, Google, Expedia, Airbnb | Partner push, poll, preview, and acknowledgement |
| Website | Hosted `/widget` and `/book`. The website process can also post here |
| `custom-api` | Sample connector on `/api/host/admin/custom/{hotelId}` |

Admin routes need `HOTELDRUID_HOST_ADMIN_TOKEN`. Live public channels need `HOTELDRUID_HOST_SECURE_PATH=true`. Partner passwords and tokens stay on this agent.

The custom API sample copies the same hosted route and admin token. It stays a sample until a hotel needs its own connector.
