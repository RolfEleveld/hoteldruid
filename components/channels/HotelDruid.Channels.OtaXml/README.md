# HotelDruid.Channels.OtaXml

Shared OTA 2003/05 helpers: namespace, escape, stamp, money, and payload hash. Booking.com, Google, and Expedia use this component. A custom connector can use the same helpers.

See [docs/components.md](../../../docs/components.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| `hosted-connectivity` | Hosted agent that loads the OTA connectors |
| This library | Shared XML helpers |
| Booking.com, Google, Expedia | Build and read OTA messages with these helpers |
| Airbnb, website | Do not use this library |
