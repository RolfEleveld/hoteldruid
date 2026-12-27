# HotelDruid.Channels.Host.Core

Shared hosted-agent store, options, hotel id rule, quote builder, and sample-connector file shape. Booking.com, Google, Expedia, Airbnb, the hotel website, and a custom API all use this component.

See [docs/components.md](../../../docs/components.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| `channels` | Shared channel records and host protocol |
| This library | Hosted file store, options, hotel id, quotes, sample connector contract |
| Hosted agent | Loads this library and the connectors |
| Website widget | Uses the quote and request shapes when it posts to the hosted agent |
