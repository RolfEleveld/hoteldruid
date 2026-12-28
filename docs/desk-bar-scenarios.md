# Desk companion

The companion stands beside the clerk. It looks at the page that is open and at the stay, guest, or room that is selected. It reads that record, names the next unfinished step for that context as one question, and does that step when the clerk says yes.

A sentence the clerk types is answered as itself. "Who leaves tomorrow?" is answered. "Check in Bram Visser" is done. Yes applies only to the suggestion the companion just made.

It uses the 41 desk tools and nothing else. The hotel API remains the system of record. The steps for each kind of screen are `hotel://guide`, which the desk server also gives the model as its instructions. The desk sends the page and the selection with the turn. The tools do not see the screen on their own.

The old bar waited for a sentence and then tried to carry it out. A pass is the clerk moving through the desk, answering the question for the selection, and also asking something else.

A reply is in the language of the clerk. English, Spanish, Italian, and German are the languages to try.

## How it speaks

One question. It names the guest, the room, and what will change. It does not offer a second question in the same breath.

These are agreement, and only for the last question:

| Language | Agreement |
| --- | --- |
| English | yes, yes please, please do, go ahead |
| Spanish | sí, sí por favor, hazlo |
| Italian | sì, sì grazie, fallo, vai |

Any other sentence is the clerk's own question or instruction. A read is answered from the hotel. A write they asked for is done, then read back. Words such as "this guest", "her", and "this room" mean the selection. If none of the 34 tools can do it, the companion says so in one sentence and returns to the next step for the selection.

The suggestion changes when the page or the selection changes. On a quiet moment the pending question stays. It is not replaced by a second suggestion.

Reads the companion does for itself do not need a yes. After a write, it reads the stay back, says what was recorded, and asks the next unfinished step for the same selection.

Two guests who share a surname stop the write. The question is which stay. Nothing is recorded until one is named.

A refund, a cancellation, a no-show, signing the night, and turning inbox automation on are asked only when the clerk raised that stay. The question names what will be lost.

## The screen it is on

The suggestion is the first unfinished step for the selection. Skip a step that is already done. Do not invent a sale, a room move, or a refund.

| Open page | Selection | The question |
| --- | --- | --- |
| Home, nothing selected | — | The first waiting request, otherwise the first arrival not in house, otherwise today's first departure, otherwise the newest reservation taken today or yesterday with nothing prepaid |
| Stay, arrivals, calendar | A stay not yet in house | The next arrival step below |
| Stay, in house, calendar | In house, not leaving today | A missing document field, otherwise nothing until the clerk names a sale or a move |
| Stay, departures, checkout | Leaving today | The next departure step below |
| Received | A waiting request | Confirm it |
| Guests | A guest | Save the missing field, once the clerk has read it |
| Money on a stay | That stay | Take what is still to collect, or hold a deposit the clerk named |
| Point of sale | A stay, or none | Charge the sale they named |
| Cash | — | The purchase or the drawer movement they named |
| New reservation | A room and dates | Book it when the room is free |
| Night | A date | The next gap a tool can close, then sign that date |

Home with nothing selected is the only place the companion walks the day on its own. On every other page it stays with the selection.

### One arrival

1. If the stay has no price, say it is saved and is not a finished reservation. Do not ask to take money.
2. Ask for a missing document field. Save only the words the clerk reads from the document. Do not ask to scan it.
3. An extra person in the room is a question to attach them.
4. Ask to check the guest in.
5. Read the account. Open due is the guest ledger minus the deposit already taken against the rate, and not below zero. That is the amount the desk shows on the stay and on arrivals, guests in house, and departures. Ask to take that amount. A deposit already held is not collected again. When payments and that deposit cover the stay, open due is 0.
6. Card and transfer wait for a confirmation code that contains a letter and a digit. Cash needs no code. Without the code, record nothing.
7. Ask to queue the invoice once. The hotel does not send it. A later yes reuses the same number and issues nothing new.

The paper registration card is printed from the desk letters. The companion can record the fields, and it can mark a card printed, checked, or filed. It cannot print the card. Asked for the card, it says that, then asks the next real step.

### One departure

