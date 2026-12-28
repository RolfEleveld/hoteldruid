# HotelDruid.Channels.Agent

Local channel agent. A scheduled task or timer runs it on the hotel computer. It calls the hotel on loopback.

This is the `local-agent` component. See [components/README.md](../../README.md).

## Usage hierarchy

| Piece | Role |
| --- | --- |
| `channels` | Hotel routes the agent ticks |
| This agent | `tick` on the hotel computer. `bridge` opens the outbound hosted connection |
| Hosted agent | Receives the bridge. The hotel needs no inbound channel port |
| Website widget | Can run the same `tick` and `bridge` commands |

```
HotelDruid.Channels.Agent tick --data <folder> --url https://127.0.0.1:8443
HotelDruid.Channels.Agent bridge --data <folder> --hosted https://channels.example
```

A service-account tick is accepted only from this computer. PAT sign-in is the other choice when personal access tokens are allowed.

## Agent operation

### Local agent sign-in

The agent calls the hotel on loopback.

- **Service account.** The scheduled task (Windows Local Service) or the systemd timer or cron job (Linux) runs the agent. The agent sends `X-HotelDruid-Channel-Agent: local` and no PAT. The hotel accepts that call only from this computer.
- **PAT.** When personal access tokens are allowed, Channels can be set to PAT sign-in. The token is stored in a file readable only by the service account, default `<data>/channels/agent.pat`. The agent sends `Authorization: Basic` with Base64 of `:{PAT}`. The token needs `channels:write` for a tick, and the owner must be an administrator.

A service-account tick is accepted only from this computer. A PAT tick is the other choice, including when the desk requires sign-in.

### Schedule

Windows install registers the task `HotelDruid Channels`. It runs every five minutes as Local Service.

Linux install registers `hoteldruid-channels.timer`, or a cron line every five minutes when systemd is not available.

The agent exits cleanly when channel management is off.
