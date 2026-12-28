# HotelDruid.Extensions.SecureStorage

Secure storage extension. Storage keys stay outside the data folder. Hotel files and export packages use this cipher.

TLS depends on this extension. See [docs/components.md](../../../docs/components.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| This extension | Storage key, encrypted hotel files, encrypted export packages |
| TLS | Depends on this extension |
| Public channels | Booking.com, Google, Expedia, Airbnb, and the hotel website need this path |

Adding the extension does not turn on **Assure secure path and storage**. The Setup switch stays the operator control.
