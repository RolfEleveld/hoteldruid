# HotelDruid.Channels.Website

Hotel website widget. This component serves the booking page, ticks like the local agent, and posts quotes and stay requests to the hosted agent.

It does not follow the Booking.com connector set. There is no partner poll, no OTA XML push, and no certification run. The hotel still enables which Daily offers the website sells with a channel set. Optional enabled offer ids and tariff ids keep only those rate plans.

Adding the `website` recipe adds this component and the shared components it needs. See [components/README.md](../../README.md) and [HotelDruid.Channels/README.md](../HotelDruid.Channels/README.md).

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

## Desk mapping and delivery report

Separate desk mapping and an OTA delivery report are not applicable to the hotel website. Unlike Booking.com, Google Hotels, Expedia, and Airbnb, the website quotes directly from the hotel's own room type, offer, and tariff IDs. The hotel chooses which Daily offers the website sells with the website channel set on Channels. The widget posts quotes and stay requests to the hosted agent, and bookings go through the shared booking path to Received and the Home channel widget. There is no external OTA push or poll to report.

## Booking widget and website API

The hosted agent serves a booking widget with no npm or CDN runtime. `/widget` and `/book` are the landing page. `/widget/embed.js` mounts a responsive iframe on the hotel website.

A quote reads the cached availability snapshot and the cached daily offer rates. If either snapshot is missing or expired, the hosted agent refuses the quote and does not invent availability. A stay uses every night from arrival up to, but not including, departure. A closed set or a stop-sell night is not sold. The total is the sum of the cached nightly prices, plus `PricePerPerson` for each extra guest on each night.

```
GET  /api/widget/quotes?arrival=YYYY-MM-DD&departure=YYYY-MM-DD&guests=2
POST /api/widget/requests
```

`/api/host/widget/quotes` and `/api/host/widget/requests` are the same routes. Both need a web-form token (`Authorization: Bearer`, or `token` / `access_token` on the query). The token is scoped to one channel, rate-limited, and can be revoked or replaced. The quote returns nightly prices, the stay total, currency, occupancy, `booking` or `reservation`, and whether the hotel socket is open.

The landing page accepts `arrival` or `checkin`, `departure` or `checkout`, `guests` or `adults`, `roomType`, `offer` or `rate`, `lang` (`en`, `de`, `es`, `it`), and `token`. Those values are HTML-escaped. Google Free Booking Links can land on `/book` with the same dates and the matching price.

Issue a web-form token:

```
POST /api/host/admin/tokens
Authorization: Bearer <admin>
{ "role": "web-form", "channelId": "website", "name": "website" }
```

Allow the hotel website to call the hosted agent from the browser:

```
HOTELDRUID_HOST_WIDGET_ORIGINS=https://villa-annunziata.example
```

The same list can be set as `HostAllowedWidgetOrigins`. Only those origins receive CORS headers.

Embed on the hotel site:

```
<div id="book"></div>
<script src="https://channels.example/widget/embed.js"
        data-host="https://channels.example"
        data-token="hdweb_..."
        data-lang="en"
        data-target="#book"></script>
```

Or link the landing page:

```
https://channels.example/book?checkin=2026-07-01&checkout=2026-07-04&adults=2&lang=en&token=hdweb_...
```

While the hotel is online, the widget waits for the hotel action and then shows the `XXX-XXX` confirmation code, or the Incoming / waiting-list status. While the hotel is offline, an instant booking is refused with `hotel_offline`. A reservation is encrypted with the hotel public key and stored as `pending_at_agent`. The hosted agent still keeps no readable guest name, email, phone, or notes.

The hotel bridge publishes daily offer rates from `GET /api/channels/offer-rates` together with room types, currency, and whether the channel needs approval.

The hosted agent still serves the same widget and uses the same hosted admin token as the other hosted channels. The hotel still enables which Daily offers that channel sells with a channel set.

```
PUT    /api/host/admin/website/{hotelId}
GET    /api/host/admin/website/{hotelId}
DELETE /api/host/admin/website/{hotelId}
```

The website target can list `enabledOfferIds` and `enabledTariffIds`. When those lists have rows, the widget quotes only those offers and tariffs. An empty list leaves the website channel set in charge.
