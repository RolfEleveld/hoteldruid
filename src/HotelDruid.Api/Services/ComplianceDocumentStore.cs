using System.Text;
using System.Text.Json;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;

namespace HotelDruid.Api.Services;

/// <summary>
/// File-based privacy operations over generated compliance documents.
/// Uses stored segment indexes, so privacy and retention work even after a country pack is disabled.
/// </summary>
public sealed class ComplianceDocumentStore(string dataRoot)
{
    public const string PrivacyCollection = "compliance_documents";
    internal static readonly object Gate = new();

    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    internal sealed record Entry(string BasePath, ComplianceDocumentRecord Record, ComplianceDocumentPrivacy Privacy);

    internal List<Entry> FindForClient(string? clientId)
    {
        var result = new List<Entry>();
        if (string.IsNullOrWhiteSpace(clientId))
            return result;
        lock (Gate)
        {
            foreach (var entry in ReadAll())
            {
                if (entry.Privacy.Segments.Any(s => HasClient(s, clientId)) && File.Exists(entry.BasePath + ".payload"))
                    result.Add(entry);
            }
        }
        return result;
    }

    internal List<ComplianceSubjectExport> ExportForClient(string? clientId)
    {
        var result = new List<ComplianceSubjectExport>();
        if (string.IsNullOrWhiteSpace(clientId))
            return result;
        lock (Gate)
        {
            foreach (var entry in FindForClient(clientId))
            {
                var content = File.ReadAllText(entry.BasePath + ".payload");
                var fragments = entry.Privacy.Segments
                    .Where(s => HasClient(s, clientId) && !s.Opaque)
                    .Select(s => content.Substring(s.Start, s.Length).Trim())
                    .ToList();
                result.Add(new ComplianceSubjectExport(
                    entry.Record.DocumentId,
                    entry.Record.CountryCode,
                    entry.Record.ObligationId,
                    entry.Record.Format,
                    entry.Record.GeneratedAtUtc,
                    entry.Record.PeriodFrom,
                    entry.Record.PeriodTo,
                    fragments));
            }
        }
        return result;
    }

    internal List<PrivacyDataLocationDto> LocationsForClient(string? clientId, DateOnly asOf)
        => FindForClient(clientId).Select(entry =>
        {
            var hold = ActiveHold(entry.Privacy, asOf);
            var id = Path.GetRelativePath(Path.Combine(dataRoot, "compliance"), entry.BasePath).Replace('\\', '/');
            return new PrivacyDataLocationDto(
                Category: PrivacyRecordCategory.GuestRegistration,
                Collection: PrivacyCollection,
                RecordId: id,
                Summary: $"Compliance document {entry.Record.FileName}",
                ReferenceDate: entry.Record.PeriodTo,
                PersonalFields: ["complianceDocument"],
                HasLegalHold: hold is not null,
                Holds: hold is null ? [] : [hold],
                ProposedEraseAction: hold is null ? PrivacyEraseAction.Anonymize : PrivacyEraseAction.Retain);
        }).ToList();

