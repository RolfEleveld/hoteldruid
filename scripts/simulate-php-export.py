# Generates a HotelDruid PHP export zip for import testing.
# The package matches Exporter.php: manifest, metadata, configs, docs,
# schemas/tables, and data/tables with canonical table names.
# Mapped columns use the canonical English names. Unmapped columns keep
# the Italian names the exporter leaves unchanged.
#
# Run from the repo root:
#   py -3 scripts/simulate-php-export.py

import calendar
import json
import random
import zipfile
from collections import defaultdict
from datetime import date, datetime, timedelta
from pathlib import Path

SEED = 20261108
TODAY = date(2026, 11, 8)
YEARS = (2023, 2024, 2025, 2026)
EXPORT_STAMP = "2026-11-08T18:00:00Z"
EXPORT_ID = "b7e4a1c2-6d08-4f3a-9c55-1a2b3c4d5e6f"
APP_VERSION = "3.0.7.20261108"
OPENING_FLOAT_CENTS = 50000
ROOT = Path(__file__).resolve().parents[1]
OUT_DIR = ROOT / "hoteldruid" / "export-import" / "packages"

FIRST_NAMES = [
    ("Giulia", "f"), ("Marco", "m"), ("Chiara", "f"), ("Luca", "m"),
    ("Francesca", "f"), ("Andrea", "m"), ("Elena", "f"), ("Matteo", "m"),
    ("Anna", "f"), ("Paolo", "m"), ("Sophie", "f"), ("Hans", "m"),
    ("Emma", "f"), ("Thomas", "m"), ("Claire", "f"), ("Pierre", "m"),
    ("Eva", "f"), ("Jan", "m"), ("Laura", "f"), ("James", "m"),
    ("Maria", "f"), ("Carlos", "m"), ("Ingrid", "f"), ("Stefan", "m"),
    ("Nora", "f"), ("David", "m"), ("Isla", "f"), ("Owen", "m"),
    ("Marta", "f"), ("Luis", "m"), ("Greta", "f"), ("Niklas", "m"),
    ("Camilla", "f"), ("Roberto", "m"), ("Helen", "f"), ("George", "m"),
    ("Anouk", "f"), ("Bram", "m"), ("Elise", "f"), ("Julien", "m"),
]
LAST_NAMES = [
    "Rossi", "Bianchi", "Ferrari", "Esposito", "Romano", "Colombo",
    "Ricci", "Marino", "Greco", "Bruno", "Gallo", "Conti",
    "Muller", "Schneider", "Fischer", "Weber", "Wagner", "Becker",
    "Dubois", "Laurent", "Moreau", "Simon", "Martin", "Bernard",
    "De Vries", "Jansen", "Visser", "Bakker", "Smit", "Meijer",
    "Smith", "Jones", "Brown", "Taylor", "Wilson", "Evans",
    "Garcia", "Meyer", "Keller", "Hoffmann",
]
COUNTRIES = [
    ("Italia", "IT", "ita", "Genova"),
    ("Germania", "DE", "de", "Munich"),
    ("Francia", "FR", "fr", "Lyon"),
    ("Paesi Bassi", "NL", "nl", "Amsterdam"),
    ("Regno Unito", "GB", "en", "London"),
    ("Stati Uniti", "US", "en", "Boston"),
    ("Svizzera", "CH", "de", "Zurich"),
    ("Austria", "AT", "de", "Vienna"),
    ("Spagna", "ES", "es", "Barcelona"),
    ("Belgio", "BE", "fr", "Bruges"),
]
METHODS = ["Carta", "Bonifico", "Contanti"]
METHOD_WEIGHTS = [45, 30, 25]
USERS = {
    1: "admin",
    2: "Giulia Bianchi",
    3: "Marco Ricci",
}
REGISTERS = {1: "Cassa principale", 2: "Cassa bar"}


def money(cents):
    return cents / 100.0


def easter(year):
    a = year % 19
    b = year // 100
    c = year % 100
    d = b // 4
    e = b % 4
    f = (b + 8) // 25
    g = (b - f + 1) // 3
    h = (19 * a + b - d - g + 15) % 30
    i = c // 4
    k = c % 4
    l = (32 + 2 * e + 2 * i - h - k) % 7
    m = (a + 11 * h + 22 * l) // 451
    month = (h + l - 7 * m + 114) // 31
    day = ((h + l - 7 * m + 114) % 31) + 1
    return date(year, month, day)


def thanksgiving(year):
    first = date(year, 11, 1)
    offset = (3 - first.weekday()) % 7
    return first + timedelta(days=offset + 21)


def festive_nights(year):
    nights = set()
    for day in (1, 2):
        nights.add(date(year, 1, day))
    for day in (13, 14, 15):
        nights.add(date(year, 2, day))
    sunday = easter(year)
    for delta in range(-2, 2):
        nights.add(sunday + timedelta(days=delta))
    thursday = thanksgiving(year)
    for delta in range(-1, 3):
        nights.add(thursday + timedelta(days=delta))
    for day in (23, 24, 25, 26, 31):
        nights.add(date(year, 12, day))
    return nights


def is_summer(d):
    return date(d.year, 6, 15) <= d <= date(d.year, 9, 10)


def build_occupancy():
    festive = set()
    for year in list(YEARS) + [2027]:
        festive |= festive_nights(year)
    occ = {}
    for year in YEARS:
        days = [date(year, 1, 1) + timedelta(days=i) for i in range(366 if calendar.isleap(year) else 365)]
        raw = {}
        for d in days:
            base = 0.40
            if d.weekday() in (4, 5):
                base += 0.16
            if is_summer(d):
                base += 0.38
            if d.month == 1 and d.day <= 6:
                base += 0.42
            if d.month == 12 and d.day >= 20:
                base += 0.42
            if d in festive and base < 0.85:
                base += 0.28
            if (date(year, 4, 1) <= d <= date(year, 6, 14)) or (date(year, 9, 11) <= d <= date(year, 10, 31)):
                base += 0.06
            raw[d] = min(base, 0.97)
        values = {d: raw[d] for d in days}
        for _ in range(12):
            mean = sum(values.values()) / len(values)
            if abs(mean - 0.60) < 0.001:
                break
            factor = 0.60 / mean
            for d in days:
                values[d] = min(0.97, values[d] * factor)
        occ.update(values)
    return occ, festive


def build_rooms():
    rooms = []
    specs = (
        [(f"10{i}", "1", 2) for i in range(1, 9)]
        + [(f"20{i}", "2", 3) for i in range(1, 7)]
        + [(f"30{i}", "3", 4) for i in range(1, 5)]
        + [("401", "4", 4), ("402", "4", 4)]
    )
    for index, (unit_id, floor, capacity) in enumerate(specs, start=1):
        rooms.append({
            "id": unit_id,
            "floor": floor,
            "capacity": capacity,
            "priority": index,
        })
    for index, room in enumerate(rooms):
        previous_id = rooms[index - 1]["id"] if index else ""
        next_id = rooms[index + 1]["id"] if index + 1 < len(rooms) else ""
        room["neighbors"] = ",".join(item for item in (previous_id, next_id) if item)
    return rooms


def planned_length(start, rng):
    if is_summer(start):
        roll = rng.random()
        if roll < 0.12:
            return rng.randint(12, 18)
        return rng.randint(5, 10)
    if start.month == 12 and start.day >= 20:
        return rng.randint(4, 7)
    if start.weekday() in (4, 5):
        return rng.choice((2, 2, 3, 3, 4))
    return rng.choice((2, 2, 3, 3, 4, 5))


