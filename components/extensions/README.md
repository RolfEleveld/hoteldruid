# Extensions

Extensions are separate from channels. A channel recipe can depend on them.

| Extension | Project | Depends on |
| --- | --- | --- |
| Secure storage | [HotelDruid.Extensions.SecureStorage](HotelDruid.Extensions.SecureStorage/README.md) | none |
| TLS | [HotelDruid.Extensions.Tls](HotelDruid.Extensions.Tls/README.md) | secure storage |

TLS validation uses the local TLS setup. Browser certificate trust is the hotel's responsibility.

See [docs/components.md](../../docs/components.md).
