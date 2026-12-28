namespace HotelDruid.Shared;

/// <summary>
/// How this computer reaches a language model. The file sits outside the hotel
/// data folder. The desk reads it when the shell opens and does not call the model then.
/// </summary>
public sealed class AskSettings
{
    public bool Enabled { get; set; }
    public string Where { get; set; } = AskPlacement.Off;
    public string Interface { get; set; } = AskInterface.OpenAi;
    public string BaseUrl { get; set; } = "";
    public string Model { get; set; } = "";
    public bool HasKey { get; set; }
    public string? LastError { get; set; }
}

public sealed class AskQueryRequest
{
    public string? Text { get; set; }

    /// <summary>Earlier questions and the rows the hotel showed, kept in the browser.</summary>
    public List<AskMemoryTurn> History { get; set; } = [];

    /// <summary>The screen the clerk has open, such as /bookings.</summary>
    public string? Page { get; set; }

    /// <summary>The stay selected on that screen. This is where the question looks first.</summary>
    public string? BookingId { get; set; }

    /// <summary>The clerk's screen language: en, es, it, or de.</summary>
    public string? Language { get; set; }
}

/// <summary>
/// One earlier turn. Lines are the rows the desk drew, including the booking id.
/// </summary>
public sealed class AskMemoryTurn
{
    public string Question { get; set; } = "";
    public string? Reply { get; set; }
    public List<string> Lines { get; set; } = [];
}

/// <summary>
/// What the question bar draws. Rows carry the address of the stay, guest, or room.
/// The model does not write these addresses or the markup.
/// </summary>
public sealed class AskQueryResult
{
    public string? Reply { get; set; }
    public List<AskResultSection> Sections { get; set; } = [];
}

public sealed class AskResultSection
{
    public string Title { get; set; } = "";
    public string? Href { get; set; }
    public List<AskResultRow> Rows { get; set; } = [];
}

public sealed class AskResultRow
{
    public string Label { get; set; } = "";
    public string? Detail { get; set; }
    public string? Href { get; set; }
}

public sealed class AskSettingsUpdate
{
    public bool Enabled { get; set; }
    public string? Where { get; set; }
    public string? Interface { get; set; }
    public string? BaseUrl { get; set; }
    public string? Model { get; set; }

    /// <summary>Null keeps the stored key. Empty clears it.</summary>
    public string? ApiKey { get; set; }
}

public static class AskPlacement
{
    public const string Off = "off";
    public const string Local = "local";
    public const string Remote = "remote";

    public static bool Known(string? value) =>
        value is Off or Local or Remote;
}

public static class AskInterface
{
    public const string OpenAi = "openai";
    public const string Ollama = "ollama";

    public static bool Known(string? value) =>
        value is OpenAi or Ollama;
}
