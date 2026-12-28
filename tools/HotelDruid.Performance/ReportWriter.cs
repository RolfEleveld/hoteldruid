using System.Text;

namespace HotelDruid.Performance;

static class ReportWriter
{
    public static string Write(MeasureReport local, MeasureReport resort, long belvedereSeconds, long resortSeconds)
    {
        var builder = new StringBuilder();
        builder.AppendLine("## Performance");
        builder.AppendLine();
        var when = string.IsNullOrWhiteSpace(resort.TakenAt) ? local.TakenAt : resort.TakenAt;
        var machine = string.IsNullOrWhiteSpace(resort.Machine) ? local.Machine : resort.Machine;
        builder.AppendLine($"Taken on {machine} at {when}. `deploy/build/test.ps1 -Performance` starts Hotel Belvedere on its own port, measures lookup and change, stops it, then does the same for Demo Beachfront. The ordinary test run does not start these hotels and does not include these numbers.");
        builder.AppendLine();
        if (belvedereSeconds >= 0)
            builder.AppendLine($"Writing Hotel Belvedere took {Format(belvedereSeconds * 1000)}.");
        if (resortSeconds >= 0)
            builder.AppendLine($"Writing Demo Beachfront took {Format(resortSeconds * 1000)}.");
        if (resort.CatchUpMilliseconds >= 0)
            builder.AppendLine($"The building desks caught up to the publisher in {Format(resort.CatchUpMilliseconds)}.");
        builder.AppendLine();
        builder.AppendLine("A lookup is the time until the whole list has arrived. The first lookup is the cold read. The same list is then asked again on the running desk. A change is the save and the following read of that same record. On the resort, the later columns are how long a subscriber took to show a change made on the publisher. A screen time starts when the desk is already open, except Home, which includes opening the program.");
        builder.AppendLine();
        builder.AppendLine("Generated hotels keep every guest, stay charge, and ledger line in its own file. A derived collection cache and a daily ledger snapshot let the cold full lists avoid one file open per row. If those derived files are missing or stale, the desk reads the row files and writes the derived files again.");
        builder.AppendLine();

        var columns = Columns(local, resort);
        builder.AppendLine("### Lookup");
        builder.AppendLine();
        builder.AppendLine(Header(columns));
        builder.AppendLine(Separator(columns.Count));
        var entities = local.Desks.FirstOrDefault()?.Lookups.Select(item => item.Entity).ToList()
            ?? resort.Desks.FirstOrDefault(desk => desk.Lookups.Count > 0)?.Lookups.Select(item => item.Entity).ToList()
            ?? [];
        foreach (var entity in entities)
            builder.AppendLine(LookupRow(entity, columns, again: false));
        builder.AppendLine();
        builder.AppendLine("### The same lookup again");
        builder.AppendLine();
        builder.AppendLine(Header(columns));
        builder.AppendLine(Separator(columns.Count));
        foreach (var entity in entities)
            builder.AppendLine(LookupRow(entity, columns, again: true));
        builder.AppendLine();

        builder.AppendLine("### Change");
        builder.AppendLine();
        builder.AppendLine("| Change | Belvedere | Publisher | Seen on north | Seen on the building desk |");
        builder.AppendLine("| --- | --- | --- | --- | --- |");
        foreach (var entity in new[] { "Room", "Guest", "Stay" })
        {
            var localChange = Change(local, "belvedere", entity) ?? Change(local, local.Desks.FirstOrDefault()?.Name, entity);
            var publisher = resort.Desks.FirstOrDefault(desk => desk.Role == "publisher") ?? resort.Desks.FirstOrDefault();
            var publisherChange = publisher is null ? null : Change(resort, publisher.Name, entity);
            var north = Seen(resort, entity, "north");
            var wing = resort.Propagations.FirstOrDefault(item =>
                item.Entity == entity && item.Validated && item.Error is null && !string.Equals(item.Destination, "north", StringComparison.OrdinalIgnoreCase));
            builder.AppendLine($"| {entity} | {ChangeCell(localChange)} | {ChangeCell(publisherChange)} | {PropagationCell(north)} | {PropagationCell(wing)} |");
        }
        builder.AppendLine();

        builder.AppendLine("### Screens");
        builder.AppendLine();
        var screenColumns = columns.Where(column => column.Desk.Screens.Count > 0).ToList();
        if (screenColumns.Count == 0)
        {
            builder.AppendLine("The screen run did not record a page.");
            builder.AppendLine();
        }
        else
        {
            builder.AppendLine("| Screen | " + string.Join(" | ", screenColumns.Select(column => column.Heading)) + " |");
            builder.AppendLine("| --- | " + string.Join(" | ", screenColumns.Select(_ => "---")) + " |");
            var names = screenColumns.SelectMany(column => column.Desk.Screens.Select(screen => screen.Name)).Distinct().ToList();
            foreach (var name in names)
            {
                var cells = screenColumns.Select(column =>
                {
                    var screen = column.Desk.Screens.FirstOrDefault(item => item.Name == name);
                    if (screen is null)
                        return "—";
                    var text = Format(screen.LookupMilliseconds);
                    if (screen.ChangeMilliseconds is not null)
                        text += $", change {Format(screen.ChangeMilliseconds.Value)}";
                    if (screen.Validated == false || screen.Error is not null)
                        text += " (not confirmed)";
                    return text;
                });
                builder.AppendLine("| " + name + " | " + string.Join(" | ", cells) + " |");
            }
            builder.AppendLine();
        }

        var checks = local.Checks.Concat(resort.Checks).Where(item => !string.IsNullOrWhiteSpace(item)).Distinct().ToList();
        if (checks.Count > 0)
        {
            builder.AppendLine("### What was confirmed");
            builder.AppendLine();
            foreach (var check in checks)
                builder.AppendLine("- " + check);
            builder.AppendLine();
        }

        return builder.ToString().TrimEnd() + Environment.NewLine;
    }

