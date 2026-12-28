# HotelDruid.Channels.Google

Google Hotels ARI connector. Availability, rates, inventory, the hotel list, and the landing-page feed live here.

Adding the `google` recipe adds this component and the shared components it needs. See [components/README.md](../../README.md) and [HotelDruid.Channels/README.md](../HotelDruid.Channels/README.md).

## Usage hierarchy

The hotel desk maps the Google hotel and property. The hosted agent pushes ARI, serves the hotel list and landing-page feed, and uses the booking widget for `/book`. Incoming stays use the shared booking path.

## Component set

A live Google Hotels hotel uses this set. The recipe adds every missing piece and leaves a piece that is already present as it is.

| Piece | Where it lives | Role |
| --- | --- | --- |
| `channels` | `components/channels/HotelDruid.Channels` | Room types, Daily offers, channel sets, availability, shared booking path |
| `local-agent` | `components/channels/HotelDruid.Channels.Agent` | Local agent and hosted bridge on the hotel computer |
| `hosted-connectivity` | `components/channels/HotelDruid.Channels.Host` | Hosted pass-through. The hotel connects outbound |
| `ota-xml` | `components/channels/HotelDruid.Channels.OtaXml` | Shared OTA XML helpers |
| `secure-storage` | `components/extensions/HotelDruid.Extensions.SecureStorage` | Storage keys and encrypted hotel files |
| `tls` | `components/extensions/HotelDruid.Extensions.Tls` | Public path encryption. Depends on secure storage |
| `google` | this project | Google Hotels ARI push, hotel list, landing-page feed |
| Desk mapping | Channels | Google hotel id, partner or account, property, landing page, room-type map, offer map, enabled, dry run |
| Desk delivery report | Channels | Latest Google Hotels push from the hosted agent |
| Hotel list | Hosted agent | Property XML for Hotel Center, built from the stored mapping |
| Landing-page feed | Hosted agent | Points of sale XML that lands on `/book` with the same dates and price |
| Preview | Hosted agent | ARI messages, hotel list, and landing-page feed, built and validated, not posted |
| Booking widget | Hosted agent | `/book` quote and stay request. Nightly amounts match the ARI rates |
| Reservation handoff | Hosted agent and hotel | A stay booked from the Google landing page uses the shared booking path |

These software pieces are in place. Adding the recipe, turning on **Allow channel management** and **Assure secure path and storage**, and setting the hosted-agent secure-path flag prepares the hotel for a later live request.

## Pass-through

The hosted agent is the pass-through.

1. HotelDruid connects outbound to the hosted agent.
2. The hosted agent connects outbound to Google Hotel Center.
3. Google never connects to the hotel. The hotel needs no inbound channel port.

Google authenticates ARI uploads by IP allowlisting. Give Hotel Center the public addresses of the hosted agent. There is no machine-account password on the hotel files.

```
HOTELDRUID_HOST_SECURE_PATH=true
HOTELDRUID_HOST_ADMIN_TOKEN=...
```

The desk stores the Google hotel, partner or account, property, landing page, room types, and offers. The hotel sends that mapping out on the hosted connection.

## Certification

Hotel Center certification is a request to Google. HotelDruid cannot grant it. A live hotel that wants production Google Hotels traffic needs that partner onboarding. Google currently onboards connectivity partners rather than a single property acting alone. The certification can be obtained later, including as a paid service by the hosting service, when a live hotel asks for it.

Certification is not current product work. Current work is to keep this component set complete, including dry-run and preview, so a later live request can use the same connector without building it at that moment.

The hosting service validates a certification run with the pieces already on the hosted agent:

1. Map the Google hotel, partner or account, property, landing page, room types, and offers on Channels.
2. Confirm the cached availability and rate snapshots cover at least 365 nights.
3. `GET /api/host/admin/google/{hotelId}/preview` returns the ARI messages, the hotel list, and the landing-page feed. Nothing is posted.
4. `GET /api/host/admin/google/{hotelId}/listings` returns the hotel-list XML.
5. `GET /api/host/google/landing-pages/{hotelId}` returns the landing-page feed.
6. Dry-run builds and validates the XML and does not post it. Use that for preparation and for the later certification run.
7. Open `/book` with the landing-page dates, room, offer, and language. The quote must match the ARI nightly amount.

Live posts need the partner account, IP allowlisting of the hosted agent, mapped room types and rate plans, a horizon of at least 365 nights, HTTPS on the hosted agent, and the secure-path switches. Point `baseUrl` at a staging or mock host for the same checks.

## Later live-hotel request

When a live hotel asks for Google Hotels:

