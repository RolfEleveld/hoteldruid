# HotelDruid.Channels.Website

Hotel website widget. This component serves the booking page, ticks like the local agent, and posts quotes and stay requests to the hosted agent.

It does not follow the Booking.com connector set. There is no partner poll, no OTA XML push, and no certification run. The hotel still enables which Daily offers the website sells with a channel set. Optional enabled offer ids and tariff ids keep only those rate plans.

Adding the `website` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).

## Usage hierarchy

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path, agent tick and hosted bridge |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent on the hotel computer. The website widget can run the same tick and bridge |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted agent. Holds the website cache and receives widget posts |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `website` | this project | Booking widget, agent tick and bridge, and posts to the hosted agent |
| Hosted widget routes | Hosted agent | `/widget`, `/book`, `/api/widget/quotes`, `/api/widget/requests` |
| Website channel set | Channels | Daily offers the hotel website may sell |

The hosted agent still serves the same widget. This process can sit on the hotel website host, serve that page, and post to the hosted agent.

## Agent commands

The website widget behaves like the local agent:

```
HotelDruid.Channels.Website tick --data <folder> --url https://127.0.0.1:8443
HotelDruid.Channels.Website bridge --data <folder> --hosted https://channels.example
```

`tick` calls the hotel on loopback. `bridge` opens the outbound hosted connection with the hotel token.

## Post to the hosted agent

Serve the widget and let the page post through this process:

```
HotelDruid.Channels.Website serve --hosted https://channels.example --token hdweb_... --urls http://127.0.0.1:5088
```

Quote or post a stay from the command line:

```
HotelDruid.Channels.Website quote --hosted https://channels.example --token hdweb_... --arrival 2026-07-01 --departure 2026-07-04 --guests 2
HotelDruid.Channels.Website request --hosted https://channels.example --token hdweb_... --body stay.json
```

The web-form token stays on this process or on the hosted agent. It is not written into the hotel data folder.

```
HOTELDRUID_HOSTED_URL=https://channels.example
HOTELDRUID_WEBSITE_TOKEN=hdweb_...
HOTELDRUID_WEBSITE_URLS=http://127.0.0.1:5088
```