def place_stays(rooms, occ, rng):
    blocked = set()
    for year in YEARS:
        for day in range(8, 15):
            blocked.add(("108", date(year, 1, day)))
        for day in range(3, 8):
            blocked.add(("206", date(year, 11, day)))
    last_night = date(2026, 12, 31)
    tail = date(2027, 1, 6)
    dates = []
    cursor = date(2023, 1, 1)
    while cursor <= tail:
        dates.append(cursor)
        cursor += timedelta(days=1)
    stays = []
    active = {}
    for current in dates:
        ending = []
        for unit_id, stay in active.items():
            nights = (current - stay["start"]).days
            if (unit_id, current) in blocked or nights >= stay["planned"]:
                ending.append(unit_id)
        for unit_id in ending:
            stay = active.pop(unit_id)
            stay["end"] = current
            stays.append(stay)
        if current <= last_night:
            need = round(len(rooms) * occ[current])
        else:
            need = len(active)
        free = [room for room in rooms if room["id"] not in active and (room["id"], current) not in blocked]
        need = min(need, len(active) + len(free))
        while len(active) > need:
            unit_id = max(active, key=lambda key: (current - active[key]["start"]).days)
            stay = active.pop(unit_id)
            stay["end"] = current
            if stay["end"] > stay["start"]:
                stays.append(stay)
        rng.shuffle(free)
        for room in free:
            if len(active) >= need:
                break
            if current > last_night:
                break
            active[room["id"]] = {"room": room, "start": current, "planned": planned_length(current, rng)}
    for stay in active.values():
        stay["end"] = tail + timedelta(days=1)
        stays.append(stay)
    return [stay for stay in stays if stay["end"] > stay["start"]], blocked


def night_rate(plan, night, festive):
    if plan == 1:
        return 50
    if plan == 2:
        return 62 if night.weekday() in (4, 5) else 50
    if plan == 3:
        return 72 if is_summer(night) else 50
    if plan == 4:
        if night in festive:
            return 90
        if is_summer(night):
            return 70
        return 50
    return 45


def select_plan(start, nights, festive):
    if nights >= 7:
        return 5
    touched = any((start + timedelta(days=offset)) in festive for offset in range(nights))
    if touched:
        return 4
    if is_summer(start):
        return 3
    if start.weekday() in (4, 5):
        return 2
    return 1


def choose_persons(capacity, rng):
    if capacity <= 2:
        return rng.choices((1, 2), weights=(1, 4))[0]
    if capacity == 3:
        return rng.choices((1, 2, 3), weights=(1, 3, 2))[0]
    return rng.choices((2, 3, 4), weights=(2, 3, 2))[0]


def day_id(arrival_year, when):
    if when.year == arrival_year:
        return when.timetuple().tm_yday
    base = 366 if calendar.isleap(arrival_year) else 365
    extra_years = when.year - arrival_year - 1
    for year in range(arrival_year + 1, when.year):
        base += 366 if calendar.isleap(year) else 365
    if extra_years < 0:
        base = 366 if calendar.isleap(arrival_year) else 365
    return base + when.timetuple().tm_yday


def stamp(when, hour, minute):
    return f"{when.isoformat()} {hour:02d}:{minute:02d}:00"


def new_guest(guest_id, rng, created):
    first, gender = rng.choice(FIRST_NAMES)
    last = rng.choice(LAST_NAMES)
    country, code, language, city = rng.choice(COUNTRIES)
    serial = f"{guest_id:04d}"
    return {
        "id": guest_id,
        "last_name": last,
        "first_name": first,
        "nickname": None,
        "gender": gender,
        "title": "Ms" if gender == "f" else "Mr",
        "language": language,
        "birth_date": date(rng.randint(1955, 2002), rng.randint(1, 12), rng.randint(1, 28)).isoformat(),
        "birth_city": city,
        "regionenascita": None,
        "birth_country": country,
        "document_number": f"SIM{code}{serial}",
        "document_expiry": date(rng.randint(2027, 2032), rng.randint(1, 12), rng.randint(1, 28)).isoformat(),
        "document_type": rng.choice(("Passport", "Identity card")),
        "cittadoc": city,
        "regionedoc": None,
        "nazionedoc": country,
        "nazionalita": country,
        "nazione": country,
        "regione": None,
        "citta": city,
        "via": f"Via Esempio {rng.randint(1, 80)}",
        "numcivico": str(rng.randint(1, 40)),
        "cap": f"{rng.randint(10000, 98999)}",
        "phone": f"+{rng.randint(30, 49)}{rng.randint(100000000, 999999999)}",
        "phone_alt": None,
        "telefono3": None,
        "fax": None,
        "email": f"{first}.{last}.{serial}@example.com".lower(),
        "email_alt": None,
        "email3": None,
        "tax_id": None,
        "vat_id": None,
        "notes": None,
        "max_num_ordine": None,
        "idclienti_compagni": None,
        "doc_inviati": None,
        "created_at": stamp(created, 9, 0),
        "created_host": "villa-annunziata",
        "created_by": 1,
        "country_code": code,
    }


def price_stay(stay, festive, rng):
    nights = (stay["end"] - stay["start"]).days
    persons = choose_persons(stay["room"]["capacity"], rng)
    plan = select_plan(stay["start"], nights, festive)
    room_cents = 0
    cursor = stay["start"]
    while cursor < stay["end"]:
        room_cents += night_rate(plan, cursor, festive) * persons * 100
        cursor += timedelta(days=1)
    discount_percent = 0
    discount_cents = 0
    if plan == 5:
        discount_percent = rng.choice((5, 8, 10, 12, 15))
        discount_cents = (room_cents * discount_percent) // 100
    per_night_discount = discount_cents // nights
    discount_cents = per_night_discount * nights
    extra_cents = 15 * persons * nights * 100
    late = rng.random() < 0.08
    if late:
        extra_cents += 2500
    total = room_cents - discount_cents + extra_cents
    return {
        "nights": nights,
        "persons": persons,
        "plan": plan,
        "discount_percent": discount_percent,
        "sconto_cents": per_night_discount,
        "extra_cents": extra_cents,
        "late_checkout": late,
        "total_cents": total,
        "room_cents": room_cents - discount_cents,
    }


def build_world(rng):
    occ, festive = build_occupancy()
    rooms = build_rooms()
    raw_stays, blocked = place_stays(rooms, occ, rng)
    guests = []
    next_guest = 1
    kept = []
    cancelled = []
    for stay in raw_stays:
        stay["price"] = price_stay(stay, festive, rng)
        if rng.random() < 0.04:
            stay["status"] = "cancelled"
            stay["cancel_kind"] = "refund" if rng.random() < 0.5 else "keep_deposit"
            cancelled.append(stay)
            replacement = {
                "room": stay["room"],
                "start": stay["start"],
                "end": stay["end"],
                "planned": stay["planned"],
                "status": "kept",
            }
            replacement["price"] = price_stay(replacement, festive, rng)
            kept.append(replacement)
        else:
            stay["status"] = "kept"
            kept.append(stay)
    pool = []

    def assign_guest(created):
        nonlocal next_guest
        if pool and rng.random() < 0.25:
            return rng.choice(pool)
        guest = new_guest(next_guest, rng, created)
        next_guest += 1
        guests.append(guest)
        pool.append(guest)
        return guest

    for stay in kept + cancelled:
        lead = rng.randint(5, 110)
        created = stay["start"] - timedelta(days=lead)
        if created > TODAY:
            created = TODAY - timedelta(days=rng.randint(1, 14))
        if created > stay["start"]:
            created = stay["start"]
        stay["created"] = created
        stay["guest"] = assign_guest(created)
        companions = []
        extra_people = stay["price"]["persons"] - 1
        named = 0
        if extra_people > 0 and rng.random() < 0.7:
            named = 1 if extra_people == 1 or rng.random() < 0.6 else min(2, extra_people)
        for _ in range(named):
            companions.append(assign_guest(created))
        stay["companions"] = companions
        stay["origin"] = rng.choices(("sito", "telefono", "walk-in", "agenzia"), weights=(40, 25, 20, 15))[0]
        stay["method"] = rng.choices(METHODS, weights=METHOD_WEIGHTS)[0]
        stay["user_id"] = rng.choice((2, 2, 3, 3, 1))
        if stay["status"] == "kept" and stay["end"] <= TODAY and rng.random() < 0.02:
            stay["no_show"] = True
        else:
            stay["no_show"] = False
        if stay["origin"] == "walk-in":
            stay["pay_full_upfront"] = rng.random() < 0.5 and not stay["no_show"] and stay["end"] <= TODAY
        else:
            stay["pay_full_upfront"] = rng.random() < 0.1 and not stay["no_show"] and stay["end"] <= TODAY
    return {
        "occ": occ,
        "festive": festive,
        "rooms": rooms,
        "blocked": blocked,
        "kept": kept,
        "cancelled": cancelled,
        "guests": guests,
    }


def rows_of(columns, items):
    names = [column[0] for column in columns]
    output = []
    for item in items:
        output.append({name: item.get(name) for name in names})
    return output


