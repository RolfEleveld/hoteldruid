using System.Globalization;
using System.Text.RegularExpressions;

namespace HotelDruid.Api.Services;

/// <summary>
/// Checks a reply against the hotel text that was actually read.
/// A larger model keeps more of its own sentences, because those sentences stay inside that text.
/// A sentence that adds a figure or a name the hotel did not return is dropped.
/// </summary>
public static partial class AskGrounding
{
    public const string Ungrounded = "That reply was not in the hotel record.";

    private static readonly HashSet<string> Words = new(StringComparer.OrdinalIgnoreCase)
    {
        "The", "That", "This", "These", "Those", "There", "Then", "Still", "Room", "Rooms", "Guest", "Guests",
        "Deposit", "Deposits", "Payment", "Payments", "Hotel", "Cash", "Card", "Transfer", "Today", "Yesterday",
        "Tomorrow", "Which", "Stay", "Stays", "Check", "Confirmed", "Arrivals", "Departures", "Balance",
        "Charges", "Extras", "Recorded", "Yes", "No", "EUR", "Euro", "Euros", "Nothing", "Something",
        "Already", "Held", "Collected", "Cover", "Covers", "Covered", "Remain", "Remains", "Remaining",
        "Amount", "Due", "Total", "Invoice", "Booking", "Bookings", "Open", "Would", "Could", "Can",
        "Arrival", "Form", "Expected", "Count", "People", "Fill", "Checked",
        "Does", "Did", "Not", "And", "For", "With", "From", "Her", "His", "She", "They", "Two", "One",
        "What", "When", "Where", "Who", "Please", "Desk", "Screen", "Night", "Leaving", "Arriving",
        "El", "La", "Los", "Las", "Un", "Una", "Que", "Qué", "Hoy", "Aún", "Aun", "Todavía", "Nada",
        "Estancia", "Huésped", "Huesped", "Huéspedes", "Huespedes", "Depósito", "Deposito", "Pago", "Pagos",
        "Habitación", "Habitacion", "Habitaciones", "Pendiente", "Importe", "Saldo", "Queda", "Quedan",
        "Tiene", "Tienen", "Esta", "Este", "Estos", "Estas", "Hay", "Falta", "Faltan", "Cubre", "Cubren",
        "Mañana", "Manana", "Ayer", "Ahora", "Cuál", "Cual", "Quién", "Quien", "Dónde", "Donde",
        "Cuándo", "Cuando", "Cómo", "Como", "Para", "Pero", "Porque", "También", "Tambien", "Después",
        "Despues", "Antes", "Sobre", "Según", "Segun", "Puede", "Podría", "Podria", "Debe", "Debo",
        "Hacer", "Cobrar", "Tomar", "Registrar", "Factura", "Llegada", "Llegadas", "Salida", "Salidas",
        "Noche", "Pantalla", "Recepción", "Recepcion", "Efectivo", "Tarjeta", "Transferencia",
        "Persona", "Personas", "Formulario", "Entrada", "Saldo", "Resto", "Restante", "Cobrado",
        "Retenido", "Retenida", "Cubierto", "Cubierta", "Nada", "Algo", "Todo", "Toda", "Todos",
        "Il", "Lo", "Gli", "Le", "Un", "Una", "Che", "Oggi", "Ancora", "Niente", "Soggiorno", "Ospite",
        "Ospiti", "Deposito", "Pagamento", "Pagamenti", "Camera", "Camere", "Stanza", "Stanze",
        "Questa", "Questo", "Queste", "Questi", "Sono", "Rimane", "Restano", "Dovuto", "Dovuta",
        "Importo", "Domani", "Ieri", "Adesso", "Anche", "Quando", "Dove", "Chi", "Quale", "Quali",
        "Dopo", "Prima", "Può", "Puo", "Deve", "Fattura", "Arrivo", "Arrivi", "Partenza", "Partenze",
        "Notte", "Schermo", "Contanti", "Carta", "Bonifico", "Modulo", "Resto", "Restante",
        "Incassare", "Incassato", "Trattenuto", "Trattenuta", "Coperto", "Coperta", "Saldo",
        "Der", "Die", "Das", "Den", "Dem", "Des", "Ein", "Eine", "Einen", "Einem", "Einer",
        "Und", "Oder", "Nicht", "Noch", "Schon", "Heute", "Gestern", "Morgen", "Jetzt",
        "Zimmer", "Gast", "Gäste", "Gaste", "Zahlung", "Zahlungen", "Anzahlung", "Rechnung",
        "Ankunft", "Ankünfte", "Ankunfte", "Abreise", "Abreisen", "Aufenthalt", "Aufenthalte",
        "Hotel", "Betrag", "Rest", "Offen", "Gesamt", "Person", "Personen", "Formular",
        "Bildschirm", "Empfang", "Karte", "Überweisung", "Uberweisung", "Bar", "Bleibt",
        "Bleiben", "Nacht", "Bitte", "Welche", "Welcher", "Welches", "Wer", "Was", "Wo",
        "Wann", "Warum", "Kann", "Könnte", "Konnte", "Muss", "Soll", "Wird", "Wurde",
        "Sind", "Ist", "Hat", "Haben", "Kein", "Keine", "Nichts", "Etwas", "Alles",
        "Saldo", "Summe", "Fällig", "Fallig", "Bezahlt", "Gehalten", "Gedeckt"
    };

