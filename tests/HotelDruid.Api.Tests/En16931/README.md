# EN 16931 CII validation

`EN16931-CII-validation.xslt` is the precompiled Cross Industry Invoice schematron from ConnectingEurope/eInvoicing-EN16931 validation artefacts 1.3.17. Those artefacts are licensed under the European Union Public Licence 1.2. See `LICENSE-EUPL-1.2.txt`.

The API tests run that stylesheet with Saxon-HE. CI downloads the Saxon-HE jar and sets `SAXON_HE_JAR`. The test fails if the jar or Java is missing.
