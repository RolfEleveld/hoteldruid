# HotelDruid.Channels

Generic channel management. Room types, offers, sets, availability, the shared booking path, the component catalog, and the hosted bridge protocol live here.

A plain hotel loads this library and leaves channel management off until an administrator adds a component or turns the Setup switch on.

The catalog and recipes are [docs/components.md](../../../docs/components.md). Channel behaviour is [docs/channels.md](../../../docs/channels.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| This library | Loaded by the hotel API. Holds room types, Daily offers, channel sets, availability, and the shared booking path |
| `local-agent` | Calls this library's hotel routes on loopback |
| Hosted bridge | Publishes availability, rates, and mapping to the hosted agent |
| Channel recipes | Add this component first, then the connector pieces |

Every later channel component depends on this library. Incoming reservations use the shared booking path.
