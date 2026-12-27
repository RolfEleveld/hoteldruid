# HotelDruid.Channels.Host

Hosted connectivity container. The hotel connects outbound over HTTPS WebSockets. This process loads the Booking.com, Google, Expedia, Airbnb, and custom sample connectors.

The hotel needs no inbound channel port. See [docs/components.md](../../docs/components.md) and [docs/channels.md](../../docs/channels.md).

TLS in front of this container is the hotel's responsibility and is not tested in CI.
