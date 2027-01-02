# HotelDruid Switzerland Compliance Pack (`compliance-ch`)

Optional country compliance pack for hotels in Switzerland (`CountryCode = "CH"`). Shipped in the single deployment package with `ReferenceOutputAssembly="false"` and never loaded unless enabled per hotel.

## Obligations

| Obligation | Collect | Deliver | Format & Deadline |
|---|---|---|---|
| **Cantonal Meldeschein / Gästemeldung** (`meldeschein-ch`, AIG Art. 16 / VZAE Art. 18) | Last/first name, DOB, nationality, residence country/city, passport/ID type & number | Pluggable cantonal police XML: `zh-kapo` (Zürich), `be-kapo` (Bern), `ge-police` (Genève), `ti-polizia` (Ticino — all guests within 24h per LEAR) | `.xml`, on arrival / within 24h; dry-run only |
| **BFS HESTA** (`hesta-ch`) | Guest country of residence, hotel BUR-Nr., available rooms/beds | Monthly aggregated XML for BFS eHESTA / E-Survey (`hotelstatistik@bfs.admin.ch`) | `ch-bfs-hesta-xml`, by the 10th of the following month |
| **Swiss QR-bill & Dated VAT** (`qrbill-ch`, SIX SPS v2.3) | CH/LI QR-IBAN or IBAN, mandatory structured creditor address (Type `S`, since 21 Nov 2025) | 32-line SPC 0200 CRLF payload with QRR Mod-10 reference; resolves dated CH VAT rates from `CH/vat-ch` runtime table (8.1% / 3.8% since 2024; 7.7% / 3.7% for 2018–2023) | `ch-six-qrbill-spc` (`.txt`), per invoice; 10-year retention (OR Art. 958f / MWSTG Art. 70). SIX eBill noted as future integration. |
| **Kurtaxe / Beherbergungsabgabe / Taxe de séjour** (`kurtaxe-ch`) | Stay nights, guest count, optional exemption code | Periodic CSV return resolved exclusively from runtime date-effective rate tables in `ComplianceSeedRates/CH.json` (`zurich-citytax`, `geneva-taxe-sejour`, `lucerne-kurtaxe`, all seeded with `status: "verify"`) | `ch-kurtaxe-csv`, quarterly or annual per municipal ordinance |


## Deferred Items Assessment (SIX eBill)

- **SIX eBill**: Assessed network participation requirements. SIX eBill is a closed, regulated Swiss banking network operated by SIX BBS AG; a hotel cannot submit eBill invoices directly over a public API and must contract with an accredited **SIX eBill Network Partner** (or Swiss bank eBill portal) and obtain a SIX Biller ID (`eBillAccountID`). Implemented the pluggable `ISwissEBillProvider` interface and `DryRunSwissEBillStubProvider` stub (no invented wire protocol); direct invoice delivery without a network partner uses the SIX QR-bill v2.3 obligation.
