# Source

HotelDruid is these projects.

| Project | Role |
| --- | --- |
| [HotelDruid.Client](HotelDruid.Client) | Blazor WebAssembly desk. The browser downloads this and calls the API. |
| [HotelDruid.Api](HotelDruid.Api) | ASP.NET Core API. It stores the hotel as files and serves the desk. |
| [HotelDruid.Shared](HotelDruid.Shared) | Contracts used by both. |
| [HotelDruid.Manager](HotelDruid.Manager) | Local health, stage, and update helper beside the API. |
| [HotelDruid.Pat](HotelDruid.Pat) | Personal access token add-on. The API loads it. Tokens stay in the hotel data folder. |

Channel components and extensions live in [components](../components/README.md). The hotel API stays here and loads those projects.

The API is the program that a desk install and a container both run. The client is copied into the API `wwwroot` by the build. HotelDruid uses only individual files for storage and never a database. A PHP MySQL or SQLite database is loaded by [tools/HotelDruid.Migration](../tools/HotelDruid.Migration/README.md). The steps are in [Import a PHP hotel](../docs/import-from-php.md).

## Configuration

System configuration is stored in the same individual files as the other hotel records. There is no database.

- Billing documents, payers, and issued snapshots are files under `/api/billing`. Those routes are Administrator. The booking finance page lists a stay's documents and issues an invoice, a group invoice, or a credit note. Existing stay bills, `InvoiceSeries`, and EN 16931 keep working. Issued invoices freeze lines, tax, payer, seller, and totals in `billing_issued`. Printed invoice numbers migrate after the desk is listening, and stays with no number are skipped. Group folios live in `billing_groups`. Cancellation guidelines snapshot onto the booking. Channel commission is stored in `billing_commissions` and posted as a payable.

`GET /api/system/configuration`
- `PUT /api/system/configuration`
- `DELETE /api/system/configuration`
- `GET /api/system/setup/status`

`/setup` opens when configuration is missing for an administrator, or when the address includes `?configure=true`. The page asks for the baseline values, including the default currency and year. Export and import include `system_configuration` when it is present.

A request for a missing year of periods or tariffs returns an empty list, then fills that year from the configured source year. An unknown room id still returns 404.

Tests cover configuration persistence, setup detection, export of the configuration, the year fill, and that 404.
