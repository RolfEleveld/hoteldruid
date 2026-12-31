# HotelDruid.Billing.FatturaPA

Optional Italian FatturaPA e-invoicing add-on (Agenzia delle Entrate schema v1.2.4 / `FPR12`).

## Activation and packaging

- Ships in the standard HotelDruid package alongside `HotelDruid.Api`, with **no compile-time reference** from core API.
- Stays **unloaded and inactive** (endpoints return `404`, no services or background work run) until enabled in `SystemConfiguration.FatturaPa` with:
  - `Enabled = true`
  - a valid 11-digit Italian Partita IVA (check-digit validated)
  - a valid 7-character non-zero SDI registration ID
- Enabling without a valid registration is refused with HTTP `400`.
- Live SDI transmission is parked and always runs in **dry-run** mode until a live hotel onboards an accredited SDI intermediary.

## Italy-specific tax and stamp duty (bollo)

All Italian fiscal mapping stays inside this add-on; core billing remains country-agnostic.

- **City tax (`imposta di soggiorno`):** mapped to Natura `N1` (*esclusa ex art. 15 DPR 633/72*). Other zero-VAT categories map to `N2.2` (outside scope), `N3.1` (zero-rated), `N4` (exempt) and `N6.9` (reverse charge).
- **Virtual stamp duty (`imposta di bollo`):** controlled by two settings inside `FatturaPaSettingsDto` (inactive when the add-on is disabled):
  - `ApplyVirtualBollo` (default **`true`**): when exempt / non-VAT-subject lines exceed EUR 77.47, emits `<DatiBollo><BolloVirtuale>SI</BolloVirtuale><ImportoBollo>2.00</ImportoBollo></DatiBollo>` in the XML. By default the EUR 2.00 is not added to the invoice total or ledger.
  - `RechargeBolloToCustomer` (default **`false`**): when `true` (and `ApplyVirtualBollo` is `true`), the add-on contributes an out-of-VAT-scope EUR 2.00 line (`Imposta di bollo virtuale`) when an eligible invoice is issued, keeping invoice totals, folio charges, ledger entries and FatturaPA XML consistent.

## Strict party validation

FatturaPA export never invents placeholder names or addresses. If any required seller or buyer field (`Name`, `Street`, `PostalCode`, `City`, `Country`) is missing, export is refused with HTTP `400` listing every missing field and no XML is produced.