    public static string? Keep(string? spoken, string evidence)
    {
        if (string.IsNullOrWhiteSpace(spoken))
            return null;
        var known = Numbers(evidence);
        var sentences = Sentence().Split(spoken.Trim());
        var kept = new List<string>();
        foreach (var sentence in sentences)
        {
            var text = sentence.Trim();
            if (text.Length == 0)
                continue;
            if (SentenceHolds(text, evidence, known))
                kept.Add(text);
        }

        if (kept.Count == 0)
            return Ungrounded;
        return string.Join(" ", kept);
    }

    /// <summary>
    /// A larger model answers in its own words and still names the guest or a figure from the stay that was read.
    /// </summary>
    public static bool Uses(string? spoken, string? facts)
    {
        if (string.IsNullOrWhiteSpace(spoken) || string.IsNullOrWhiteSpace(facts))
            return false;
        foreach (Match match in NumberToken().Matches(facts))
        {
            if (match.Value.IndexOfAny(['.', ',']) >= 0 && spoken.Contains(match.Value, StringComparison.Ordinal))
                return true;
        }

        foreach (Match match in NameToken().Matches(facts))
        {
            if (Words.Contains(match.Value))
                continue;
            if (spoken.Contains(match.Value, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    /// <summary>A question is read. An instruction may change the stay.</summary>
    public static bool MayChange(string question)
    {
        var value = question.Trim();
        if (value.EndsWith('?'))
            return false;
        var lower = value.ToLowerInvariant();
        return !lower.Contains("check if") && !lower.Contains("whether") && !lower.Contains("can ")
            && !lower.Contains("could ") && !lower.Contains("would ") && !lower.Contains("cover");
    }

    public static bool AmountWasSaid(string question, string? amount)
    {
        if (string.IsNullOrWhiteSpace(amount))
            return false;
        if (!decimal.TryParse(amount.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            return false;
        return Numbers(question).Contains(value);
    }

    public static bool IdWasRead(string? id, string evidence)
        => !string.IsNullOrWhiteSpace(id) && evidence.Contains(id, StringComparison.Ordinal);

    private static bool SentenceHolds(string sentence, string evidence, HashSet<decimal> known)
    {
        foreach (Match match in NumberToken().Matches(sentence))
        {
            if (!decimal.TryParse(match.Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                continue;
            if (value < 10 && match.Value.IndexOfAny(['.', ',']) < 0)
                continue;
            if (!NumberIsKnown(value, known))
                return false;
        }

        foreach (Match match in NameToken().Matches(sentence))
        {
            var word = match.Value;
            if (Words.Contains(word))
                continue;
            if (!evidence.Contains(word, StringComparison.OrdinalIgnoreCase))
                return false;
        }

        if (Denies(sentence) && !Denies(evidence))
            return false;
        return true;
    }

    private static bool Denies(string text)
    {
        var value = text.ToLowerInvariant();
        return value.Contains("not found") || value.Contains("no record") || value.Contains("does not exist")
            || value.Contains("no encontr") || value.Contains("non trovat") || value.Contains("nicht gefunden");
    }

    private static bool NumberIsKnown(decimal value, HashSet<decimal> known)
    {
        var claim = decimal.Round(value, 2);
        if (known.Contains(claim) || known.Contains(value))
            return true;
        foreach (var left in known)
        {
            foreach (var right in known)
            {
                if (decimal.Round(Math.Abs(left - right), 2) == claim)
                    return true;
                if (decimal.Round(left + right, 2) == claim)
                    return true;
            }
        }

        return false;
    }

    private static HashSet<decimal> Numbers(string text)
    {
        var known = new HashSet<decimal>();
        foreach (Match match in NumberToken().Matches(text))
        {
            if (decimal.TryParse(match.Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
                known.Add(decimal.Round(value, 2));
        }

        return known;
    }

    [GeneratedRegex(@"(?<=[\.!\?])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex Sentence();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberToken();

    [GeneratedRegex(@"\b\p{Lu}[\p{Ll}\p{M}'’-]{2,}\b", RegexOptions.CultureInvariant)]
    private static partial Regex NameToken();
}
