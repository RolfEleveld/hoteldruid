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

## Registratore Telematico (RT) Device Drivers

All RT device drivers live strictly inside `HotelDruid.Compliance.Italy` and stay unloaded and inactive until both `Compliance.Italy.Enabled` and `Compliance.Italy.Rt.Enabled` are enabled for the hotel.

### Supported RT Devices

| Brand | Models | Transport | Browser Relay (Cloud → LAN) | Spec Verified | Implemented Operations | Notes |
|---|---|---|---|---|---|---|
| **Simulator** (`simulator`, default) | Dry-Run Simulator | In-process (`simulator`) | N/A | Simulator | Sale, Annulment/Refund, Z-Report, Status, Test Print | Default dry-run driver; deterministic simulated numbers, no network calls. |
| **Epson** (`epson`) | FP-81 II RT, FP-90III RT | HTTP SOAP/XML (`http://<ip>/cgi-bin/fpmate.cgi`) | **Yes** (ePOS Fiscal Print CORS) | **Verified** | Sale, VOID/REFUND (`messageType="4"`), `printZReport`, `queryPrinterStatus`, non-fiscal test print | Parses `fiscalReceiptNumber` and `zRepNumber`. Spec: [Epson ePOS Fiscal Print](https://download.epson-biz.com/modules/pos/index.php?page=single_soft&cid=6456). |
| **Custom** (`custom`) | K3 F RT, KUBE X F RT, Q3X F RT | Plain XML over HTTP (`http://<ip>/xml/printer.htm`, optional Basic Auth) | **Yes** | **Verified** | Sale, `beginRtDocAnnulment` (annulment & refund), `printZReport`, `queryPrinterStatus`, non-fiscal test print | Parses `fiscalDoc` and `nClose`. Spec: [Custom Fiscal Printers](https://www.custom.biz/en_GB/product/hardware/fiscal-printers). |
| **RCH** (`rch`) | Print!F, Print!F RT | HTTP XML (`http://<ip>/service.cgi`, `<Service><cmd>...</cmd></Service>`) | **No** (CORS unverified) | **Partial / Unverified** | Sale (`=R<dept>/$<cents>/*<qty>/(<desc>)`, `=T<tender>/$<cents>`), Z-Report (`=C3`/`=C10`), Status (`=s`), test print | Refunds/annulments fail with a clear error until the official RCH RT annulment spec is verified; document-number response field is unverified. |
| **Ditron** (`ditron`) | Ditron RT | XON/XOFF stream (stub) | **No** | **Unverified (dealer-only)** | Interface-only stub | XON/XOFF stream known only from open-source drivers; HTTP XML and RT annulment specs are dealer-only. |
| **Olivetti** (`olivetti`) | Form 100, Form 200, Nettun@ | ELA over RS-232/LAN (stub) | **No** | **Unverified (dealer-only)** | Interface-only stub | No public HTTP API and RT annulment spec is dealer-only. |

### What the Hotel Must Configure

1. **Enable Italy pack & RT** on `/compliance/it`: select brand, model, transport (`simulator`, `direct-http`, or `browser-relay`), LAN IP/host, port, and certified **Matricola RT** (no placeholder values are injected; missing fields return HTTP 400).
2. **Optional Basic Auth password** (e.g. Custom RT): saved via `PUT /api/compliance/it/rt/credentials` into `compliance/IT/rt/rt-secrets.json` — never stored in `SystemConfiguration`, never returned by GET endpoints, and never logged.
3. **Department (Reparto) mappings**: map VAT categories from the runtime dated rate table (`IT.json#it-vat`) to RT department numbers (1–99).
4. **Payment mappings & RT–POS Logical Pairing (L. 207/2024, Provv. 424470/2025, effective 5 March 2026)**:
   - Map every payment method (`cash`, `card`, `pos`, etc.) to `tenderCategory: "cash"` or `"electronic"` plus the device's payment type code (e.g. Epson/Custom `0` cash, `2` electronic; RCH `1` cash, `4` electronic).
   - The hotel must also complete the **logical RT–POS pairing** on the Agenzia delle Entrate *Fatture e Corrispettivi* portal (Provv. 424470/2025).
5. **FatturaPA exemption**: sales already covered by an issued FatturaPA e-invoice automatically skip the RT (`Mode = "skipped"`).
6. **Daily closure (Z-Report) & Corrispettivi**:
   - While an RT is active, the RT transmits daily corrispettivi directly to Agenzia delle Entrate, so `run-due` skips automatic COR10 filing (manual COR10 XML generation remains available).
   - Trigger the one-shot daily Z-report via the UI button on `/compliance/it`, `POST /api/compliance/it/rt/z-report`, or cron via `HotelDruid.Manager compliance-rt-close --url <url> --token <pat>` (no background timers).
7. **Browser relay mode (cloud installs)**: for browser-capable brands (Epson, Custom), the API returns the exact XML command and target LAN URL; the reception desk browser posts it to the LAN RT and posts the raw XML response back to `POST /api/compliance/it/rt/relay/{relayId}/complete`.
8. **Privacy & Retention**: B2C documenti commerciali carry no guest PII; RT receipt and Z-report records are subject to the 10-year Italian statutory accounting retention hold (Art. 2220 c.c. / D.Lgs. 127/2015).

### Dry-run mode

**Dry-run mode** (`Compliance.Italy.Rt.DryRunOnly`) is on by default. Only saving the JSON boolean `false` explicitly enables live transmission. If the setting is missing, `null`, or any value other than a JSON boolean, HotelDruid treats it as dry-run; this also applies if the saved setting cannot be read when a command runs.

Every command from the UI, API, MCP, and Manager `compliance-rt-close` passes through `ItalyRtService.DispatchRtCommandAsync`, before either direct HTTP transmission or creation of a browser-relay command. The setting is re-read there. While dry-run is on:

- **Sales, refunds, annulments, and daily Z-reports** are never sent to a real RT device and never handed to the browser relay for a real device. HotelDruid runs them on the internal simulator and returns a response with `Mode = "dry-run"` and `DryRunPreview`, which contains the exact driver payload (without authentication headers). The receipt attached to the payment, the Z-report, and the `compliance.it.rt.dry_run_simulated` event are marked `IsDryRun` / `isDryRun`. Simulated document and Z numbers are not fiscal numbers. A live refund or annulment cannot refer to a simulated or dry-run payment receipt, and a dry run does not overwrite a real receipt or the last real Z-report.
- **Test print** is also simulated in dry-run, because it physically prints on the device. It returns a dry-run preview and publishes the same dry-run event.
- **Status query** is allowed in dry-run, both directly and through the browser relay, because it only reads the device's printer and fiscal-memory status. It is the way to check connectivity without fiscalizing or printing.
- The **simulator** brand never contacts a device, whether dry-run is on or off.

When dry-run is explicitly switched off, commands for Epson, Custom, and RCH are transmitted directly or returned to the browser relay. Ditron and Olivetti remain unsupported stubs. The web UI checks the saved setting again immediately before sending a relay command other than a status query. External relay clients should send a received command promptly. If a relay command was already sent to a real device and dry-run was then switched on, its completion is still recorded, because that fiscal action has already happened.