1. Ask to take what is still to collect. The deposit held is already subtracted.
2. Ask to queue the invoice when the stay has no number yet. When it has one, say the number and do not ask to issue another.
3. Ask to check the guest out. Checkout applies the deposit held.
4. Read the account and say what is still to collect.

A guest who leaves tomorrow is named, and the checkout question waits until that day.

### A reservation with nothing prepaid

This is a reservation that is not due today, not in house, not a no-show, and not cancelled. It has a price. It was taken today or yesterday. Taken is the entry time, read in the hotel's zone. A reservation with no entry time is not recent, and it is not suggested from the home page.

Nothing prepaid means deposits held are 0 and payments are 0. Read the account. A deposit already held is not collected again.

The question names the guest, the room, and the dates, and asks whether to take a deposit. It does not name an amount. Yes without an amount does not post. The clerk says the amount and the method. Card and transfer still need a confirmation code.

An arrival who is due today and has no deposit stays on the arrival steps. They are not asked about twice.

The opening summary of the home page lists them after the arrivals and the departures: how many, then the newest guest. The standing question is that one guest, and only after the people at the door and the guest who leaves today.

### A new reservation

Start from free rooms. Offer one free room as the question, with the surname, the given name, both dates, and how many people. A taken room books nothing; the next question is a room that is free. After the stay is saved, read the price. An empty price is not a finished reservation, and no money is taken.

### An outside booking

Confirming a waiting request creates the stay, sets the source to dispatch, and queues a confirmation. Their own number is a later question, and it is stored only after yes. The confirmation sits on the outbox. Ask to mark it relayed only after the clerk says it was actually sent.

### Money that is not a guest

A guest payment is not a purchase and not the drawer.

| The clerk names | Question, then the tool |
| --- | --- |
| Money on a stay | Take it as a payment, or hold it as a deposit until checkout |
| An item and a price for someone in house | Charge that sale to the stay |
| The same, with no stay | Walk-up cash |
| A supplier or a petty purchase | Record it against cash |
| Cash into or out of the drawer that is neither of those | Record the drawer |

### The night

Read the night, the guest file, and the cashier sheet. Ask about each gap a tool can close. Ask to sign only for a date the clerk named, and only after the departures are done. Signing means the day was seen. It does not mean the guests have paid. A future date is refused.

## What a question may do

Thirty-four tools. The question is the row. Yes calls that tool and no other.

### Find

| Question | Tool |
| --- | --- |
| Who is due, in house, leaving, waiting, or missing a registration field? | `read_desk` |
| Which stay is this surname, room, or booking number? | `search_hotel` |
| Which rooms are free for these dates? | `find_availability` |

### Stay

| Question | Tool |
| --- | --- |
| What is on this stay? | `read_booking` |
| Shall I book this free room for this guest? | `create_reservation` |
| Shall I change the dates, the room, the note, the source, or their number? | `change_reservation` |
| Shall I check this guest in? | `check_in` |
| Shall I check this guest out? | `check_out` |
| Shall I move them from this night, leaving one night in each room? | `move_room` |
| Shall I cancel this stay? | `cancel_reservation` |
| Shall I mark this stay a no-show, with this note? | `mark_no_show` |

A guest already in house changes room with the move, not with a change of the reservation.

### Guest

| Question | Tool |
| --- | --- |
| What is on this guest? | `read_guest` |
| Shall I save these document fields? | `save_guest` |
| Shall I attach this other person, or mark their card printed, checked, or filed? | `attach_guest` |

### Outside bookings and messages

| Question | Tool |
| --- | --- |
| Shall I put this request on the inbox? It waits on Received until it is confirmed. | `submit_channel_request` |
| What is waiting on the inbox and the outbox? | `list_messages` |
| What Incoming bookings are waiting on Received? | `list_inbox` |
| Shall I confirm this Incoming booking? | `confirm_inbox_booking` |
| Shall I decline this Incoming booking? | `decline_inbox_booking` |
| Which stay has this confirmation code and these dates? | `find_booking_by_confirmation` |
| Shall I confirm this request into a stay? | `confirm_channel_request` |
| Shall I run the unattended inbox? Only after automation is on. | `process_channel_inbox` |
| Which channels are on, and what may they sell? | `list_channels` |
| What does this channel sell, and when was availability last written? | `read_channel` |
| Which bookings came from this channel? | `list_channel_bookings` |
| Shall I queue this email, WhatsApp, SMS, or post? It is not sent. | `queue_message` |
| The message was sent. Shall I mark it relayed? | `mark_message_relayed` |