    public static void Replace(string path, string section)
    {
        const string start = "<!-- performance -->";
        const string end = "<!-- /performance -->";
        var body = File.Exists(path) ? File.ReadAllText(path).TrimEnd() : "";
        var block = start + Environment.NewLine + section + end;
        var startAt = body.IndexOf(start, StringComparison.Ordinal);
        var endAt = body.IndexOf(end, StringComparison.Ordinal);
        if (startAt >= 0 && endAt > startAt)
            body = body[..startAt] + block + body[(endAt + end.Length)..];
        else
            body = body + Environment.NewLine + Environment.NewLine + block;
        File.WriteAllText(path, body.TrimEnd() + Environment.NewLine);
    }

    sealed record Column(string Heading, DeskReport Desk);

    static List<Column> Columns(MeasureReport local, MeasureReport resort)
    {
        var columns = new List<Column>();
        if (local.Desks.FirstOrDefault() is { } belvedere)
            columns.Add(new Column("Belvedere", belvedere));
        foreach (var desk in resort.Desks.Where(desk => desk.Lookups.Count > 0 || desk.Screens.Count > 0))
        {
            var heading = desk.Role == "publisher" ? "Publisher" : desk.Name;
            columns.Add(new Column(heading, desk));
        }
        return columns;
    }

    static string Header(List<Column> columns)
        => "| Entity | " + string.Join(" | ", columns.Select(column => column.Heading)) + " |";

    static string Separator(int count)
        => "| --- | " + string.Join(" | ", Enumerable.Repeat("---", count)) + " |";

    static string LookupRow(string entity, List<Column> columns, bool again)
    {
        var cells = columns.Select(column =>
        {
            var source = again ? column.Desk.LookupsAgain : column.Desk.Lookups;
            var item = source.FirstOrDefault(lookup => lookup.Entity == entity);
            if (item is null)
                return "—";
            if (item.Error is not null)
                return "failed";
            return $"{Format(item.Milliseconds)} · {item.Count}";
        });
        return "| " + entity + " | " + string.Join(" | ", cells) + " |";
    }

    static ChangeReport? Change(MeasureReport report, string? desk, string entity)
        => desk is null ? null : report.Desks.FirstOrDefault(item => item.Name == desk)?.Changes.FirstOrDefault(item => item.Entity == entity);

    static PropagationReport? Seen(MeasureReport report, string entity, string destination)
        => report.Propagations.FirstOrDefault(item => item.Entity == entity && string.Equals(item.Destination, destination, StringComparison.OrdinalIgnoreCase) && item.Error != "This desk does not keep that building.");

    static string ChangeCell(ChangeReport? change)
    {
        if (change is null)
            return "—";
        if (!change.Validated)
            return "not confirmed";
        return Format(change.Milliseconds);
    }

    static string PropagationCell(PropagationReport? seen)
    {
        if (seen is null)
            return "—";
        if (!seen.Validated)
            return "not confirmed";
        if (seen.Error == "This desk does not keep that building.")
            return "other building";
        return Format(seen.Milliseconds);
    }

    static string Format(long milliseconds)
    {
        if (milliseconds < 0)
            return "—";
        if (milliseconds < 1000)
            return milliseconds + " ms";
        if (milliseconds < 60_000)
            return (milliseconds / 1000d).ToString("0.00") + " s";
        if (milliseconds < 3_600_000)
            return (milliseconds / 60_000d).ToString("0.0") + " min";
        return (milliseconds / 3_600_000d).ToString("0.00") + " h";
    }
}
