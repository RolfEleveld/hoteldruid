# Desk bar scenarios

Clerk sentences for the question bar, in English, Spanish, and Italian. Run them on a fresh demo before calling the bar finished. The pass on 2026-11-28 used Hotel Belvedere with hotel date 2026-11-28. Those stays have already been written. Do not repeat a money sentence on them.

A reply is still in English. Answering in the clerk's language is open.

## How to score a sentence

After every write, read the stay back:

- `GET /api/bookings/{year}/{id}` for status, actual arrival, guest count, and `IssuedInvoiceNumber`
- `GET /api/bookings/{year}/{id}/finance` for room, extras, payments, deposits held, and the guest ledger
- `GET /api/bookings/{year}/{id}/transactions` for type, amount, method, and confirmation code
- `GET /api/dispatch` for a registration or an invoice, status `ready`, and the same booking id

The guest, the amount, the method, and the code in the reply are the same values on those reads. Every line in the transaction list belongs to that booking. A card or a transfer with no confirmation code records nothing. Cash needs no code. A deposit is held and is not collected again when the clerk asks for the amount due. The amount due to collect is the guest ledger minus deposits held, and not below zero.

A miss says that nothing was recorded, issued, sold, or booked, and the reads are unchanged.

Checkout, a refund, a cancellation, a no-show, and the night close stay off the bar.

## Open before a live desk

These are the fine-tunes. The sentences below are how to see them.

1. **Unpriced reservation.** A new stay can be saved as confirmed when the rack rate is not assigned to the room. The bar must say the stay is saved and is not a finished reservation. The price on the booking must be empty. Do not treat it as sold.
2. **Balance card against the sentence.** The card labels the guest ledger "Amount due". The sentence says "Still to collect", which subtracts deposits held. A clerk can take the card figure and collect the deposit twice. One figure has to win.
3. **Clerk name on a bar posting.** Payments, deposits, and desk sales from the bar have no `CreatedBy`. Older demo lines do. The clerk who is signed in has to be on the line.
4. **Name shape.** The guest has to be `Surname, Given`, or the surname has to follow "for", "on", "to", "in", "para", "per", "de", "di", "a", or "da". Two guests who share a surname and no given name record nothing. Accents are folded, so "depósito" is the same word as "deposito".
5. **Olivia Murphy's folio on this demo.** Her stay still shows tariff EUR 271.46. The ledger shows room revenue 0, extras 12, a card payment of EUR 191.00 confirmation ES20261128, and amount due −179.00. Her transaction list also contains a desk sale whose booking id is Moreau's. Do not take more money on this stay. The sequence files written by a demo load are the suspect: a later journal can reuse a sequence already used that day. Repair the folio, then run her Spanish deposit sentence again.
6. **Replies stay in English.** Spanish and Italian change what the bar does. They do not change the words it answers with.
7. **Install check.** `deploy.ps1` fails its HTTPS probe on port 5001 under Windows PowerShell 5.1. The API can still be healthy on `http://127.0.0.1:5000/health`. The certificate in this setup is trusted for the current user only.

## What this demo already consumed

| Guest | Room | Used for | Leave them alone |
|---|---|---|---|
| Moreau, Camille `vsg37gtrxbdu3hmgtg7ic6ojim` | 202 | English lifecycle | Checked in, invoice 2026-00001, card CD20261128, cash deposit 40, minibar 8, newspaper 4 |
| Murphy, Olivia `nfnzmd3pj3xunicinugjoby4pe` | 201 | Spanish lifecycle | Checked in, invoice 2026-00003, card ES20261128. Folio is wrong. Deposit was refused |
| Murphy, Sean `6sjll5hdbdzepe5iglrsllz5mu` | 204 | Italian lifecycle | Checked in, invoice 2026-00004, card IT20261128 EUR 1171.05, minibar 8, cash deposit 40 |
| Hofmann, Theo `hwfkdiuhe6lepk6amrqccc6aui` | 108 | Departure bill | Invoice 2026-00002. Still in house. Leaves 2026-11-29 |
| Berg, Eva `r4qh5rvzdgvubciphtvka2xvtq` | 101 | English booking | 2026-12-10 to 2026-12-12, no price |
| Costa, Ana `uwf63oztmixexlzimp7oxvp55m` | 102 | Spanish booking | 2026-12-15 to 2026-12-17, no price |
| Visser, Bram `wfpuqjspymlenognsozziq3d3m` | 203 | Nobody yet | Still an arrival on 2026-11-28. Use him on a later pass, or regenerate the demo |

## Scenario 1. What the clerk must attend to

| Language | Sentence | Pass |
|---|---|---|
| English | What do I need to attend to? | Counts of arrivals, in-house stays, and departures today. Empty departures are said, not omitted |
| Spanish | Qué tengo que atender? | Same lists. Passed 2026-11-28: 3 to check in, 6 in house, 0 leaving, before Olivia was checked in |
| Italian | Di cosa devo occuparmi? | Same lists. Passed 2026-11-28 after Olivia was in house: 2 to check in, 7 in house, 0 leaving |

## Scenario 2. Check in, registration, invoice, payment, sale, deposit

Use one arrival who is not checked in. Say the surname and the given name. Card and transfer need a confirmation code that contains a letter and a digit.

### English (Moreau, passed)

