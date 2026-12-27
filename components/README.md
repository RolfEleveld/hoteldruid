# Components

HotelDruid keeps the hotel in `src/`. Optional work lives here.

| Folder | What it holds |
| --- | --- |
| [channels](channels/README.md) | Channel components. A channel recipe adds the channel pieces it needs. |
| [extensions](extensions/README.md) | Extensions that channels can depend on, including secure storage and TLS. |

A plain hotel runs with none of these added. The catalog is [docs/components.md](../docs/components.md).

## Usage hierarchy

```
plain hotel (src/)
  optional PAT add-on (src/HotelDruid.Pat)
  optional channel components (components/channels)
    channels
      local-agent
      hosted-connectivity
        Host.Core
        ota-xml
        booking-com, google, expedia, airbnb
        website widget
        custom-api sample
    extensions
      secure-storage
        tls
```

A recipe adds every missing piece and leaves a piece that is already present as it is. Public channels need the channel set and both extensions. The hotel still enables which Daily offers each channel sells with a channel set.