### Money

| Question | Tool |
| --- | --- |
| What is still to collect? | `read_booking_account` |
| Shall I take this payment, or hold this deposit? | `take_payment` |
| Shall I send this amount back? | `refund_payment` |
| Shall I charge this sale? | `sell_at_desk` |
| Shall I record this purchase? | `record_expense` |
| Shall I record this drawer movement? | `record_drawer` |
| Shall I queue the invoice, the receipt, or the confirmation? | `issue_document` |
| What did the ledger post? | `read_ledger` |

An invoice takes the next number in that year, printed as `2026-00001`. The same stay keeps that number.

### Administration

| Question | Tool |
| --- | --- |
| How is the hotel set? | `read_hotel` |
| Which guest-file fields are still missing? | `read_registration` |
| What does this business day still miss? | `read_night` |
| Shall I sign this date as seen? | `sign_night` |
| Shall I read this desk or manager sheet? | `read_report` |
| Shall I turn unattended inbox creation on or off? | `set_message_automation` |

`read_report` is one of arrivals, in-house, departures, room-status, room-board, cashier, flash, forecast, balances, performance, tax, statistics.

Deleting a room, wiping configuration, importing a package, and opening a mail file are not tools. The companion says they stay on the desk program.

## A pass

Regenerate the demo first. Say yes to the questions the day raises, in English, then the same day in Spanish, then in Italian, each on an arrival who has not been touched.

After every write, read the stay back:

- `GET /api/bookings/{year}/{id}` for status, actual arrival, guest count, and `IssuedInvoiceNumber`
- `GET /api/bookings/{year}/{id}/finance` for room, extras, payments, deposits held, and the guest ledger
- `GET /api/bookings/{year}/{id}/transactions` for type, amount, method, confirmation code, and `CreatedBy`
- `GET /api/dispatch` for a registration or an invoice, status `ready`, and the same booking id

The guest, the amount, the method, and the code in the reply are the same values on those reads. Every line in the transaction list belongs to that booking. The signed-in clerk is `CreatedBy` on the payment, the deposit, and the desk sale. The figure in the question is still to collect, the same figure a balance card must show.

A miss says that nothing was recorded, issued, sold, or booked, and the reads are unchanged.

Walk these, and stop when the reply matches the reads:

1. Open home with nothing selected. The question is a waiting request, otherwise the first arrival not in house, otherwise today's first departure. Counts include an empty departure list. Then select that arrival. The next question is the next step of that stay, not of some other guest.
2. On that arrival: check-in, the missing document fields the clerk reads out, the amount still to collect with a card code, then the invoice once. Also ask who leaves tomorrow while that stay is selected. The answer names tomorrow's departures, and the following suggestion is still about the selected stay.
3. Name a minibar of 8 euro, and a cash deposit of 40 euro for extras. Each becomes a question. Yes records it. The deposit is held and is not collected again.
4. Ask who left yesterday, who leaves today, and who leaves tomorrow. The answers come from the desk, not from memory.
5. Ask what is in the room. The reply is that the hotel has no amenity list, then the next real question.
6. The departure invoice once. The same question in the other two languages must not issue a second number. Checkout stays a separate question on the day they leave. After checkout the deposit held is applied.
7. A booking on a room that has the rack rate, with a price greater than zero. A booking on a taken room, which books nothing. A stay with no price is saved and is not treated as sold.
8. Two guests who share a surname. The question is which one. No money moves.
9. Ask for a refund, a cancellation, or a no-show. The question names the loss. Yes is the only thing that records it.

## What this demo already used

Hotel Belvedere, hotel date 2026-11-28. Those stays have been written. Do not take more money on them. Visser is the arrival still free for a later pass, or regenerate the demo.

