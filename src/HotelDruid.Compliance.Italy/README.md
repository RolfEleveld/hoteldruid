# HotelDruid.Compliance.Italy

Optional Italian hospitality compliance country pack. Ships in the standard HotelDruid deployment package with **no compile-time reference** from `HotelDruid.Api`, and remains **unloaded and inactive** until the hotel sets `SystemConfiguration.CountryCode = "IT"` and enables `SystemConfiguration.Compliance.Italy.Enabled = true`.

Each obligation inside the pack is switched on individually according to the hotel's region, municipality, and registrations.

## Obligations (Collect & Deliver)

| Obligation | What is Collected | What is Delivered | Deadline | Transmission | Official Spec |
|---|---|---|---|---|---|
| **Alloggiati Web** (`alloggiati-web`) | Guest surname, first name, gender, date of birth, role (`16`–`20`), 9-digit birth state code (+ birth municipality & 2-letter province if Italy), 9-digit citizenship code; for roles `16`/`17`/`18`: 5-char document type code, document number, 9-digit issuing place code. Hotel: Questura `StructureCode` & `Username`. | Fixed-width **168-character** CRLF text file (`alloggiati-YYYY-MM-DD.txt`). | Within **24 hours** of arrival (immediately upon arrival for stays < 24 h). | **Dry-run / off** (same policy as SDI). | [Polizia di Stato — Portale Alloggiati](https://alloggiatiweb.poliziadistato.it/PortaleAlloggiati/) (D.M. 7/01/2013 & D.M. 16/09/2021) |
| **ISTAT Tourism Statistics** (`istat-statistics`) | Guest role, gender, date of birth, 9-digit citizenship code, country of residence with 9-digit state code (and province and municipality code for Italian residents), type of tourism and means of transport. Hotel: regional `StructureCode` (CIR/CIN/ISTAT). | Pluggable regional channel; **Ross1000 XML** (Emilia-Romagna tracciato v2.4) (`istat-ross1000-YYYY-MM.xml`) built-in with daily `<movimento>` (`<struttura>`, `<arrivi>`, `<partenze>`) and monthly origin summary. | **Monthly** (5th–10th of following month, varies by region). | File download / dry-run. | [ISTAT Movimento dei clienti](https://www.istat.it/informazioni-sulla-rilevazione/movimento-dei-clienti-negli-esercizi-ricettivi/) & [Regione Emilia-Romagna Ross1000 XML tracciato](https://statistica.regione.emilia-romagna.it/metadati/rilevazioni/turismo/allegati-rilevazioni-turismo/manuali-e-tracciati-rilevazioni-turismo/tracciatoxml-webservice.pdf/@@download/file) |
| **Imposta di Soggiorno — Periodic** (`city-tax-periodic`) | Optional guest municipal exemption code (`it.cityTax.exemptionCode`; blank = taxable). Hotel: `MunicipalityName`, 4-char Belfiore `CadastralCode`, `ReportingPeriod` (`monthly`/`quarterly`). | Periodic municipal CSV return (`imposta-soggiorno-*.csv`) built from HotelDruid's `CityTaxTotal` ledger/billing data. | Monthly or quarterly (typically 15th–16th of following month). | File download / dry-run. | [MEF Disciplina Imposta di Soggiorno](https://www.finanze.gov.it/it/fiscalita/fiscalita-regionale-e-locale/TARI-Imposta-di-soggiorno-e-altri-tributi-comunali/imposta-di-soggiorno/Disciplina-del-tributo/) |
| **Imposta di Soggiorno — Annual MEF** (`city-tax-annual`) | Same as periodic + manager `TaxPayerFiscalCode`, 11-digit Partita IVA, `MunicipalityProvince`, `ManagerLegalName`/`HotelName`, `ManagerEmail` (PEO), `ManagerPhone`, `Street`, `StreetNumber`, `PostalCode` (CAP), and `AtecoCode`. | Official MEF **1,900-character fixed-width** CRLF declaration file (`mef-imposta-soggiorno-YYYY.txt`, Records `A`/`B`/`C`/`D`/`E`/`Z` ending with `A\r\n`), plus quarterly working data in metadata summary. | **By 30 June** of the following year (D.M. 29/04/2022). | File download / dry-run. | [MEF Specifica Tecnica v3](https://www.finanze.gov.it/export/sites/finanze/.galleries/Documenti/Fiscalita-locale/IMPOSTA-DI-SOGGIORNO-SPECIFICA-TECNICA_versione-3-a.pdf) |
| **FatturaPA** (`fatturapa`) | Linked to existing `HotelDruid.Billing.FatturaPA` add-on (Partita IVA + 7-char SDI ID; strict buyer/seller address). | FatturaPA FPR12 v1.2.4 XML (Natura `N1` for city tax, virtual bollo > EUR 77.47). | Within 12 days of transaction date. | **Dry-run / off** (SDI parked). | [Agenzia delle Entrate — FatturaPA](https://www.agenziaentrate.gov.it/portale/normativa-prassi-e-regole-tecniche-fatture-elettroniche) |

## Strict validation ("empty is empty")

No export ever invents placeholder names, addresses, or codes. Any missing or invalid required field refuses generation with HTTP `400` and returns the full structured `missingItems` list.

## Event-driven architecture & retention

- **No timers or background services**: recurring generation is triggered by external cron / Task Scheduler via `POST /api/compliance/IT/run-due` or `HotelDruid.Manager compliance-run --country IT`.
- **Statutory retention** (`IRetentionRuleProvider`): 5 years for Alloggiati Web guest registrations (Art. 109 TULPS), 5 years for Imposta di Soggiorno records (L. 296/2006 art. 1 c. 161), and 10 years for FatturaPA invoices (Art. 2220 c.c.).
- **GDPR**: all collected compliance fields stored in `ClientStorageModel.ComplianceFields` are included in GDPR JSON and CSV personal data exports and cleared on GDPR erasure.
- **Generated documents**: each stored document has a `.privacy.json` index containing only client IDs and character offsets. GDPR exports include only the requesting guest's entries. Erasure keeps Alloggiati Web and city-tax documents during their legal retention period and otherwise removes that guest's entries (a shared city-tax booking row is removed entirely). This also works after the pack is disabled.
- **Cleanup**: on-demand retention maintenance deletes generated documents after their retention period. ISTAT documents, which have no separate statutory period recorded here, use the hotel's general retention period.
- **Repeated runs**: `run-due` reuses the latest document for the same period when its content is unchanged. Manual regeneration and changed content create a separate history entry.


## Deferred Items Update (Verified / Implemented)

- **Alloggiati Web 168-char layout — VERIFIED**: Re-verified against the official Polizia di Stato manual ([CREAFILE.pdf](https://alloggiatiweb.poliziadistato.it/portalealloggiati/Download/Manuali/CREAFILE.pdf)). Fixed two real discrepancies: (1) no trailing CR+LF after the last line (pp. 6–7), and (2) Familiari (`19`) / Membri di Gruppo (`20`) are ordered immediately after their Capo Famiglia (`17`) / Capo Gruppo (`18`) (p. 6).
- **Roma Capitale GECOS bulk upload — STILL UNVERIFIED**: Re-checked official Roma Capitale pages; no public CSV/XML bulk-upload specification exists (GECOS is a manual quarterly web portal).
- **Corrispettivi Telematici (`corrispettivi`)**: Implemented `DatiCorrispettivi` v7.0 (`COR10`) XML export behind pluggable `ICorrispettiviProvider` with a built-in `DryRunCorrispettiviSimulator` and dated runtime VAT table (`IT.json#it-vat`, status `verify`). **Hardware/registration required for live B2C receipts**: hotels issuing B2C receipts without FatturaPA must either purchase/census a certified **Registratore Telematico (RT)** (or approved server-RT) on Agenzia delle Entrate *Fatture e Corrispettivi*, or enter receipts manually in *Documento Commerciale Online*.

### Corrispettivi COR10 XSD Validation
- Generated `DatiCorrispettivi` (`COR10`) XML is validated in automated tests against the official Agenzia delle Entrate `CorrispettiviTypes v1.0 (tracciato V 7.0)` XSD.
- Missing `DeviceId` in `documento-commerciale-online` mode omits `<Dispositivo>` instead of inserting a placeholder.