    internal bool EraseClient(string locationId, string? clientId, DateOnly asOf)
    {
        if (string.IsNullOrWhiteSpace(clientId))
            return false;
        var root = Path.GetFullPath(Path.Combine(dataRoot, "compliance"));
        var basePath = Path.GetFullPath(Path.Combine(root, locationId.Replace('/', Path.DirectorySeparatorChar)));
        if (!basePath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("Invalid compliance document path.");

        lock (Gate)
        {
            var entry = ReadEntry(basePath + ".privacy.json");
            if (entry is null || !File.Exists(basePath + ".payload"))
                return false;
            if (ActiveHold(entry.Privacy, asOf) is not null)
                return false;

            var content = File.ReadAllText(basePath + ".payload");
            var builder = new StringBuilder();
            var remaining = new List<ComplianceDocumentSegment>();
            var cursor = 0;
            var changed = false;

            foreach (var segment in entry.Privacy.Segments.OrderBy(s => s.Start))
            {
                if (segment.Start < cursor || segment.Length < 0 || segment.Start + segment.Length > content.Length)
                    throw new InvalidOperationException("Compliance document privacy index is invalid.");
                builder.Append(content, cursor, segment.Start - cursor);

                if (!HasClient(segment, clientId))
                {
                    remaining.Add(new ComplianceDocumentSegment
                    {
                        ClientIds = segment.ClientIds,
                        Start = builder.Length,
                        Length = segment.Length,
                        Opaque = segment.Opaque
                    });
                    builder.Append(content, segment.Start, segment.Length);
                }
                else
                {
                    if (segment.Opaque)
                    {
                        Delete(basePath);
                        return true;
                    }
                    changed = true;
                }
                cursor = segment.Start + segment.Length;
            }

            if (!changed)
                return false;

            builder.Append(content, cursor, content.Length - cursor);
            if (remaining.Count == 0)
            {
                Delete(basePath);
                return true;
            }

            entry.Privacy.Segments = remaining;
            WriteAtomic(basePath + ".payload", builder.ToString());
            WriteAtomic(basePath + ".privacy.json", JsonSerializer.Serialize(entry.Privacy, JsonOptions));
            var updated = entry.Record with { Status = "privacy-redacted" };
            WriteAtomic(basePath + ".meta.json", JsonSerializer.Serialize(updated, JsonOptions));
            return true;
        }
    }

    internal int PurgeExpired(DateOnly asOf, DateOnly generalCutoff)
    {
        lock (Gate)
        {
            var removed = 0;
            foreach (var entry in ReadAll())
            {
                var expired = entry.Privacy.DeleteAfter is DateOnly until
                    ? until < asOf
                    : entry.Record.PeriodTo < generalCutoff;
                if (expired)
                {
                    Delete(entry.BasePath);
                    removed++;
                }
            }
            return removed;
        }
    }

    private List<Entry> ReadAll()
    {
        var root = Path.Combine(dataRoot, "compliance");
        var result = new List<Entry>();
        if (!Directory.Exists(root))
            return result;
        foreach (var file in Directory.EnumerateFiles(root, "*.privacy.json", SearchOption.AllDirectories))
        {
            var entry = ReadEntry(file);
            if (entry is not null)
                result.Add(entry);
        }
        return result;
    }

    private static Entry? ReadEntry(string privacyPath)
    {
        if (!File.Exists(privacyPath))
            return null;
        var basePath = privacyPath[..^".privacy.json".Length];
        var metaPath = basePath + ".meta.json";
        if (!File.Exists(metaPath))
            return null;
        var record = JsonSerializer.Deserialize<ComplianceDocumentRecord>(File.ReadAllText(metaPath), JsonOptions);
        var privacy = JsonSerializer.Deserialize<ComplianceDocumentPrivacy>(File.ReadAllText(privacyPath), JsonOptions);
        return record is null || privacy is null ? null : new Entry(basePath, record, privacy);
    }

    private static PrivacyRetentionHold? ActiveHold(ComplianceDocumentPrivacy privacy, DateOnly asOf)
        => privacy.LegalHold is { } hold && (hold.RetainUntil is null || hold.RetainUntil >= asOf) ? hold : null;

    private static bool HasClient(ComplianceDocumentSegment segment, string clientId)
        => segment.ClientIds.Contains(clientId, StringComparer.OrdinalIgnoreCase);

    internal static void WriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }

    internal static void WriteAtomicBytes(string path, byte[] bytes)
    {
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, path, overwrite: true);
    }

    private static void Delete(string basePath)
    {
        File.Delete(basePath + ".payload");
        File.Delete(basePath + ".meta.json");
        File.Delete(basePath + ".privacy.json");
    }
}

public sealed record ComplianceSubjectExport(
    string DocumentId,
    string CountryCode,
    string ObligationId,
    string Format,
    DateTime GeneratedAtUtc,
    DateOnly PeriodFrom,
    DateOnly PeriodTo,
    List<string> Records);
