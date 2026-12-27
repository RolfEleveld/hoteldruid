# HotelDruid.Channels.Google

Google Hotels ARI connector. Cached availability and daily rates are pushed as Hotel Center XML.

Adding the `google` recipe adds this component and the same shared components as Booking.com: channels, local-agent, hosted-connectivity, ota-xml, secure-storage, and tls.

The desk maps the Google hotel, partner, landing page, room types, and offers on Channels. The hotel sends that mapping out on the hosted connection. Channels also shows the latest Google Hotels delivery state.

Hotel Center certification is a later request to Google, made when a live hotel asks for production traffic. Dry-run builds and validates the XML and does not post it.

See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).