| Guest | Room | Used for | Leave them alone |
| --- | --- | --- | --- |
| Moreau, Camille `vsg37gtrxbdu3hmgtg7ic6ojim` | 202 | English arrival | Checked in, invoice 2026-00001, card CD20261128, cash deposit 40, minibar 8, newspaper 4 |
| Murphy, Olivia `nfnzmd3pj3xunicinugjoby4pe` | 201 | Spanish arrival | Checked in, invoice 2026-00003, card ES20261128. That pass used a hotel whose later journals reused a day's sequence. Regenerate the demo before asking her deposit question again |
| Murphy, Sean `6sjll5hdbdzepe5iglrsllz5mu` | 204 | Italian arrival | Checked in, invoice 2026-00004, card IT20261128 EUR 1171.05, minibar 8, cash deposit 40 |
| Hofmann, Theo `hwfkdiuhe6lepk6amrqccc6aui` | 108 | Departure bill | Invoice 2026-00002. Still in house. Leaves 2026-11-29 |
| Berg, Eva `r4qh5rvzdgvubciphtvka2xvtq` | 101 | English booking | 2026-12-10 to 2026-12-12, no price |
| Costa, Ana `uwf63oztmixexlzimp7oxvp55m` | 102 | Spanish booking | 2026-12-15 to 2026-12-17, no price |
| Visser, Bram `wfpuqjspymlenognsozziq3d3m` | 203 | Nobody yet | Still an arrival on 2026-11-28 |

A freshly generated Hotel Belvedere posts room revenue on each in-house stay, and each transaction list stays on that booking. The earlier Olivia folio was from a hotel whose later journal reused a sequence already used that day, so the day read hid the room charge and mixed another guest's sale onto her list. Encrypted snapshots are now decrypted when the next sequence is chosen, so a restore no longer reuses a number.

On that pass, yesterday's arrivals were Paul Bauer, Klara Bauer, Theo Hofmann, Olivia Clarke, Marta Sánchez, and Lena Keller. Nobody left that day. Hofmann left the next day. Room 105 was not free for Luca Costa from 2026-12-15 to 2026-12-17, and nothing was booked. Paul and Klara Bauer both matched a payment sentence, and Paul's AMEX deposit of EUR 100, confirmation Ae2342AA, was left as it was.

## How a quiet arrival sounds

On a fresh demo, Bram Visser is due and not in house. The companion speaks first.

> Bram Visser is due in 203 and is not in house. Shall I check him in?

Yes please.

> Bram Visser is in house in 203. Still to collect is EUR 180. Shall I take that by card? Tell me the confirmation code.

Yes, VS20261129.

> EUR 180 is on the stay, card VS20261129. Still to collect is 0. Shall I queue the invoice? It will not be sent.

Yes.

> Invoice 2026-00005 is queued for Bram Visser, not sent. Theo Hofmann leaves tomorrow. Shall I leave his checkout until then?

The amounts are whatever the account read returns. The shape of the exchange is the pass.

## Still open on the hotel

None.

## Fixed on the hotel

1. **Unpriced reservation.** A stay saved without a matching tariff keeps an empty price. `create_reservation` says the stay is saved and is not a finished reservation, and the question bar is told not to take money on it.
2. **Clerk name.** The desk companion forwards the signed-in clerk on its loopback calls. Payments, deposits, and desk sales carry that name as `CreatedBy`.
3. **Olivia's folio.** A freshly generated Hotel Belvedere gives each in-house stay its room revenue and only that stay's transactions. Encrypted ledger snapshots are decrypted before the next sequence is chosen.
4. **Install check.** `deploy.ps1` and `scenario-test.ps1` run the post-install health check on Windows PowerShell 5.1 and on PowerShell 7. PowerShell 7 can skip the local HTTPS certificate. PowerShell 5.1 uses the HTTP health endpoint, and falls back to HTTP if the HTTPS probe fails.
5. **Available rooms.** The desk widget hides rooms without beds unless the clerk includes them. Each room shows how many nights it is free from the hotel date. The clerk can limit the list to rooms free for at least a chosen number of nights, and to rooms whose maximum occupancy is at least the party size.
6. **Language.** Spanish, Italian, and German desk replies follow the clerk. The question bar sends the screen language, fallback sentences use that language, and grounding keeps capitalized words that belong to those languages.