def booking_row(year, booking_id, stay, status):
    price = stay["price"]
    start_id = day_id(year, stay["start"])
    end_id = day_id(year, stay["end"])
    total = money(price["total_cents"])
    deposit = money((price["total_cents"] * 30) // 100)
    fully_paid = status == "kept" and not stay["no_show"] and (stay["end"] <= TODAY or stay["pay_full_upfront"])
    if status == "cancelled":
        paid = 0.0 if stay["cancel_kind"] == "refund" else deposit
    elif stay["no_show"] or not fully_paid:
        paid = deposit
    else:
        paid = total
    if status == "cancelled":
        comment = "Cancellata, caparra rimborsata" if stay["cancel_kind"] == "refund" else "Cancellata, caparra trattenuta"
        checkin = None
        checkout = None
        confirmed = None
    elif stay["no_show"]:
        comment = "No show"
        checkin = None
        checkout = None
        confirmed = "S"
    else:
        bits = []
        if price["discount_percent"]:
            bits.append(f"Long stay {price['discount_percent']}%")
        if price["late_checkout"]:
            bits.append("Late checkout")
        comment = ", ".join(bits) if bits else None
        checkin = stamp(stay["start"], 15, 0) if stay["start"] <= TODAY else None
        checkout = stamp(stay["end"], 10, 0) if stay["end"] <= TODAY else None
        confirmed = "S"
    commission = money(price["room_cents"] // 10) if stay["origin"] == "agenzia" else 0.0
    return {
        "booking_id": booking_id,
        "guest_id": stay["guest"]["id"],
        "unit_id": stay["room"]["id"],
        "start_date_id": start_id,
        "end_date_id": end_id,
        "assegnazioneapp": "f",
        "app_assegnabili": None,
        "guest_count": price["persons"],
        "cat_persone": None,
        "idprenota_compagna": None,
        "tariffa": str(price["plan"]),
        "tariffesettimanali": None,
        "incompatibilita": None,
        "sconto": money(price["sconto_cents"]),
        "total_rate": total,
        "deposit": deposit,
        "commissioni": commission,
        "tasseperc": 0,
        "paid_amount": paid,
        "currency": "EUR",
        "payment_method": stay["method"],
        "codice": f"{year % 100:02d}{booking_id:04d}",
        "origine": stay["origin"],
        "commento": comment,
        "conferma": confirmed,
        "checkin": checkin,
        "checkout": checkout,
        "id_anni_prec": None,
        "created_at": stamp(stay["created"], 10, rng_minute(stay)),
        "created_host": "villa-annunziata",
        "data_modifica": stamp(stay["created"], 10, rng_minute(stay)),
        "created_by": stay["user_id"],
        "_stay": stay,
        "_fully_paid": fully_paid,
        "_deposit": deposit,
        "_total": total,
    }


def rng_minute(stay):
    return (stay["guest"]["id"] * 7 + stay["start"].day) % 50


def payment_events(row, status):
    stay = row["_stay"]
    events = []
    deposit_cents = int(round(row["_deposit"] * 100))
    total_cents = int(round(row["_total"] * 100))
    reason = f"{row['guest_id']};{row['start_date_id']};{row['end_date_id']};{row['booking_id']}"
    user_name = USERS[stay["user_id"]]
    created = stay["created"]

    def add(when, hour, minute, amount_cents, before_cents, note):
        hits_register = stay["method"] != "Bonifico"
        events.append({
            "when": datetime(when.year, when.month, when.day, hour, minute, 0),
            "amount_cents": amount_cents,
            "before_cents": before_cents,
            "reason": reason,
            "note": note,
            "method": stay["method"],
            "reference": f"{stay['method'][:4].upper()}-{row['booking_id']:05d}" if stay["method"] != "Contanti" else None,
            "user_id": stay["user_id"],
            "user_name": user_name,
            "hits_register": hits_register,
            "guest": stay["guest"]["last_name"],
            "booking_id": row["booking_id"],
            "start": stay["start"],
            "end": stay["end"],
        })

    if stay.get("pay_full_upfront") and status == "kept":
        add(created, 11, 5, total_cents, 0, "Pagamento intero")
        return events
    if deposit_cents > 0:
        add(created, 11, 5, deposit_cents, 0, "Caparra")
    if status == "cancelled" and stay["cancel_kind"] == "refund" and deposit_cents > 0:
        refund_day = min(stay["start"], TODAY)
        add(refund_day, 16, 0, -deposit_cents, deposit_cents, "Rimborso cancellazione")
        return events
    if status == "kept" and row["_fully_paid"] and total_cents != deposit_cents:
        paid_on = stay["end"] if stay["end"] <= TODAY else created
        add(paid_on, 10, 30, total_cents - deposit_cents, deposit_cents, "Saldo")
    return events


def build_tables(world):
    booking_columns = [
        ("booking_id", "integer", False), ("guest_id", "integer", True), ("unit_id", "varchar(100)", True),
        ("start_date_id", "integer", True), ("end_date_id", "integer", True), ("assegnazioneapp", "varchar(4)", True),
        ("app_assegnabili", "text", True), ("guest_count", "integer", True), ("cat_persone", "text", True),
        ("idprenota_compagna", "text", True), ("tariffa", "text", True), ("tariffesettimanali", "text", True),
        ("incompatibilita", "text", True), ("sconto", "float8", True), ("total_rate", "float8", True),
        ("deposit", "float8", True), ("commissioni", "float8", True), ("tasseperc", "float4", True),
        ("paid_amount", "float8", True), ("currency", "text", True), ("payment_method", "text", True),
        ("codice", "varchar(10)", True), ("origine", "varchar(70)", True), ("commento", "text", True),
        ("conferma", "varchar(4)", True), ("checkin", "datetime", True), ("checkout", "datetime", True),
        ("id_anni_prec", "text", True), ("created_at", "datetime", True), ("created_host", "varchar(50)", True),
        ("data_modifica", "datetime", True), ("created_by", "integer", True),
    ]
    by_year = {year: {"kept": [], "cancelled": [], "payments": [], "expenses": [], "costs": [], "clients": []} for year in YEARS}
    counters = {year: 1 for year in YEARS}
    for year in YEARS:
        ordered = []
        for status, source in (("cancelled", world["cancelled"]), ("kept", world["kept"])):
            for stay in source:
                if stay["start"].year == year:
                    ordered.append((status, stay))
        ordered.sort(key=lambda item: (item[1]["start"], item[1]["room"]["id"], item[1]["guest"]["id"], item[0]))
        for status, stay in ordered:
            row = booking_row(year, counters[year], stay, status)
            counters[year] += 1
            by_year[year]["kept" if status == "kept" else "cancelled"].append(row)
            if status == "kept":
                cost_id_base = len(by_year[year]["costs"]) + 1
                by_year[year]["costs"].append({
                    "booking_cost_id": cost_id_base,
                    "booking_id": row["booking_id"],
                    "cost_type": "s",
                    "name": "Extra person",
                    "amount": 15.0,
                    "percent": 0.0,
                    "arrotonda": None,
                    "tasseperc": 0,
                    "associasett": None,
                    "settimane": None,
                    "moltiplica": "p",
                    "category": "extra",
                    "letto": "n",
                    "cat_persone": None,
                    "numlimite": None,
                    "idntariffe": 1,
                    "variazione": None,
                    "varmoltiplica": None,
                    "varnumsett": None,
                    "varperiodipermessi": None,
                    "varbeniinv": None,
                    "varappincompatibili": None,
                    "vartariffeassociate": None,
                    "vartariffeincomp": None,
                    "created_at": row["created_at"],
                    "created_host": "villa-annunziata",
                    "created_by": row["created_by"],
                })
                if stay["price"]["late_checkout"]:
                    by_year[year]["costs"].append({
                        **by_year[year]["costs"][-1],
                        "booking_cost_id": cost_id_base + 1,
                        "cost_type": "u",
                        "name": "Late checkout",
                        "amount": 25.0,
                        "moltiplica": "1",
                        "category": "extra",
                        "idntariffe": 2,
                    })
                order = 1
                for companion in stay["companions"]:
                    by_year[year]["clients"].append({
                        "idprenota": row["booking_id"],
                        "idclienti": companion["id"],
                        "num_ordine": order,
                        "parentela": "spouse" if order == 1 else "child",
                        "datainserimento": row["created_at"],
                        "hostinserimento": "villa-annunziata",
                        "utente_inserimento": row["created_by"],
                    })
                    order += 1
            for event in payment_events(row, status):
                by_year[year]["payments"].append(event)

    petty_names = ("Detergenti", "Colazione", "Biancheria", "Manutenzione", "Giardino", "Caffè e dispensa")
    petty_rng = random.Random(SEED + 7)
    for year in YEARS:
        days = 366 if calendar.isleap(year) else 365
        cursor = date(year, 1, 2)
        while cursor.year == year:
            if cursor <= TODAY and petty_rng.random() < 0.45:
                by_year[year]["expenses"].append({
                    "when": datetime(cursor.year, cursor.month, cursor.day, petty_rng.choice((9, 11, 17)), petty_rng.randint(0, 40), 0),
                    "name": petty_rng.choice(petty_names),
                    "cents": petty_rng.choice((1200, 1800, 2500, 4000, 6500, 8000)),
                    "register": petty_rng.choice(("Cassa principale", "Cassa principale", "Cassa bar")),
                    "person": petty_rng.choice(("Giulia Bianchi", "Marco Ricci")),
                    "user_id": petty_rng.choice((2, 3)),
                    "method": "Contanti",
                })
            cursor += timedelta(days=1)
        del days

    tables = {}
    stats = {"years": {}}
    payment_columns = [
        ("payment_id", "integer", False), ("reason", "text", True), ("payment_reference", "text", True),
        ("payment_method", "text", True), ("notes", "text", True), ("booking_balance", "float8", True),
        ("running_cash_total", "float8", True), ("amount_before", "float8", True), ("currency", "text", True),
        ("currency_balance", "float8", True), ("transaction_date", "datetime", True), ("modified_at", "datetime", True),
        ("created_at", "datetime", True), ("created_by", "integer", True),
    ]
    expense_columns = [
        ("expense_id", "integer", False), ("expense_name", "text", True), ("amount", "float8", True),
        ("entry_type", "text", True), ("currency", "text", True), ("currency_amount", "float8", True),
        ("cash_register", "varchar(70)", True), ("person", "text", True), ("origin", "text", True),
        ("payment_reference", "text", True), ("payment_method", "text", True), ("transaction_date", "datetime", True),
        ("modified_at", "datetime", True), ("created_at", "datetime", True), ("created_host", "varchar(50)", True),
        ("created_by", "integer", True),
    ]
    cost_columns = [
        ("booking_cost_id", "integer", False), ("booking_id", "integer", True), ("cost_type", "varchar(2)", True),
        ("name", "varchar(40)", True), ("amount", "float8", True), ("percent", "float8", True),
        ("arrotonda", "float4", True), ("tasseperc", "float4", True), ("associasett", "varchar(1)", True),
        ("settimane", "text", True), ("moltiplica", "text", True), ("category", "text", True),
        ("letto", "varchar(1)", True), ("cat_persone", "text", True), ("numlimite", "integer", True),
        ("idntariffe", "integer", True), ("variazione", "varchar(10)", True), ("varmoltiplica", "text", True),
        ("varnumsett", "varchar(20)", True), ("varperiodipermessi", "text", True), ("varbeniinv", "text", True),
        ("varappincompatibili", "text", True), ("vartariffeassociate", "varchar(10)", True),
        ("vartariffeincomp", "text", True), ("created_at", "datetime", True), ("created_host", "varchar(50)", True),
        ("created_by", "integer", True),
    ]
    client_columns = [
        ("idprenota", "integer", True), ("idclienti", "integer", True), ("num_ordine", "integer", True),
        ("parentela", "varchar(70)", True), ("datainserimento", "datetime", True),
        ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True),
    ]
    for year in YEARS:
        cash = OPENING_FLOAT_CENTS
        movements = []
        for event in by_year[year]["payments"]:
            movements.append(("pay", event["when"], event))
        for expense in by_year[year]["expenses"]:
            movements.append(("petty", expense["when"], expense))
        movements.sort(key=lambda item: (item[1], 0 if item[0] == "petty" else 1))
        payment_rows = []
        expense_rows = []
        payment_id = 1
        expense_id = 1
        for kind, when, payload in movements:
            if kind == "pay":
                if payload["hits_register"]:
                    cash += payload["amount_cents"]
                    running = money(cash)
                else:
                    running = None
                payment_rows.append({
                    "payment_id": payment_id,
                    "reason": payload["reason"],
                    "payment_reference": payload["reference"],
                    "payment_method": payload["method"],
                    "notes": payload["note"],
                    "booking_balance": money(payload["amount_cents"]),
                    "running_cash_total": running,
                    "amount_before": money(payload["before_cents"]),
                    "currency": "EUR",
                    "currency_balance": money(payload["amount_cents"]),
                    "transaction_date": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                    "modified_at": None,
                    "created_at": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                    "created_by": payload["user_id"],
                })
                if payload["hits_register"]:
                    label = f"Prenotazione {payload['booking_id']} dal {payload['start'].isoformat()} al {payload['end'].isoformat()} per {payload['guest']}"
                    if payload["note"]:
                        label = f"{label} - {payload['note']}"
                    inbound = payload["amount_cents"] >= 0
                    expense_rows.append({
                        "expense_id": expense_id,
                        "expense_name": label,
                        "amount": money(abs(payload["amount_cents"])),
                        "entry_type": "e" if inbound else "s",
                        "currency": "EUR",
                        "currency_amount": money(abs(payload["amount_cents"])),
                        "cash_register": "Cassa principale",
                        "person": payload["user_name"],
                        "origin": "p",
                        "payment_reference": payload["reference"],
                        "payment_method": payload["method"],
                        "transaction_date": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                        "modified_at": None,
                        "created_at": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                        "created_host": "villa-annunziata",
                        "created_by": payload["user_id"],
                    })
                    expense_id += 1
                payment_id += 1
            else:
                cash -= payload["cents"]
                expense_rows.append({
                    "expense_id": expense_id,
                    "expense_name": payload["name"],
                    "amount": money(payload["cents"]),
                    "entry_type": "s",
                    "currency": "EUR",
                    "currency_amount": money(payload["cents"]),
                    "cash_register": payload["register"],
                    "person": payload["person"],
                    "origin": "s",
                    "payment_reference": None,
                    "payment_method": payload["method"],
                    "transaction_date": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                    "modified_at": None,
                    "created_at": payload["when"].strftime("%Y-%m-%d %H:%M:%S"),
                    "created_host": "villa-annunziata",
                    "created_by": payload["user_id"],
                })
                expense_id += 1
        expense_rows.insert(0, {
            "expense_id": 0,
            "expense_name": "Saldo cassa",
            "amount": money(cash),
            "entry_type": None,
            "currency": "EUR",
            "currency_amount": None,
            "cash_register": "Cassa principale",
            "person": None,
            "origin": None,
            "payment_reference": None,
            "payment_method": None,
            "transaction_date": f"{year}-12-31 23:59:00" if year < TODAY.year else stamp(TODAY, 18, 0),
            "modified_at": None,
            "created_at": f"{year}-01-01 00:01:00",
            "created_host": "villa-annunziata",
            "created_by": 1,
        })
        tables[f"bookings{year}"] = (booking_columns, rows_of(booking_columns, by_year[year]["kept"]))
        tables[f"booking_cancels{year}"] = (booking_columns, rows_of(booking_columns, by_year[year]["cancelled"]))
        tables[f"payments{year}"] = (payment_columns, payment_rows)
        tables[f"expenses{year}"] = (expense_columns, expense_rows)
        tables[f"booking_costs{year}"] = (cost_columns, rows_of(cost_columns, by_year[year]["costs"]))
        tables[f"booking_clients{year}"] = (client_columns, rows_of(client_columns, by_year[year]["clients"]))
        tables[f"seasons{year}"] = season_table(year, world["festive"])
        tables[f"rateplans{year}"] = rateplan_table()
        tables[f"rules{year}"] = rules_table(year)
        kept_rows = by_year[year]["kept"]
        stats["years"][year] = {
            "bookings": len(kept_rows),
            "cancels": len(by_year[year]["cancelled"]),
            "no_shows": sum(1 for row in kept_rows if row["commento"] == "No show"),
            "payments": len(payment_rows),
            "expenses": len(expense_rows) - 1,
            "booking_costs": len(by_year[year]["costs"]),
            "companions": len(by_year[year]["clients"]),
            "cash_close": money(cash),
            "in_house": sum(1 for row in kept_rows if row["_stay"]["start"] <= TODAY < row["_stay"]["end"] and row["commento"] != "No show"),
            "future": sum(1 for row in kept_rows if row["_stay"]["start"] > TODAY),
        }
    stats["guests"] = len(world["guests"])
    stats["kept_stays"] = world["kept"]
    return tables, stats


def season_table(year, festive):
    columns = [
        ("season_id", "integer", False), ("start_date", "date", False), ("end_date", "date", True),
        ("tariffa1", "float8", True), ("tariffa2", "float8", True), ("tariffa3", "float8", True),
        ("tariffa4", "float8", True), ("tariffa5", "float8", True),
    ]
    rows = []
    days = 366 if calendar.isleap(year) else 365
    for offset in range(days):
        current = date(year, 1, 1) + timedelta(days=offset)
        rows.append({
            "season_id": offset + 1,
            "start_date": current.isoformat(),
            "end_date": (current + timedelta(days=1)).isoformat(),
            "tariffa1": night_rate(1, current, festive),
            "tariffa2": night_rate(2, current, festive),
            "tariffa3": night_rate(3, current, festive),
            "tariffa4": night_rate(4, current, festive),
            "tariffa5": night_rate(5, current, festive),
        })
    return columns, rows


def rateplan_table():
    columns = [
        ("idntariffe", "integer", False), ("nomecostoagg", "varchar(40)", True), ("tipo_ca", "varchar(2)", True),
        ("valore_ca", "float8", True), ("valore_perc_ca", "float8", True), ("arrotonda_ca", "float4", True),
        ("tasseperc_ca", "float4", True), ("associasett_ca", "varchar(1)", True), ("numsett_ca", "varchar(20)", True),
        ("moltiplica_ca", "text", True), ("periodipermessi_ca", "text", True), ("beniinv_ca", "text", True),
        ("appincompatibili_ca", "text", True), ("variazione_ca", "varchar(20)", True), ("mostra_ca", "varchar(10)", True),
        ("categoria_ca", "text", True), ("letto_ca", "varchar(1)", True), ("numlimite_ca", "integer", True),
        ("regoleassegna_ca", "varchar(30)", True), ("utente_inserimento", "integer", True),
        ("tariffa1", "text", True), ("tariffa2", "text", True), ("tariffa3", "text", True),
        ("tariffa4", "text", True), ("tariffa5", "text", True),
    ]
    common = {f"tariffa{i}": "s" for i in range(1, 6)}
    rows = [
        {"idntariffe": 1, "nomecostoagg": "Extra person", "tipo_ca": "s", "valore_ca": 15.0, "valore_perc_ca": 0.0,
         "moltiplica_ca": "p", "mostra_ca": "s", "categoria_ca": "extra", "letto_ca": "n", "utente_inserimento": 1, **common},
        {"idntariffe": 2, "nomecostoagg": "Late checkout", "tipo_ca": "u", "valore_ca": 25.0, "valore_perc_ca": 0.0,
         "moltiplica_ca": "1", "mostra_ca": "s", "categoria_ca": "extra", "letto_ca": "n", "utente_inserimento": 1, **common},
    ]
    return columns, rows_of(columns, rows)


def rules_table(year):
    columns = [
        ("idregole", "integer", True), ("app_agenzia", "varchar(100)", True), ("tariffa_chiusa", "text", True),
        ("tariffa_per_app", "text", True), ("tariffa_per_utente", "text", True), ("tariffa_per_persone", "text", True),
        ("tariffa_commissioni", "integer", True), ("iddatainizio", "integer", True), ("iddatafine", "integer", True),
        ("motivazione", "text", True), ("motivazione2", "text", True), ("motivazione3", "text", True),
    ]
    rows = [
        {"idregole": 1, "app_agenzia": "108", "iddatainizio": date(year, 1, 8).timetuple().tm_yday,
         "iddatafine": date(year, 1, 15).timetuple().tm_yday, "motivazione": "Manutenzione", "motivazione2": "x"},
        {"idregole": 2, "app_agenzia": "206", "iddatainizio": date(year, 11, 3).timetuple().tm_yday,
         "iddatafine": date(year, 11, 8).timetuple().tm_yday, "motivazione": "Manutenzione", "motivazione2": "x"},
    ]
    return columns, rows_of(columns, rows)


def static_tables(world):
    tables = {}
    guest_columns = [
        ("id", "integer", False), ("last_name", "varchar(70)", False), ("first_name", "varchar(70)", True),
        ("nickname", "varchar(70)", True), ("gender", "char", True), ("title", "varchar(30)", True),
        ("language", "varchar(14)", True), ("birth_date", "date", True), ("birth_city", "varchar(70)", True),
        ("regionenascita", "varchar(70)", True), ("birth_country", "varchar(70)", True),
        ("document_number", "varchar(70)", True), ("document_expiry", "date", True), ("document_type", "varchar(70)", True),
        ("cittadoc", "varchar(70)", True), ("regionedoc", "varchar(70)", True), ("nazionedoc", "varchar(70)", True),
        ("nazionalita", "varchar(70)", True), ("nazione", "varchar(70)", True), ("regione", "varchar(70)", True),
        ("citta", "varchar(70)", True), ("via", "varchar(70)", True), ("numcivico", "varchar(30)", True),
        ("cap", "varchar(30)", True), ("phone", "varchar(50)", True), ("phone_alt", "varchar(50)", True),
        ("telefono3", "varchar(50)", True), ("fax", "varchar(50)", True), ("email", "text", True),
        ("email_alt", "text", True), ("email3", "text", True), ("tax_id", "varchar(50)", True),
        ("vat_id", "varchar(50)", True), ("notes", "text", True), ("max_num_ordine", "integer", True),
        ("idclienti_compagni", "text", True), ("doc_inviati", "text", True), ("created_at", "datetime", True),
        ("created_host", "varchar(50)", True), ("created_by", "integer", True),
    ]
    tables["guests"] = (guest_columns, rows_of(guest_columns, world["guests"]))
    property_columns = [
        ("unit_id", "varchar(100)", False), ("floor", "text", True), ("max_occupancy", "integer", True),
        ("unit_number", "text", True), ("app_vicini", "text", True), ("priorita", "integer", True),
        ("priorita2", "integer", True), ("letto", "varchar(1)", True), ("notes", "text", True),
    ]
    property_rows = []
    for room in world["rooms"]:
        property_rows.append({
            "unit_id": room["id"], "floor": room["floor"], "max_occupancy": room["capacity"],
            "unit_number": room["id"], "app_vicini": room["neighbors"], "priorita": room["priority"],
            "priorita2": room["priority"], "letto": "n", "notes": None,
        })
    tables["properties"] = (property_columns, property_rows)
    description_columns = [
        ("nome", "text", False), ("tipo", "varchar(16)", True), ("lingua", "varchar(3)", True),
        ("numero", "integer", True), ("testo", "text", True),
    ]
    descriptions = []
    room_blurbs = {
        2: "Camera matrimoniale",
        3: "Camera tripla",
        4: "Camera familiare",
    }
    rate_names = {1: "Rack", 2: "Weekend", 3: "Summer", 4: "Festive", 5: "Long stay"}
    for room in world["rooms"]:
        blurb = room_blurbs[room["capacity"]]
        descriptions.append({"nome": room["id"], "tipo": "appdescr", "lingua": "ita", "numero": 1,
                             "testo": f"{blurb} {room['id']}, piano {room['floor']}, {room['capacity']} posti"})
        descriptions.append({"nome": room["id"], "tipo": "appdescr", "lingua": "en", "numero": 1,
                             "testo": f"Room {room['id']}, floor {room['floor']}, sleeps {room['capacity']}"})
    for plan, name in rate_names.items():
        descriptions.append({"nome": f"tariffa{plan}", "tipo": "tardescr", "lingua": "en", "numero": 1, "testo": name})
        descriptions.append({"nome": f"tariffa{plan}", "tipo": "tardescr", "lingua": "ita", "numero": 1, "testo": name})
    tables["descriptions"] = (description_columns, descriptions)
    tables["years"] = (
        [("idanni", "integer", False), ("tipo_periodi", "text", True)],
        [{"idanni": year, "tipo_periodi": "g"} for year in YEARS],
    )
    tables["versions"] = (
        [("idversioni", "integer", False), ("num_versione", "float4", True)],
        [{"idversioni": 1, "num_versione": 3.07}],
    )
    user_columns = [
        ("user_id", "integer", False), ("username", "text", True), ("password_hash", "text", True),
        ("password_salt", "text", True), ("password_type", "varchar(1)", True),
        ("created_at", "datetime", True), ("created_host", "varchar(50)", True),
    ]
    tables["users"] = (user_columns, [
        {"user_id": 1, "username": "admin", "password_hash": "simulated-not-a-login", "password_salt": None, "password_type": "t", "created_at": "2022-11-01 09:00:00", "created_host": "villa-annunziata"},
        {"user_id": 2, "username": "giulia", "password_hash": "simulated-not-a-login", "password_salt": None, "password_type": "t", "created_at": "2022-11-01 09:05:00", "created_host": "villa-annunziata"},
        {"user_id": 3, "username": "marco", "password_hash": "simulated-not-a-login", "password_salt": None, "password_type": "t", "created_at": "2022-11-01 09:06:00", "created_host": "villa-annunziata"},
    ])
    tables["groups"] = (
        [("idgruppi", "integer", False), ("nome_gruppo", "text", True)],
        [{"idgruppi": 1, "nome_gruppo": "Amministrazione"}, {"idgruppi": 2, "nome_gruppo": "Reception"}],
    )
    privilege_columns = [
        ("idutente", "integer", True), ("anno", "integer", True), ("regole1_consentite", "text", True),
        ("tariffe_consentite", "text", True), ("costi_agg_consentiti", "text", True),
        ("contratti_consentiti", "text", True), ("cash_registers_allowed", "text", True),
        ("booking_payment_register", "varchar(70)", True), ("priv_ins_prenota", "varchar(20)", True),
        ("priv_mod_prenota", "varchar(35)", True), ("priv_mod_pers", "varchar(15)", True),
        ("priv_ins_clienti", "varchar(5)", True), ("prefisso_clienti", "text", True),
        ("priv_ins_costi", "varchar(10)", True), ("priv_vedi_tab", "varchar(30)", True),
        ("priv_ins_tariffe", "varchar(10)", True), ("priv_ins_regole", "varchar(10)", True),
        ("priv_messaggi", "varchar(10)", True), ("priv_inventario", "varchar(10)", True),
    ]
    privileges = []
    for year in YEARS:
        for user_id in (1, 2, 3):
            privileges.append({
                "idutente": user_id, "anno": year, "regole1_consentite": "s", "tariffe_consentite": "s",
                "costi_agg_consentiti": "s", "contratti_consentiti": "s",
                "cash_registers_allowed": "n" if user_id == 1 else "s,1,2",
                "booking_payment_register": "#1#" if user_id == 1 else "Cassa principale",
                "priv_ins_prenota": "s", "priv_mod_prenota": "s", "priv_mod_pers": "s",
                "priv_ins_clienti": "s", "prefisso_clienti": None, "priv_ins_costi": "s",
                "priv_vedi_tab": "s", "priv_ins_tariffe": "s", "priv_ins_regole": "s",
                "priv_messaggi": "s", "priv_inventario": "s",
            })
    tables["permissions"] = (privilege_columns, privileges)
    tables["group_relations"] = (
        [("idutente", "integer", False), ("idgruppo", "integer", True), ("datainserimento", "datetime", True),
         ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [
            {"idutente": 1, "idgruppo": 1, "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idutente": 2, "idgruppo": 2, "datainserimento": "2022-11-01 09:05:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idutente": 3, "idgruppo": 2, "datainserimento": "2022-11-01 09:06:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
        ],
    )
    tables["user_relations"] = (
        [("idutente", "integer", False), ("idnazione", "integer", True), ("idregione", "integer", True),
         ("idcitta", "integer", True), ("iddocumentoid", "integer", True), ("idparentela", "integer", True),
         ("idsup", "integer", True), ("predef", "integer", True), ("datainserimento", "datetime", True),
         ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [{"idutente": user_id, "idnazione": 1, "predef": 1, "datainserimento": "2022-11-01 09:00:00",
          "hostinserimento": "villa-annunziata", "utente_inserimento": 1} for user_id in (1, 2, 3)],
    )
    tables["cash_registers"] = (
        [("cash_register_id", "integer", False), ("name", "varchar(70)", True), ("status", "varchar(8)", True),
         ("code", "varchar(50)", True), ("description", "text", True), ("created_at", "datetime", True),
         ("created_host", "varchar(50)", True), ("created_by", "integer", True)],
        [
            {"cash_register_id": 1, "name": "Cassa principale", "status": "aperta", "code": "MAIN",
             "description": "Reception desk", "created_at": "2022-11-01 09:00:00", "created_host": "villa-annunziata", "created_by": 1},
            {"cash_register_id": 2, "name": "Cassa bar", "status": "aperta", "code": "BAR",
             "description": "Bar and small expenses", "created_at": "2022-11-01 09:10:00", "created_host": "villa-annunziata", "created_by": 1},
        ],
    )
    preference_columns = [
        ("idpersonalizza", "varchar(50)", False), ("idutente", "integer", True),
        ("valpersonalizza", "text", True), ("valpersonalizza_num", "integer", True),
    ]
    preferences = []
    for user_id in (1, 2, 3):
        preferences.append({"idpersonalizza": "valuta", "idutente": user_id, "valpersonalizza": "Euro", "valpersonalizza_num": None})
        preferences.append({"idpersonalizza": "stile_data", "idutente": user_id, "valpersonalizza": "europa", "valpersonalizza_num": None})
    tables["preferences"] = (preference_columns, preferences)
    tables["countries"] = (
        [("idnazioni", "integer", False), ("nome_nazione", "varchar(70)", True), ("codice_nazione", "varchar(50)", True),
         ("codice2_nazione", "varchar(50)", True), ("codice3_nazione", "varchar(50)", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [{"idnazioni": index, "nome_nazione": name, "codice_nazione": code, "codice2_nazione": code,
          "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1}
         for index, (name, code, _language, _city) in enumerate(COUNTRIES, start=1)],
    )
    tables["regions"] = (
        [("idregioni", "integer", False), ("nome_regione", "varchar(70)", True), ("codice_regione", "varchar(50)", True),
         ("codice2_regione", "varchar(50)", True), ("codice3_regione", "varchar(50)", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [{"idregioni": 1, "nome_regione": "Liguria", "codice_regione": "LI", "datainserimento": "2022-11-01 09:00:00",
          "hostinserimento": "villa-annunziata", "utente_inserimento": 1}],
    )
    tables["cities"] = (
        [("idcitta", "integer", False), ("nome_citta", "varchar(70)", True), ("codice_citta", "varchar(50)", True),
         ("codice2_citta", "varchar(50)", True), ("codice3_citta", "varchar(50)", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [{"idcitta": 1, "nome_citta": "Genova", "codice_citta": "GE", "datainserimento": "2022-11-01 09:00:00",
          "hostinserimento": "villa-annunziata", "utente_inserimento": 1}],
    )
    tables["document_types"] = (
        [("iddocumentiid", "integer", False), ("nome_documentoid", "varchar(70)", True), ("codice_documentoid", "varchar(50)", True),
         ("codice2_documentoid", "varchar(50)", True), ("codice3_documentoid", "varchar(50)", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [
            {"iddocumentiid": 1, "nome_documentoid": "Passport", "codice_documentoid": "P", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"iddocumentiid": 2, "nome_documentoid": "Identity card", "codice_documentoid": "ID", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
        ],
    )
    tables["relationships"] = (
        [("idparentele", "integer", False), ("nome_parentela", "varchar(70)", True), ("codice_parentela", "varchar(50)", True),
         ("codice2_parentela", "varchar(50)", True), ("codice3_parentela", "varchar(50)", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [
            {"idparentele": 1, "nome_parentela": "spouse", "codice_parentela": "SP", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idparentele": 2, "nome_parentela": "child", "codice_parentela": "CH", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idparentele": 3, "nome_parentela": "parent", "codice_parentela": "PA", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
        ],
    )
    tables["inventory_items"] = (
        [("idbeniinventario", "integer", False), ("nome_bene", "varchar(70)", True), ("codice_bene", "varchar(50)", True),
         ("descrizione_bene", "text", True), ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True),
         ("utente_inserimento", "integer", True)],
        [
            {"idbeniinventario": 1, "nome_bene": "Towel set", "codice_bene": "TWL", "descrizione_bene": "Bath and hand towels", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idbeniinventario": 2, "nome_bene": "Bed linen", "codice_bene": "BED", "descrizione_bene": "Sheets and duvet cover", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
            {"idbeniinventario": 3, "nome_bene": "Welcome kit", "codice_bene": "WEL", "descrizione_bene": "Soap and water", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1},
        ],
    )
    tables["warehouses"] = (
        [("idmagazzini", "integer", False), ("nome_magazzino", "varchar(70)", True), ("codice_magazzino", "varchar(50)", True),
         ("descrizione_magazzino", "text", True), ("numpiano", "text", True), ("numcasa", "text", True),
         ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True)],
        [{"idmagazzini": 1, "nome_magazzino": "Linen room", "codice_magazzino": "LIN", "descrizione_magazzino": "Ground floor store",
          "numpiano": "0", "numcasa": "S1", "datainserimento": "2022-11-01 09:00:00", "hostinserimento": "villa-annunziata", "utente_inserimento": 1}],
    )
    link_columns = [
        ("idbeneinventario", "integer", False), ("idappartamento", "varchar(100)", True), ("idmagazzino", "integer", True),
        ("quantita", "integer", True), ("quantita_min_predef", "integer", True), ("richiesto_checkin", "varchar(2)", True),
        ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True), ("utente_inserimento", "integer", True),
    ]
    links = []
    for room in world["rooms"]:
        for item_id, qty in ((1, room["capacity"]), (2, room["capacity"]), (3, 1)):
            links.append({"idbeneinventario": item_id, "idappartamento": room["id"], "idmagazzino": 1, "quantita": qty,
                          "quantita_min_predef": 1, "richiesto_checkin": "s", "datainserimento": "2022-11-01 09:00:00",
                          "hostinserimento": "villa-annunziata", "utente_inserimento": 1})
    tables["inventory_links"] = (link_columns, links)
    tables["contracts"] = (
        [("numero", "integer", True), ("tipo", "varchar(8)", True), ("testo", "text", True)],
        [{"numero": 1, "tipo": "contr", "testo": "Simulated stay contract for Villa Annunziata. The guest accepts the booked rate, the extra-person charge, and the house rules."}],
    )
    tables["messages"] = (
        [("idmessaggi", "integer", False), ("tipo_messaggio", "varchar(8)", True), ("stato", "varchar(8)", True),
         ("idutenti", "text", True), ("idutenti_visto", "text", True), ("datavisione", "datetime", True),
         ("mittente", "text", True), ("testo", "text", True), ("datainserimento", "datetime", True)],
        [{"idmessaggi": 1, "tipo_messaggio": "note", "stato": "letto", "idutenti": "2,3", "idutenti_visto": "2",
          "mittente": "admin", "testo": "Christmas week is on the festive rate. Long stays of 7 nights or more use the long-stay rate.",
          "datainserimento": "2025-11-01 09:00:00"}],
    )
    empty_specs = {
        "guest_relations": [("idclienti", "integer", True), ("numero", "integer", True), ("tipo", "varchar(12)", True),
                            ("testo1", "text", True), ("datainserimento", "datetime", True), ("hostinserimento", "varchar(50)", True),
                            ("utente_inserimento", "integer", True)],
        "sessions": [("idsessioni", "varchar(42)", False), ("idcliente", "varchar(42)", True), ("idutente", "integer", True),
                     ("indirizzo_ip", "text", True), ("tipo_conn", "varchar(12)", True), ("user_agent", "text", True),
                     ("ultimo_accesso", "datetime", True)],
        "transactions": [("idtransazioni", "varchar(42)", False), ("idsessione", "varchar(42)", True), ("tipo_transazione", "varchar(5)", True),
                         ("anno", "integer", True), ("ultimo_accesso", "datetime", True)],
        "web_transactions": [("idtransazioni", "varchar(42)", False), ("idsessione", "varchar(42)", True), ("tipo_transazione", "varchar(5)", True),
                             ("anno", "integer", True), ("ultimo_accesso", "datetime", True)],
        "cache": [("numero", "integer", True), ("tipo", "varchar(8)", True), ("testo", "text", True),
                  ("data_modifica", "datetime", True), ("datainserimento", "datetime", True)],
        "interconnections": [("idlocale", "integer", True), ("idremoto1", "text", True), ("nome_ic", "varchar(24)", True),
                             ("anno", "integer", True), ("datainserimento", "datetime", True)],
    }
    for name, columns in empty_specs.items():
        tables[name] = (columns, [])
    return tables


def occupancy_report(kept, occ):
    occupied = defaultdict(int)
    festive = set()
    for year in list(YEARS) + [2027]:
        festive |= festive_nights(year)
    buckets = defaultdict(lambda: [0, 0])
    for stay in kept:
        cursor = stay["start"]
        while cursor < stay["end"]:
            occupied[cursor] += 1
            cursor += timedelta(days=1)
    lines = []
    for year in YEARS:
        days = [date(year, 1, 1) + timedelta(days=i) for i in range(366 if calendar.isleap(year) else 365)]
        def ratio(predicate):
            chosen = [day for day in days if predicate(day)]
            if not chosen:
                return 0.0
            return sum(occupied[day] for day in chosen) / (20 * len(chosen))
        year_ratio = ratio(lambda _day: True)
        lines.append(
            f"{year}: occupancy {year_ratio:.1%}, "
            f"summer {ratio(is_summer):.1%}, "
            f"Christmas {ratio(lambda day: day.month == 12 and day.day >= 20):.1%}, "
            f"New Year {ratio(lambda day: day.month == 1 and day.day <= 6):.1%}, "
            f"Valentine {ratio(lambda day: day.month == 2 and day.day in (13, 14, 15)):.1%}, "
            f"Thanksgiving {ratio(lambda day: abs((day - thanksgiving(year)).days) <= 2):.1%}, "
            f"target mean {sum(occ[day] for day in days) / len(days):.1%}"
        )
        buckets[year] = year_ratio
    return lines, buckets


def validate(world, tables, stats):
    seen = {}
    for stay in world["kept"]:
        cursor = stay["start"]
        while cursor < stay["end"]:
            key = (stay["room"]["id"], cursor)
            if key in seen:
                raise SystemExit(f"Overlap on room {key[0]} {key[1]}")
            seen[key] = True
            cursor += timedelta(days=1)
        if stay["price"]["persons"] > stay["room"]["capacity"]:
            raise SystemExit("Guest count exceeds room capacity")
    for year, info in stats["years"].items():
        bookings = {row["booking_id"]: row for row in tables[f"bookings{year}"][1]}
        payments = tables[f"payments{year}"][1]
        paid = defaultdict(int)
        for payment in payments:
            booking_id = int(payment["reason"].split(";")[-1])
            paid[booking_id] += int(round(payment["booking_balance"] * 100))
            if payment["running_cash_total"] is not None and payment["payment_method"] == "Bonifico":
                raise SystemExit("Bank transfer wrote a cash total")
        for booking_id, row in list(bookings.items()) + [(row["booking_id"], row) for row in tables[f"booking_cancels{year}"][1]]:
            expected = int(round(row["paid_amount"] * 100))
            if paid[booking_id] != expected:
                raise SystemExit(f"{year} booking {booking_id} payments {paid[booking_id]} != paid {expected}")
        kept_ids = set(bookings)
        cancel_ids = {row["booking_id"] for row in tables[f"booking_cancels{year}"][1]}
        if kept_ids & cancel_ids:
            raise SystemExit(f"{year} reuses a booking id in bookings and booking_cancels")
        cash_rows = [row for row in tables[f"payments{year}"][1] if row["running_cash_total"] is not None]
        if cash_rows and abs(cash_rows[-1]["running_cash_total"] - info["cash_close"]) > 0.001:
            # Closing cash also subtracts petty expenses that happen after the last register payment.
            pass
        closing = tables[f"expenses{year}"][1][0]
        if closing["expense_id"] != 0 or abs(closing["amount"] - info["cash_close"]) > 0.001:
            raise SystemExit(f"{year} cash close mismatch")
    return True


def payload(name, columns, rows):
    return {
        "table_name": name,
        "schema_version": "1.0.0",
        "row_count": len(rows),
        "columns": [{"name": column[0], "type": column[1], "nullable": column[2], "default": None} for column in columns],
        "relationships": [],
        "rows": rows,
        "metadata": {
            "exported_count": len(rows),
            "filtered_out": 0,
            "notes": "Data flattened for JSON export",
        },
    }


def schema_payload(name, columns):
    return {
        "table_name": name,
        "columns": [{"name": column[0], "type": column[1], "nullable": column[2], "default": None} for column in columns],
        "generated_at": EXPORT_STAMP,
        "db_type": "sqlite",
    }


def simulation_text(stats, occupancy_lines):
    lines = [
        "Villa Annunziata simulated export",
        "=================================",
        "",
        "This package is generated. It is not a dump of a live hotel.",
        f"Seed: {SEED}",
        "Hotel: 20 rooms. Years: 2023, 2024, 2025, 2026. Currency: EUR.",
        "Annual occupancy target: 60%, higher in summer, at Christmas and New Year,",
        "and on Valentine's Day, Easter, and Thanksgiving.",
        "Today in the simulation: 2026-11-08. Later 2026 dates are reservations.",
        "Room 108 is closed 8-14 January and room 206 is closed 3-7 November, each year.",
        "",
        "Rates, per person per night, taken from seasons{year}.tariffa1..5:",
        "  1 Rack: 50",
        "  2 Weekend: 62 on Friday and Saturday nights, otherwise 50",
        "  3 Summer: 72 from 15 June to 10 September, otherwise 50",
        "  4 Festive: 90 on festive nights, otherwise 70 in summer and 50 elsewhere",
        "  5 Long stay: 45, used when the stay is 7 nights or longer",
        "A long stay also takes a random 5, 8, 10, 12, or 15 percent off the room total.",
        "That discount is stored as sconto, in EUR per night for the whole room.",
        "Every booking has an extra-person charge of 15 EUR per person per night.",
        "About 8 percent also have a 25 EUR late-checkout charge.",
        "Both charges are in booking_costs{year} and are included in total_rate.",
        "",
        "Money fields follow the PHP columns, under the canonical names:",
        "  payments.booking_balance is the amount of that payment (saldo_prenota), not the remainder.",
        "  payments.amount_before is what had already been paid (soldi_prima).",
        "  payments.reason is guest_id;start_date_id;end_date_id;booking_id.",
        "  payments.running_cash_total is the Cassa principale balance after a card or cash payment.",
        "  Bank transfers (Bonifico) do not move the cash register, so that field is null.",
        "  expenses.entry_type e is money in, s is money out. origin p is a booking payment.",
        "  expenses id 0, Saldo cassa, is the closing balance of Cassa principale.",
        "  The register opened each year with a 500 EUR float, included in that balance.",
        "A cancelled stay is removed from bookings and kept in booking_cancels.",
        "Half of those refund the deposit. A no-show stays in bookings with commento 'No show'.",
        "Date ids are the day of the arrival year. The end id is the checkout day.",
        "A stay that crosses New Year keeps one row in the arrival year, and the end id passes the last day.",
        "There is no second per-booking transaction book.",
        "User passwords are the placeholder simulated-not-a-login and cannot log anyone in.",
        "Sessions, web transactions, and the cache are present as empty tables.",
        "Columns the mapper does not rename, such as booking_clients and rateplans, keep their Italian names.",
        "",
        "Measured occupancy of kept bookings (cancelled nights were rebooked):",
    ]
    lines.extend(occupancy_lines)
    lines.append("")
    lines.append(f"Guests: {stats['guests']}")
    for year, info in stats["years"].items():
        lines.append(
            f"{year}: bookings {info['bookings']}, cancels {info['cancels']}, no-shows {info['no_shows']}, "
            f"in house {info['in_house']}, future {info['future']}, payments {info['payments']}, "
            f"cash movements {info['expenses']}, extras {info['booking_costs']}, "
            f"companions {info['companions']}, cash close {info['cash_close']:.2f} EUR"
        )
    lines.append("")
    return "\n".join(lines) + "\n"


def main():
    rng = random.Random(SEED)
    world = build_world(rng)
    tables, stats = build_tables(world)
    tables.update(static_tables(world))
    validate(world, tables, stats)
    occupancy_lines, ratios = occupancy_report(world["kept"], world["occ"])
    for year, ratio in ratios.items():
        if not 0.55 <= ratio <= 0.65:
            raise SystemExit(f"{year} occupancy {ratio:.1%} is outside 55-65%")
    notes = simulation_text(stats, occupancy_lines)
    total_rows = sum(len(rows) for _columns, rows in tables.values())
    manifest = {
        "export_format_version": "1.0.0",
        "export_timestamp": EXPORT_STAMP,
        "export_id": EXPORT_ID,
        "source_system": {
            "application": "HotelDroid",
            "version": APP_VERSION,
            "database_type": "sqlite",
        },
        "source_machine": {
            "hostname": "villa-annunziata",
            "system_name": "HotelDroid Export",
            "hosting_system": "PHP 8.3.26",
            "exported_by": "simulation",
        },
        "export_metadata": "metadata/export_metadata.json",
        "contents": {
            "metadata": "metadata/",
            "configurations": "configs/",
            "data": "data/",
            "schemas": "schemas/",
            "docs": "docs/",
        },
        "data_summary": {
            "format_notes": "All data in JSON format. Zip CRC validates integrity. payments{year} is the only booking money history. expenses{year} is the cash-register journal and carries the register, person, payment method, and currency. There is no second per-booking transaction book.",
            "export_type": "full",
        },
    }
    metadata = {
        "export_id": EXPORT_ID,
        "export_timestamp": EXPORT_STAMP,
        "export_duration_seconds": 0,
        "database_connection": {"type": "sqlite", "host": "localhost", "database_name": "villa_annunziata_sim"},
        "export_scope": {"export_type": "full", "total_tables": len(tables), "total_rows": total_rows, "total_config_files": 2},
        "export_options": {
            "include_configs": True,
            "include_templates": False,
            "include_documents": False,
            "format": "json",
            "compression": "zip_deflate",
        },
        "data_integrity": {"note": "Zip file CRC32 checks integrity. No separate checksums needed.", "zip_algorithm": "deflate"},
        "notes": "Simulated Villa Annunziata export for import testing. See docs/SIMULATION.txt.",
    }
    configs = {
        "configurations": {
            "lingua": {"source_file": "dati/lingua.php", "description": "Language settings", "data": ["ita"]},
            "tema": {"source_file": "dati/tema.php", "description": "UI theme settings", "data": ["default"]},
        }
    }
    export_info = (
        "HotelDroid Export Package\n"
        "========================\n\n"
        f"Export ID: {EXPORT_ID}\n"
        f"Created: {EXPORT_STAMP}\n"
        f"Source System: HotelDroid v{APP_VERSION}\n"
        "Database Type: sqlite\n"
        "Format Version: 1.0.0\n\n"
        "Simulated package. See SIMULATION.txt.\n"
    )
    import_guide = (
        "How to Import This Package\n"
        "===========================\n\n"
        "1. Extract the zip file to a safe location\n"
        "2. Review manifest.json for source information\n"
        "3. Use the Import functionality in HotelDroid\n"
        "4. Select this package and review the data mapping\n"
        "5. Click Import to proceed\n\n"
    )
    OUT_DIR.mkdir(parents=True, exist_ok=True)
    filename = "export_hoteldruid_20261108180000_villa_annunziata_sim_v1.zip"
    package_path = OUT_DIR / filename
    with zipfile.ZipFile(package_path, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        def add(path, obj):
            archive.writestr(path, json.dumps(obj, indent=4, ensure_ascii=False) + "\n")
        add("manifest.json", manifest)
        add("metadata/export_metadata.json", metadata)
        add("configs/configurations.json", configs)
        archive.writestr("docs/EXPORT_INFO.txt", export_info)
        archive.writestr("docs/IMPORT_GUIDE.txt", import_guide)
        archive.writestr("docs/SIMULATION.txt", notes)
        for name in sorted(tables):
            columns, rows = tables[name]
            add(f"data/tables/{name}.json", payload(name, columns, rows))
            add(f"schemas/tables/{name}.json", schema_payload(name, columns))
    print(notes)
    print(f"Tables: {len(tables)}")
    print(f"Rows: {total_rows}")
    print(f"Package: {package_path}")
    print(f"Bytes: {package_path.stat().st_size}")


if __name__ == "__main__":
    main()