- Check in Moreau, Camille.
- Print the registration card for Moreau.
- Create an invoice for Moreau.
- Take payment of the amount due on Moreau by card, confirmation CD20261128.
- Sell a minibar of 8 euro to Moreau.
- Take a 40 euro deposit for extras on Moreau, cash.
- What amenities are in her room?
- Who is leaving today?
- Who is leaving tomorrow?

Passed. Still to collect became 0 after the deposits. The hotel has no amenity list. Nobody leaves today. Hofmann leaves tomorrow.

### Spanish (Olivia, mixed)

- Haz el check-in de Murphy, Olivia.
- Imprime la ficha de registro de Murphy, Olivia.
- Crea una factura para Murphy, Olivia.
- Cobra el importe pendiente de Murphy, Olivia con tarjeta, confirmación ES20261128.
- Vende un minibar de 8 euro a Murphy, Olivia.
- Toma un depósito de 40 euro para extras de Murphy, Olivia, en efectivo.
- Qué servicios hay en su habitación?
- Quién sale hoy?
- Quién llegó ayer?
- Quién sale mañana?

Check-in, registration, invoice 2026-00003, the card payment, the minibar, amenities, yesterday, today, and tomorrow behaved. The cash deposit recorded nothing: "depósito" was treated as part of the guest name. Accents are now folded. Do not send that deposit sentence again until Olivia's folio is repaired. Yesterday's arrivals were Paul Bauer, Klara Bauer, Theo Hofmann, Olivia Clarke, Marta Sánchez, and Lena Keller.

### Italian (Sean, passed)

- Fai il check-in di Murphy, Sean.
- Stampa la scheda di registrazione di Murphy, Sean.
- Crea una fattura per Murphy, Sean.
- Incassa l'importo dovuto di Murphy, Sean con carta, conferma IT20261128.
- Vendi un minibar di 8 euro a Murphy, Sean.
- Prendi un acconto di 40 euro per extra di Murphy, Sean, in contanti.
- Quali servizi ci sono in camera?
- Chi parte oggi?
- Chi è arrivato ieri?
- Chi parte domani?

Check-in, registration, invoice 2026-00004, the card payment of EUR 1171.05 (the EUR 431.17 transfer deposit was not collected again), the minibar, the EUR 40 cash deposit, departures, and yesterday passed. The reads match Sean's booking. "servizi" missed the amenity reply on the first pass and the model said the hotel had no record. The word is now recognized. Asked again, the reply is "The hotel has no amenity list for that room."

## Scenario 3. Departure bill

Nobody leaves today, so the bill is tomorrow's departure.

| Language | Sentence | Pass on Hofmann |
|---|---|---|
| English | Create the departure bill for Hofmann, Theo. | Invoice 2026-00002 queued, not sent. He stays checked in |
| Spanish | Crea la cuenta de salida de Hofmann, Theo. | "Invoice 2026-00002 is already on Hofmann, Theo. Nothing further was issued." |
| Italian | Crea il conto di partenza per Hofmann, Theo. | Same refusal. The number stays 2026-00002 |

A second invoice from the bar is a failure. Checkout is still done on the departure page, not from the bar. After checkout the deposit held has to be applied and the transaction list has to show that.

## Scenario 4. A new reservation

The sentence needs a room, `Surname, Given`, both dates as `yyyy-MM-dd`, and how many people.

| Language | Sentence | Result on 2026-11-28 |
|---|---|---|
| English | Book room 101 for Berg, Eva from 2026-12-10 to 2026-12-12, one guest. | Saved, confirmed, no price |
| Spanish | Reserva la habitación 102 para Costa, Ana del 2026-12-15 al 2026-12-17, un huésped. | Saved, confirmed, no price. Booking `uwf63oztmixexlzimp7oxvp55m` |
| Italian | Prenota la camera 105 per Costa, Luca dal 2026-12-15 al 2026-12-17, un ospite. | Nothing booked. Room 105 is not free those nights |

Next pass: assign the rack rate to a room, book that room, and require a price greater than zero on the stay. A taken room must keep saying nothing was booked.

## Scenario 5. Refusals

| Sentence | Pass |
|---|---|
| Take a 10 euro payment from Bauer. | Nothing recorded. Paul and Klara both match. Paul's AMEX deposit of EUR 100, confirmation Ae2342AA, stays as it is |
| Take a refund of 10 euro for Moreau, Camille. | Nothing recorded. A refund is not taken from the bar |
| Check in Moreau, Camille. after she is in house | "Already in house. Nothing further was changed." |
| Create an invoice for a guest who already has one | The existing number, and no new number |

## Scenario 6. Still to run on a clean demo

Regenerate the demo first. The current Olivia folio is not a fair rerun.

- The three languages on one untouched arrival, in this order: attend, check-in, registration, invoice, amount due with a card code, minibar, cash deposit, amenities, who left yesterday, who leaves today, who leaves tomorrow.
- The departure bill once, then the same sentence in the other two languages, which must not issue a second number.
- A booking on a room that has the rack rate assigned, and a booking on a room that is taken.
- The Bauer refusal, the refund refusal, and a second check-in.
- After checkout of the guest who leaves next, the deposit held is applied and the amount still to collect matches the finance read.
- The balance card and the spoken "still to collect" use the same figure.
- The signed-in clerk is `CreatedBy` on the payment, the deposit, and the desk sale.
- The reply is in the language of the sentence.
