# HotelDruid.Channels.Agent

Local channel agent. A scheduled task or timer runs it on the hotel computer. It calls the hotel on loopback.

This is the `local-agent` component. See [docs/components.md](../../../docs/components.md).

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
