# Extensions

Extensions are separate from channels. A channel recipe can depend on them.

| Extension | Project | Depends on | Used by |
| --- | --- | --- | --- |
| Secure storage | [HotelDruid.Extensions.SecureStorage](HotelDruid.Extensions.SecureStorage/README.md) | none | TLS, Booking.com, Google, Expedia, Airbnb, hotel website |
| TLS | [HotelDruid.Extensions.Tls](HotelDruid.Extensions.Tls/README.md) | secure storage | Booking.com, Google, Expedia, Airbnb, hotel website |

## Usage hierarchy

```
secure-storage
  tls
    public channels: booking-com, google, expedia, airbnb, website
```

TLS validation uses the local TLS setup. Browser certificate trust is the hotel's responsibility.

See [docs/components.md](../../docs/components.md).