1. Confirm this component set is added.
2. Map the Google hotel, property, landing page, room types, and offers on Channels.
3. Give Hotel Center the hosted-agent public addresses, the hotel list, and the landing-page feed.
4. Run preview and dry-run, then request Hotel Center certification as a hosting-service job.
5. Turn dry-run off only after Google accepts the certified connection.

## Google Hotels ARI reference

The hosted agent can push Availability, Rates, and Inventory to Google Hotel Center. The hotel still connects outbound over HTTPS WebSockets. Google never calls the hotel. Configuration and delivery state are one JSON file each under the hosted-agent data folder. There is no database. The hosted agent still stores no readable guest name, email, phone, or notes.

Admin routes use the same admin token as the other hosted-agent admin routes.

```
PUT    /api/host/admin/google/{hotelId}
GET    /api/host/admin/google/{hotelId}
DELETE /api/host/admin/google/{hotelId}
POST   /api/host/admin/google/{hotelId}/push
GET    /api/host/admin/google/{hotelId}/preview
GET    /api/host/admin/google/{hotelId}/listings
GET    /api/host/google/landing-pages/{hotelId}
```

`PUT` stores `partnerId` or `accountId`, `googleHotelId`, `channelId`, `baseUrl` (default `https://www.google.com`), `landingPageBaseUrl`, property name, address, city, country, currency, latitude, longitude, phone, `horizonDays` (default 370, minimum 365), `roomTypeMap`, `ratePlanMap`, `enabled`, and `dryRun`. A cached snapshot shorter than 365 nights is refused. The desk can store the same mapping at `PUT /api/channels/google-mapping`. Files:

```
<data>/collections/host_google_ari/<hotelId>.json
<data>/collections/host_google_ari_state/<hotelId>.json
```

When the hotel publishes a changed availability or rate snapshot, or when an administrator posts the push route, the hosted agent reads the cached snapshots for that channel. A missing or expired snapshot is refused and nothing is sent. The connector builds:

- `Transaction` property data with `<RoomData>` and `<PackageData>` to `/travel/hotels/uploads/property_data`
- `OTA_HotelInvCountNotifRQ` inventory counts to `/travel/hotels/uploads/ota/hotel_inv_count_notif`
- `OTA_HotelRateAmountNotifRQ` nightly rates to `/travel/hotels/uploads/ota/hotel_rate_amount_notif`
- `OTA_HotelAvailNotifRQ` open/close and stay rules to `/travel/hotels/uploads/ota/hotel_avail_notif`

Each message is UTF-8 `application/xml` and stays under 5 MB. Consecutive nights with the same count, price, or restriction are written as one `Start`/`End` range. Nightly amounts match the `/book` quote: the cached room price, plus `PricePerPerson` for each extra guest.

The payload hash is compared with `lastPushedHash`. An unchanged hash is not sent again. Google can answer HTTP 200 with `<Errors>` or `<Issues>` in the XML body. That counts as a failed delivery. `lastPushedHash` and `lastSuccessUtc` move only after HTTP 2xx and a clean XML body. A failure is stored with its time, and the next snapshot event or manual push retries the unacknowledged state.

`DryRun` builds and validates the XML and does not POST it. `GET /api/host/admin/google/{hotelId}/preview` returns the same ARI messages, plus the hotel list and the landing-page feed. Use that for Hotel Center certification before the first live push. Point `baseUrl` at a staging or mock host for the same checks.

The landing-page feed is Google `<PointsOfSale>` XML. The URL is the hotel `/book` page with the web-form token and Google variables `(CHECKINYEAR)-(CHECKINMONTH)-(CHECKINDAY)`, `(CHECKOUTYEAR)-(CHECKOUTMONTH)-(CHECKOUTDAY)`, `(NUM-ADULTS)`, `(ROOM-ID)`, `(RATE-PLAN-ID)`, and `(USER-LANGUAGE)`. Those names match the `/book` query parameters `checkin`, `checkout`, `adults`, `roomType`, `offer`, and `lang`. `GET /api/host/admin/google/{hotelId}/listings` returns the hotel-list XML built from the stored property metadata.

Hotel Center onboarding still needs the partner account, the hotel list, and this landing-page feed. Google authenticates ARI uploads by IP allowlisting. Give Hotel Center the public addresses of the hosted agent. Keep the hosted agent on HTTPS. Do not open an inbound port on the hotel. Certification is a later request to Google, made when a live hotel asks for production traffic. The software component set is already in place, including preview and dry-run. The hosting service can run that validation as a later live-hotel job. The certification notes are in components/channels/HotelDruid.Channels.Google/README.md.

The Channels page stores the Google Hotels mapping on the hotel: Google hotel id, partner or account, landing page, room-type map, offer map, enabled, and dry run. The hosted agent publishes the latest Google push state back to the hotel, and Channels shows that delivery report.
