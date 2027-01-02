# HotelDruid.Compliance.Spain

Optional Spanish hospitality compliance country pack. Ships in the standard HotelDruid deployment package with **no compile-time reference** from `HotelDruid.Api`, and remains **unloaded and inactive** until the hotel sets `SystemConfiguration.CountryCode = "ES"` and enables `SystemConfiguration.Compliance.Spain.Enabled = true`.

## Obligations (Collect & Deliver)

| Obligation | Collect | Deliver | Format & Deadline |
|---|---|---|---|
| **Guest & Contract Registration** (`hospedajes-es`) | RD 933/2021 Anexo I guest fields (first/second surname, first name, sex, DOB, nationality, doc type/number/support, full address, phone/email, minor kinship <14) + contract/payment method (`EFECT`/`TARJT`/`PLATF`/`TRANS`/`MOVIL`/`TREG`/`DESTI`/`OTRO`). Hotel: `Channel` (`ses-hospedajes`, `mossos`, `ertzaintza`), `LandlordCode`, `EstablishmentCode`. | Pluggable police channel: **SES.HOSPEDAJES XML** (`es-ses-hospedajes-xml`), **Mossos d'Esquadra** (`es-mossos-viatgers-txt`, Catalonia), or **Ertzaintza** (`es-ertzaintza-viajeros-txt`, Basque Country). | Within **24 hours** of booking (`RH`) or check-in (`PV`); retain **3 years** from stay end (RD 933/2021 Art. 5–6). |
| **INE Encuesta de Ocupación Hotelera** (`ine-eoh`) | Guest country/region of residence (`Nation`, `Region`). Hotel: `EstablishmentOrderNumber` (`Nº de Orden`), `InformantEmail` (mandatory on IRIA), `ProvinceCode`, `Category`, `TotalRooms`, `TotalBeds`. | Monthly INE EOH XML (`es-ine-eoh-xml`, `ine-eoh-YYYY-MM.xml`) covering every day of the month. | Monthly via IRIA (`www.iria.ine.es`), typically within the first 7 days of the following month. |
| **VeriFactu** (`verifactu-es`) | Hotel: `IssuerNif`, `IssuerName`, `Mode` (`verifactu`/`no-verifactu`), `SystemId`, `SystemVersion`. Stay/invoice data. | `RegistroFacturacionAlta` XML (`es-verifactu-xml`) with **SHA-256 hash chaining** (Orden HAC/1177/2024) and **AEAT QR validation URLs**. | Immediate on issuance in VeriFactu mode. Mandatory: software producers since **29 Jul 2025**; taxpayers postponed to **6 Oct 2028** by **RDL 43/2026** (BOE 25 Nov 2026). TicketBAI deferred. Retain **6 years** (CCom Art. 30; LGT 4y). |
| **Regional Tourist Taxes** (`tourist-tax-es`) | Optional guest exemption code (`es.touristTax.exemptionCode`). Hotel: `RegionProfile` (`catalonia-ieet`, `balearic-its`, `custom`), `TourismRegistryNumber` (RTC), `TaxId`, `MunicipalityName`, `ReportingPeriod`, `RatePerNight`, `MunicipalSurchargePerNight`, `MaxTaxableNightsPerStay` (7 for IEET). | Periodic CSV return (`es-tourist-tax-periodic-csv`) built on `CityTaxTotal`. | Catalonia IEET Modelo 950: semi-annual (1–20 Apr & 1–20 Oct); Balearic ITS: per ATIB calendar. Retain **4 years** (LGT Art. 66–70). |


## Deferred Items Update (TicketBAI — Basque Country)

- **TicketBAI (`ticketbai-es`)**: Implemented as a mutually exclusive alternative to national AEAT VeriFactu for Basque Country hotels (**Araba/Álava**, **Bizkaia** with **BATUZ LROE** metadata, and **Gipuzkoa**). Generates chained TicketBAI v1.2 XML (`EncadenamientoFacturaAnterior`), XAdES-EPES signature block via pluggable `ITicketBaiSigner` (`DryRunTicketBaiSimulatorSigner`), TBAI identifier with CRC-8, and province-specific QR validation URLs, using dated runtime VAT table `ES.json#es-vat`. **Certificate & registration required for live filing**: requires a qualified digital certificate (Izenpe, FNMT, or Camerfirma) and a registered `LicenciaTBAI` with the competent Diputación Foral.

### TicketBAI XAdES-EPES Signing
- `X509TicketBaiXadesSigner` (`SignerProvider = "x509-xades-epes"`) produces real enveloped XAdES-EPES signatures via `System.Security.Cryptography.Xml` using the hotel's configured PKCS#12 certificate (`CertificatePath`, `CertificatePassword`/`CertificatePasswordEnvVar`), including `SigningTime`, `SigningCertificateV2`, and provincial `SignaturePolicyIdentifier` + `SigPolicyHash`.
- **Signature Policy SHA-256 verification status**:
  - **Araba** (`https://ticketbai.araba.eus/tbai/sinadura/`): verified (`4Vk3uExj7tGn9DyUCPDsV9HRmK6KZfYdRiW3StOjcQA=`).
  - **Gipuzkoa** (`https://www.gipuzkoa.eus/TicketBAI/sinadura`): verified (`4LDJbY5hqHHHX858s9QV1P8yVGzo6H23P/iNRRv+PnQ=`).
  - **Bizkaia** (`https://www.batuz.eus/fitxategiak/batuz/ticketbai/sinadura_elektronikoaren_zehaztapenak_especificaciones_de_la_firma_electronica_v1_0.pdf`): URI verified; SHA-256 hash **unverified** (portal blocks automated PDF download) and overridable via `PolicyHashOverride`.
