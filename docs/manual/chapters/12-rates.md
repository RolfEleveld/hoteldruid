# Rates

A price is a tariff plus the dates it applies, for a room and a number of guests.

## Tariffs

1. **Tariffs** → add the plans the house sells.
2. Set the rate unit, the price, the arrival days, and the nights.

![Tariffs](../images/tariffs.png)

A tariff has a rate unit: **Daily**, **Weekly**, or **Monthly**. Daily is the default. The price field follows that unit: price per night, price per week, or price per month.

Arrival days are the weekdays on which the stay may start. Leave every day empty to allow any day. Minimum nights is the shortest stay. Maximum nights is the longest stay. Empty maximum means no maximum. Minimum guests still applies when it is set.

The page shows the rule as a sentence, for example `3 nights, arrival on Tue, daily price`.

When several tariffs assigned to the room match the stay, the highest **Priority** wins. If the priority is equal, the more specific rule wins: an exact length before a range or a minimum, a set arrival-day list before any day, a guest minimum before none. If those are still equal, tariff id order decides.

A Daily tariff prices each night. A Weekly tariff matches only when the nights are a multiple of 7, and the stay costs the number of weeks times the weekly price. A Monthly tariff matches only when departure is arrival plus a whole number of calendar months, and the stay costs the number of months times the monthly price. If the arrival day does not exist in a later month, for example 31 January, the month ends on the last day of that month. A stay that is not whole weeks or whole calendar months does not get that weekly or monthly tariff; the next matching tariff by priority applies.

The extra-person price stays per night for Daily, Weekly, and Monthly. A season adjusts the unit price when the arrival is in the season. The stay charge is posted from the computed total.

This version does not migrate older tariffs. An existing tariff becomes Daily. Open each tariff, set the arrival days, nights, and rate unit the house now sells, and save.

## Which room gets which plan

**Assignment Rules** binds a tariff to rooms. A room with no rule cannot be quoted. [Reservations](06-reservations.md) and [Arrivals](07-arrivals.md) then have no price for that room.

When channel management is on, **Channels** groups rooms into room types and stores offers. An offer uses a Daily tariff that is assigned to every room of the type. Weekly and Monthly tariffs stay on the desk. A channel set names the Daily offers one channel sells. Availability for that set counts free rooms from stays. An incoming channel reservation takes a free room of that offer, or waits on Received when none is free.

![Assignment rules](../images/assignment-rules.png)

## Extras

**Extra Costs** is a charge that is not the room: breakfast, a cot, parking, and the dates it can be sold. Posting one onto a stay is [In house](08-inhouse.md).

![Extra costs](../images/extra-costs.png)

Next: [Accounts](13-accounts.md).
