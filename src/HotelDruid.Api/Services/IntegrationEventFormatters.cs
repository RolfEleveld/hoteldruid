using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public sealed class EventFormatterRegistry
{
    private readonly Dictionary<string, IEventFormatter> _byFormat;
    private readonly IReadOnlyList<EventFormatDescriptor> _descriptors;

    public EventFormatterRegistry(IEnumerable<IEventFormatter> formatters)
    {
        _byFormat = new Dictionary<string, IEventFormatter>(StringComparer.OrdinalIgnoreCase);
        var list = new List<EventFormatDescriptor>();
        foreach (var formatter in formatters)
        {
            var key = formatter.Format.Trim().ToLowerInvariant();
            if (_byFormat.TryAdd(key, formatter))
                list.Add(new EventFormatDescriptor(key, formatter.ContentType, formatter.Description));
        }
        _descriptors = list.OrderBy(d => d.Format, StringComparer.Ordinal).ToList();
    }

    public IReadOnlyList<EventFormatDescriptor> List() => _descriptors;

    public IEventFormatter? Resolve(string? format)
    {
        var key = string.IsNullOrWhiteSpace(format) ? "json" : format.Trim().ToLowerInvariant();
        return _byFormat.TryGetValue(key, out var formatter) ? formatter : null;
    }

    public bool IsSupported(string? format) => Resolve(format) is not null;
}

public sealed class JsonEventFormatter : IEventFormatter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public string Format => "json";
    public string ContentType => "application/json; charset=utf-8";
    public string Description => "JSON event envelope format.";

    public string FormatSingle(IntegrationEventDto ev)
        => JsonSerializer.Serialize(ev, JsonOptions);

    public string FormatBatch(IReadOnlyList<IntegrationEventDto> events)
        => JsonSerializer.Serialize(new { count = events.Count, events }, JsonOptions);
}

public sealed class XmlEventFormatter : IEventFormatter
{
    public string Format => "xml";
    public string ContentType => "application/xml; charset=utf-8";
    public string Description => "XML event envelope format.";

    public string FormatSingle(IntegrationEventDto ev)
    {
        var doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            BuildEventElement(ev));
        return SerializeXml(doc);
    }

    public string FormatBatch(IReadOnlyList<IntegrationEventDto> events)
    {
        var root = new XElement("events",
            new XAttribute("count", events.Count),
            events.Select(BuildEventElement));
        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        return SerializeXml(doc);
    }

    private static XElement BuildEventElement(IntegrationEventDto ev)
    {
        var payloadElement = new XElement("payload");
        if (ev.Payload is not null)
        {
            foreach (var (key, value) in ev.Payload.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                payloadElement.Add(new XElement("field",
                    new XAttribute("name", key),
                    FormatPayloadValue(value)));
            }
        }

        return new XElement("event",
            new XElement("id", ev.Id),
            new XElement("eventType", ev.EventType),
            new XElement("source", ev.Source),
            new XElement("direction", ev.Direction),
            new XElement("occurredAtUtc", ev.OccurredAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            ev.EntityType is null ? null : new XElement("entityType", ev.EntityType),
            ev.EntityId is null ? null : new XElement("entityId", ev.EntityId),
            ev.CorrelationId is null ? null : new XElement("correlationId", ev.CorrelationId),
            ev.Actor is null ? null : new XElement("actor", ev.Actor),
            payloadElement);
    }

    private static string FormatPayloadValue(object? value) => value switch
    {
        null => string.Empty,
        string s => s,
        DateTime dt => dt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        JsonElement je => je.ValueKind == JsonValueKind.String ? (je.GetString() ?? string.Empty) : je.GetRawText(),
        _ => JsonSerializer.Serialize(value)
    };

    private static string SerializeXml(XDocument doc)
    {
        using var sw = new Utf8StringWriter();
        doc.Save(sw, SaveOptions.DisableFormatting);
        return sw.ToString();
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => Encoding.UTF8;
    }
}

public sealed class CsvEventFormatter : IEventFormatter
{
    private const string Header = "id,event_type,source,direction,occurred_at_utc,entity_type,entity_id,correlation_id,actor,payload_json";

    public string Format => "csv";
    public string ContentType => "text/csv; charset=utf-8";
    public string Description => "RFC 4180 CSV event export format.";

    public string FormatSingle(IntegrationEventDto ev)
        => Header + "\n" + BuildRow(ev);

    public string FormatBatch(IReadOnlyList<IntegrationEventDto> events)
    {
        var sb = new StringBuilder();
        sb.Append(Header);
        foreach (var ev in events)
        {
            sb.Append('\n');
            sb.Append(BuildRow(ev));
        }
        return sb.ToString();
    }

    private static string BuildRow(IntegrationEventDto ev)
    {
        var payloadJson = ev.Payload is { Count: > 0 } ? JsonSerializer.Serialize(ev.Payload) : "{}";
        return string.Join(",",
            Escape(ev.Id),
            Escape(ev.EventType),
            Escape(ev.Source),
            Escape(ev.Direction),
            Escape(ev.OccurredAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            Escape(ev.EntityType),
            Escape(ev.EntityId),
            Escape(ev.CorrelationId),
            Escape(ev.Actor),
            Escape(payloadJson));
    }

    private static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        if (!value.Contains(',') && !value.Contains('"') && !value.Contains('\n') && !value.Contains('\r'))
            return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }
}
