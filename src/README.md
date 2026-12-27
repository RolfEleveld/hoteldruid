# Source

HotelDruid is these projects.

| Project | Role |
| --- | --- |
| [HotelDruid.Client](HotelDruid.Client) | Blazor WebAssembly desk. The browser downloads this and calls the API. |
| [HotelDruid.Api](HotelDruid.Api) | ASP.NET Core API. It stores the hotel as files and serves the desk. |
| [HotelDruid.Shared](HotelDruid.Shared) | Contracts used by both. |
| [HotelDruid.Pat](HotelDruid.Pat) | Personal access token add-on. The API loads it. Tokens stay in the hotel data folder. |
| [HotelDruid.Channels](HotelDruid.Channels) | Generic channel management. The API loads it. A plain hotel leaves it off. |
| [HotelDruid.Channels.Agent](HotelDruid.Channels.Agent) | Local channel agent. A scheduled task or timer runs it on the hotel computer. |
| [HotelDruid.Channels.Host.Core](HotelDruid.Channels.Host.Core) | Shared hosted-agent store and options. |
| [HotelDruid.Channels.OtaXml](HotelDruid.Channels.OtaXml) | Shared OTA 2003/05 helpers. |
| [HotelDruid.Channels.BookingCom](HotelDruid.Channels.BookingCom) | Booking.com Connectivity connector. |
| [HotelDruid.Channels.Google](HotelDruid.Channels.Google) | Google Hotels ARI connector. |
| [HotelDruid.Channels.Expedia](HotelDruid.Channels.Expedia) | Sample Expedia connector. Live Expedia traffic is not implemented. |
| [HotelDruid.Channels.Airbnb](HotelDruid.Channels.Airbnb) | Sample Airbnb connector. Live Airbnb traffic is not implemented. |
| [HotelDruid.Channels.Host](HotelDruid.Channels.Host) | Hosted connectivity container. The hotel connects outbound over HTTPS WebSockets. Files only, no database. |

The API is the program that a desk install and a container both run. The client is copied into the API `wwwroot` by the build. A PHP MySQL or SQLite database is loaded by [tools/HotelDruid.Migration](../tools/HotelDruid.Migration/README.md). The steps are in [Import a PHP hotel](../docs/import-from-php.md).

## Configuration

System configuration is stored in the same file store as the other hotel records.

- `GET /api/system/configuration`
- `PUT /api/system/configuration`
- `DELETE /api/system/configuration`
- `GET /api/system/setup/status`

`/setup` opens when configuration is missing for an administrator, or when the address includes `?configure=true`. The page asks for the baseline values, including the default currency and year. Export and import include `system_configuration` when it is present.

A request for a missing year of periods or tariffs returns an empty list, then fills that year from the configured source year. An unknown room id still returns 404.

Tests cover configuration persistence, setup detection, export of the configuration, the year fill, and that 404.
