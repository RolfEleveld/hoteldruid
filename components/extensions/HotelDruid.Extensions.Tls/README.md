# HotelDruid.Extensions.Tls

TLS extension. It depends on secure storage. Booking.com and the other live public channels need this extension.

The hotel can validate the local TLS setup with `TlsExtension.ValidateLocalhostAsync`. That check confirms the local HTTPS listener and TLS 1.3. Browser certificate trust is visible to people and stays the hotel's responsibility.

See [docs/components.md](../../../docs/components.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| Secure storage | Required before this extension |
| This extension | Public path encryption for the desk and the hosted agent |
| Public channels | Booking.com, Google, Expedia, Airbnb, and the hotel website need this path |
