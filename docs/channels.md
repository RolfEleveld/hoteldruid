# Channel management

Channel management is an add-on beside the hotel API, in the same way as personal access tokens. The library is `src/HotelDruid.Channels`. The local agent is `src/HotelDruid.Channels.Agent`. The API loads the library. Channel records stay in the hotel data folder as one JSON file each. There is no database.

The feature is off until an administrator turns on **Allow channel management** on Setup. While it is off, channel writes are refused and the agent tick does nothing.

PAT is a requirement when the agent signs in with a token. The PAT feature stays a separate switch.

## What this slice includes

- The `HotelDruid.Channels` project and its Setup switch
- A hotel key pair, created when channel management is turned on. The public key can later be given to a hosted agent. The private key stays in the hotel data folder.
- A stand-in connector. It queues reservation-style requests in the hotel files. The agent tick stores each one as a delivery. Availability, room assignment, and real OTA connectors are later slices.
- Room types and offers. A room type groups hotel rooms. Rate plans stay assigned per room. An offer is a room type sold with one Daily tariff that is assigned to every room of that type. Weekly and Monthly tariffs stay on the desk.
- A local agent that runs on a schedule and calls the hotel API on the same machine

## Local agent sign-in

The agent calls the hotel on loopback.

- **Service account.** The scheduled task (Windows Local Service) or the systemd timer or cron job (Linux) runs the agent. The agent sends `X-HotelDruid-Channel-Agent: local` and no PAT. The hotel accepts that call only from this computer.
- **PAT.** When personal access tokens are allowed, Channels can be set to PAT sign-in. The token is stored in a file readable only by the service account, default `<data>/channels/agent.pat`. The agent sends `Authorization: Basic` with Base64 of `:{PAT}`. The token needs `channels:write` for a tick, and the owner must be an administrator.

A service-account tick is accepted only from this computer. A PAT tick is the other choice, including when the desk requires sign-in.

## Schedule

Windows install registers the task `HotelDruid Channels`. It runs every five minutes as Local Service.

Linux install registers `hoteldruid-channels.timer`, or a cron line every five minutes when systemd is not available.

The agent exits cleanly when channel management is off.

## Storage

```
<data>/collections/channels/<id>.json
<data>/collections/channel_agent/settings.json
<data>/collections/channel_agent/state.json
<data>/collections/channel_keys/hotel.json
<data>/collections/channel_standin/<id>.json
<data>/collections/channel_deliveries/<id>.json
<data>/collections/channel_room_types/<id>.json
<data>/collections/channel_offers/<id>.json
<data>/channels/agent.pat
```

The hotel key file holds the private key. Export of the public key is `GET /api/channels/public-key`.

## Desk

Setup has the allowed-feature switch. **Channels** shows the agent sign-in, the last tick, the stand-in channel, deliveries, room types, rate plans per room, and offers. An administrator can queue a stand-in request and run a tick from that page when the browser is on the hotel computer.

## Room types and offers

A room type is a named group of rooms. A room belongs to one type. The type can set a maximum guest count. Room files themselves stay unchanged.

Each room keeps the tariffs assigned to it. `GET /api/channels/rate-plans` lists those rate plans per room.

An offer names a room type and one Daily tariff. The tariff must be active and assigned to every room of the type. A Weekly or Monthly tariff is refused. Channel sets and availability per channel are the next slice.

```
GET    /api/channels/room-types
POST   /api/channels/room-types
DELETE /api/channels/room-types/{id}
GET    /api/channels/offers
POST   /api/channels/offers
DELETE /api/channels/offers/{id}
GET    /api/channels/rate-plans
```
