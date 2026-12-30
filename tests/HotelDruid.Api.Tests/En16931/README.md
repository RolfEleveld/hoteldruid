# EN 16931 CII validation

`EN16931-CII-validation.xslt` is the precompiled Cross Industry Invoice schematron from ConnectingEurope/eInvoicing-EN16931 validation artefacts 1.3.17. Those artefacts are licensed under the European Union Public Licence 1.2. See `LICENSE-EUPL-1.2.txt`.

The API tests run that stylesheet with Saxon-HE 12.5 and xmlresolver 5.2.2. CI downloads both jars beside each other and sets `SAXON_HE_JAR`. The test fails if either jar or Java is missing.
