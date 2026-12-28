using System.Globalization;
using System.Text;

namespace HotelDruid.Api.Services;

/// <summary>
/// The clerk's language for a desk turn. The UI sends the screen language.
/// A question that is clearly Spanish, Italian, German, or English wins over that screen.
/// </summary>
public static class AskLanguage
{
    public const string English = "en";
    public const string Spanish = "es";
    public const string Italian = "it";
    public const string German = "de";

    public static string Resolve(string? requested, string? question)
    {
        var detected = Detect(question);
        if (detected is not null)
            return detected;
        return Normalize(requested);
    }

    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
            return English;
        var code = language.Trim().ToLowerInvariant();
        var cut = code.IndexOfAny(['-', '_', ',', ';']);
        if (cut > 0)
            code = code[..cut];
        return code is Spanish or Italian or German or English ? code : English;
    }

    public static string? Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var folded = Fold(text);
        var scores = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            [English] = Score(folded, EnglishMarks),
            [Spanish] = Score(folded, SpanishMarks),
            [Italian] = Score(folded, ItalianMarks),
            [German] = Score(folded, GermanMarks)
        };
        var best = scores.MaxBy(pair => pair.Value);
        if (best.Value <= 0)
            return null;
        var winners = scores.Count(pair => pair.Value == best.Value);
        return winners == 1 ? best.Key : null;
    }

    public static string DisplayName(string language) => Normalize(language) switch
    {
        Spanish => "Spanish",
        Italian => "Italian",
        German => "German",
        _ => "English"
    };

    public static string HotelUnread(string language) => Normalize(language) switch
    {
        Spanish => "El hotel no se leyó para eso.",
        Italian => "L'hotel non è stato letto per questo.",
        German => "Das Hotel wurde dafür nicht gelesen.",
        _ => "The hotel was not read for that."
    };

    public static string EmptyList(string language) => Normalize(language) switch
    {
        Spanish => "No hay nada en esa lista.",
        Italian => "Non c'è nulla in quell'elenco.",
        German => "Auf dieser Liste steht nichts.",
        _ => "Nothing is on that list."
    };

    public static string WhichStay(string language, int count) => Normalize(language) switch
    {
        Spanish => count.ToString(CultureInfo.InvariantCulture) + " huéspedes coinciden. ¿De qué estancia se trata?",
        Italian => count.ToString(CultureInfo.InvariantCulture) + " ospiti corrispondono. Di quale soggiorno si tratta?",
        German => count.ToString(CultureInfo.InvariantCulture) + " Gäste passen. Um welchen Aufenthalt geht es?",
        _ => count.ToString(CultureInfo.InvariantCulture) + " guests match. Which stay is this about?"
    };

    public static string RoomLabel(string language) => Normalize(language) switch
    {
        Spanish => "habitación",
        Italian => "camera",
        German => "Zimmer",
        _ => "room"
    };

    public static string StayFacts(
        string language,
        string? guest,
        string? room,
        string? arrival,
        string? departure,
        string? status,
        decimal stillDue,
        decimal depositHeld)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(guest))
            parts.Add(guest.Trim());
        if (!string.IsNullOrWhiteSpace(room))
            parts.Add(RoomLabel(language) + " " + room.Trim());
        if (!string.IsNullOrWhiteSpace(arrival))
            parts.Add(arrival + " to " + departure);
        if (!string.IsNullOrWhiteSpace(status))
            parts.Add(status);
        var due = stillDue.ToString("0.00", CultureInfo.InvariantCulture);
        var held = depositHeld.ToString("0.00", CultureInfo.InvariantCulture);
        parts.Add(TotalDueLine(language, due));
        parts.Add(DepositHeldLine(language, held));
        return string.Join(" ", parts);
    }

    public static string AccountReply(
        string language,
        string stayTotal,
        string extras,
        string payments,
        string depositHeld,
        string currency,
        string stillDue) => Normalize(language) switch
    {
        Spanish => "La estancia es " + stayTotal + " y los extras son " + extras + ". Los pagos de " + payments + " y el depósito de la tarifa de " + depositHeld + " ya están en el saldo. El total pendiente es " + currency + " " + stillDue + ".",
        Italian => "Il soggiorno è " + stayTotal + " e gli extra sono " + extras + ". I pagamenti di " + payments + " e il deposito della tariffa di " + depositHeld + " sono già sul saldo. Il totale dovuto è " + currency + " " + stillDue + ".",
        German => "Der Aufenthalt ist " + stayTotal + " und die Extras sind " + extras + ". Zahlungen von " + payments + " und die Anzahlung auf den Tarif von " + depositHeld + " stehen schon auf dem Saldo. Offen sind " + currency + " " + stillDue + ".",
        _ => "The stay is " + stayTotal + " and extras are " + extras + ". Payments of " + payments + " and the deposit on the rate of " + depositHeld + " are already on the balance. Total due is " + currency + " " + stillDue + "."
    };

    public static string? ArrivalFormLine(string language, string? guest, string? room, int expected, int onForm)
    {
        if (expected <= 1 || onForm <= 0 || expected == onForm)
            return null;
        var who = string.IsNullOrWhiteSpace(guest) ? StayWord(language) : guest.Trim();
        var where = string.IsNullOrWhiteSpace(room) ? "" : ", " + RoomLabel(language) + " " + room.Trim();
        var expectedText = expected.ToString(CultureInfo.InvariantCulture);
        var onFormText = onForm.ToString(CultureInfo.InvariantCulture);
        return Normalize(language) switch
        {
            Spanish => who + " ya está en casa" + where + ". El formulario de llegada todavía necesita el número de huéspedes: se esperaban " + expectedText + " y el formulario tiene " + onFormText + ".",
            Italian => who + " è in casa" + where + ". Il modulo di arrivo ha ancora bisogno del numero di ospiti: ne erano attesi " + expectedText + " e il modulo ne ha " + onFormText + ".",
            German => who + " ist im Haus" + where + ". Das Ankunftsformular braucht noch die Gästezahl: erwartet waren " + expectedText + " und das Formular hat " + onFormText + ".",
            _ => who + " is checked in" + where + ". The arrival form still needs the guest count: " + expectedText + " were expected and the form has " + onFormText + "."
        };
    }

    public static string CheckedInFormLine(string language, string? guest, string? room, int onForm)
    {
        var who = string.IsNullOrWhiteSpace(guest) ? StayWord(language) : guest.Trim();
        var where = string.IsNullOrWhiteSpace(room) ? "" : ", " + RoomLabel(language) + " " + room.Trim();
        var count = onForm.ToString(CultureInfo.InvariantCulture);
        return Normalize(language) switch
        {
            Spanish => who + where + " ya está en casa. El formulario de llegada tiene " + count + " huéspedes.",
            Italian => who + where + " è in casa. Il modulo di arrivo ha " + count + " ospiti.",
            German => who + where + " ist im Haus. Das Ankunftsformular hat " + count + " Gäste.",
            _ => who + where + " is checked in. The arrival form has " + count + " guests."
        };
    }

    public static string ScreenStep(string language, string title) => Normalize(language) switch
    {
        Spanish => "Ese paso está en la pantalla de " + title.ToLowerInvariant() + ".",
        Italian => "Quel passaggio è nella schermata " + title.ToLowerInvariant() + ".",
        German => "Dieser Schritt ist auf dem Bildschirm " + title + ".",
        _ => "That step is on the " + title.ToLowerInvariant() + " screen."
    };

    private static string StayWord(string language) => Normalize(language) switch
    {
        Spanish => "La estancia",
        Italian => "Il soggiorno",
        German => "Der Aufenthalt",
        _ => "The stay"
    };

    private static string TotalDueLine(string language, string due) => Normalize(language) switch
    {
        Spanish => "Total pendiente EUR " + due + ".",
        Italian => "Totale dovuto EUR " + due + ".",
        German => "Offen EUR " + due + ".",
        _ => "Total due EUR " + due + "."
    };

    private static string DepositHeldLine(string language, string held) => Normalize(language) switch
    {
        Spanish => "El depósito de la tarifa EUR " + held + " ya está en el saldo.",
        Italian => "Il deposito della tariffa EUR " + held + " è già sul saldo.",
        German => "Die Anzahlung auf den Tarif EUR " + held + " steht schon auf dem Saldo.",
        _ => "Deposit on the rate EUR " + held + " is already on the balance."
    };

    private static int Score(string folded, string[] marks)
    {
        var score = 0;
        foreach (var mark in marks)
        {
            if (folded.Contains(mark, StringComparison.Ordinal))
                score++;
        }

        return score;
    }

    private static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var folded = new StringBuilder(decomposed.Length + 2);
        folded.Append(' ');
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
                continue;
            folded.Append(char.IsLetterOrDigit(ch) ? ch : ' ');
        }

        folded.Append(' ');
        return folded.ToString();
    }

    private static readonly string[] EnglishMarks =
    [
        " who ", " what ", " which ", " where ", " when ", " tomorrow ", " yesterday ",
        " today ", " guest ", " room ", " stay ", " payment ", " deposit ", " invoice ",
        " check in ", " check out ", " attend ", " please ", " the "
    ];

    private static readonly string[] SpanishMarks =
    [
        " quien ", " que ", " cual ", " donde ", " cuando ", " manana ", " ayer ",
        " hoy ", " huesped ", " habitacion ", " estancia ", " pago ", " deposito ",
        " factura ", " llegada ", " salida ", " atender ", " cobrar ", " huespedes "
    ];

    private static readonly string[] ItalianMarks =
    [
        " chi ", " cosa ", " quale ", " dove ", " quando ", " domani ", " ieri ",
        " oggi ", " ospite ", " camera ", " soggiorno ", " pagamento ", " deposito ",
        " fattura ", " arrivo ", " partenza ", " occuparmi ", " incassa ", " ospiti "
    ];

    private static readonly string[] GermanMarks =
    [
        " wer ", " was ", " welche ", " wo ", " wann ", " morgen ", " gestern ",
        " heute ", " gast ", " zimmer ", " aufenthalt ", " zahlung ", " anzahlung ",
        " rechnung ", " ankunft ", " abreise ", " erledigen ", " bitte ", " gaste "
    ];
}
