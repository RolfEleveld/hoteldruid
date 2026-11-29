# Accounts

The numbers are the chart chosen in [House settings](03-house.md).

## Ledger

**General Ledger** is every posted line. Guest charges, payments, deposits, tax, and expenses land here. A payment code from the desk is on the payment line.

![Ledger](../images/ledger.png)

Do not edit history to correct a price. Post the adjustment.

## Chart

**Chart of Accounts** shows the numbers in use. Changing a number after postings exist splits the history across two codes.

![Chart of accounts](../images/chart.png)

## Tax

**Tax rates** holds the percentages. When the house price is inclusive, the tax is inside the price. The invoice shows a recap. It does not add the tax a second time.

Switzerland uses the Kontenrahmen KMU. Germany can start on DATEV SKR 04. Austria can start on the Einheitskontenrahmen. Each is a chart in Setup. Output tax is one number on that chart, so a German 7 percent and 19 percent both post to 3806 while the bill still shows each rate. A house that wants different numbers uses Custom.

Accommodation in Germany is 7 percent and many extras are 19. Accommodation in Austria is 10 percent and the standard rate is 20. Tax rates can be filled from those two presets. A drink at the standard rate is a product. The local overnight tax is the city-tax amount, not a VAT rate. A room is taxed where the hotel stands, including a bill to a foreign business.

An invoice already takes a number such as 2026-00042. Setup can also number each receipt, as 2026-R-00001. A guest with a VAT number can receive an EN 16931 file from E-invoice. That is the syntax Germany and France share. Italy's FatturaPA and Austria's ebInterface are different files and are not written yet. A private guest keeps the paper invoice. An Austrian cash receipt still has no cash-register signature.

![Taxes](../images/taxes.png)

## Reports

**Reports** is the printed lists: arrivals, in house, departures, and the cashier close. Open the one the shift needs.

![Reports](../images/reports.png)

Next: [Property](14-property.md).
