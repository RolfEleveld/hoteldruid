# House settings

Do this once, before the first real guest. Open **Setup**.

![Setup](../images/setup.png)

| Setting | Where | If it is left wrong |
| --- | --- | --- |
| Hotel name | Setup | Letters and the desk title use another name. |
| Currency | Setup | Every amount is in the wrong currency. |
| Timezone | Setup | The business day and the times on screen follow another clock. Blank uses the computer that runs the hotel. |
| Chart of accounts | Setup | Ledger numbers will not match the accountant. Do not change the chart after money has been posted. |
| Guest registration | Setup | [Night audit](10-night.md) checks the fields that standard requires. The printed card is the letter in [Letters](15-letters.md). The card shows gender, date of birth, nationality, and the identity-document number, and leaves a line for the clerk to sign that those were compared with the document. Germany keeps that card for one year after departure. Austria keeps it for seven years. The date is printed at the bottom. Spain marks the Spanish registration letter for check-in. The wording stays editable. Any letter can be marked the same way. |
| Inbox automation | Setup | On: a complete Incoming booking from an outside request can be confirmed when the inbox is processed. Off: it waits on [Received](06-reservations.md). |
| Channel management | Setup, then Channels | Off: the hotel refuses channel work. On: the local agent can run. Room types, offers, channel sets, availability, and incoming reservations are set on Channels. Home then shows Channel bookings, with a configurable count per activated channel. A conflict waits on Received. Real OTA connectors come later. |
| Tariffs and assignment rules | [Rates](12-rates.md) | A room with no rule has no price. An arrival then has no tariff. |
| Tax rates | [Accounts](13-accounts.md) | Inclusive prices already contain the tax. The bill shows the recap and does not add the tax again. |
| Letters | [Letters](15-letters.md) | The desk language does not change the letter. The wording in the file is what prints. |
| Clerk name | [People](16-people.md) | Ledger lines have no name. |
| Backup folder | [Deploy](01-deploy.md) | There is no nightly copy. |
| Language model | Setup, or [Deploy](01-deploy.md) | The question bar is hidden until this is turned on. The model program stays outside the hotel data folder. |
| Cash register | [Cash](11-cash.md) | Takings are not tied to a drawer. |

The data folder shown on Setup is read-only here. `HOTELDRUID_DATAROOT` chooses it before the program starts.

The screen language is **Settings**, not Setup. English, Spanish, Italian, and German. It changes the menus, and it chooses the invoice and receipt wording. In German the invoice is the Rechnung.

![Settings](../images/settings.png)

Next: [The desk](04-desk.md).
