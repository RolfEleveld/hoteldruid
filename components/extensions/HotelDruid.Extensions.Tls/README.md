# HotelDruid.Extensions.Tls

TLS extension. It depends on secure storage. Booking.com and the other live OTA channels need this extension.

The hotel can validate the local TLS setup with `TlsExtension.ValidateLocalhostAsync`. That check confirms the local HTTPS listener and TLS 1.3. Browser certificate trust is visible to people and stays the hotel's responsibility.

See [docs/components.md](../../../docs/components.md).
