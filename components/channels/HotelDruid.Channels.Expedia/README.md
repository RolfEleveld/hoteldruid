# HotelDruid.Channels.Expedia

Expedia ARI connector. Cached availability and daily rates are pushed as OTA XML when a snapshot changes. Only offers the hotel enabled on the Expedia channel set are published. A rate-plan map with rows keeps only those mapped offers.

Adding the `expedia` recipe adds this component and the shared components it needs. See [docs/components.md](../../../docs/components.md) and [docs/channels.md](../../../docs/channels.md).
