namespace HotelDruid.Client.Services;

public static class HotelBuildingCatalog
{
    public const string DefaultBuildingKey = "";

    public static string Key(string? houseNumber)
        => string.IsNullOrWhiteSpace(houseNumber) ? DefaultBuildingKey : houseNumber.Trim();

    public static List<string> FromRooms(IEnumerable<RoomDto> rooms)
        => rooms
            .Select(room => Key(room.HouseNumber))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(building => building, NaturalBuildingComparer.Instance)
            .ToList();

    public static string ResolveDefault(IReadOnlyList<string> buildings, string? preferred)
    {
        if (buildings.Count == 0)
        {
            return DefaultBuildingKey;
        }

        if (!string.IsNullOrWhiteSpace(preferred))
        {
            var match = buildings.FirstOrDefault(building =>
                string.Equals(building, preferred.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is not null)
            {
                return match;
            }
        }

        return buildings[0];
    }
}

public sealed class NaturalBuildingComparer : IComparer<string?>
{
    public static NaturalBuildingComparer Instance { get; } = new();

    public int Compare(string? left, string? right)
    {
        var leftEmpty = string.IsNullOrWhiteSpace(left);
        var rightEmpty = string.IsNullOrWhiteSpace(right);
        if (leftEmpty && rightEmpty)
        {
            return 0;
        }

        if (leftEmpty)
        {
            return 1;
        }

        if (rightEmpty)
        {
            return -1;
        }

        return CompareNatural(left!, right!);
    }

    private static int CompareNatural(string left, string right)
    {
        var leftParts = SplitNatural(left);
        var rightParts = SplitNatural(right);
        var maxParts = Math.Max(leftParts.Count, rightParts.Count);

        for (var index = 0; index < maxParts; index++)
        {
            if (index >= leftParts.Count)
            {
                return -1;
            }

            if (index >= rightParts.Count)
            {
                return 1;
            }

            var leftPart = leftParts[index];
            var rightPart = rightParts[index];
            var leftIsNumber = long.TryParse(leftPart, out var leftNumber);
            var rightIsNumber = long.TryParse(rightPart, out var rightNumber);

            if (leftIsNumber && rightIsNumber)
            {
                var numericCompare = leftNumber.CompareTo(rightNumber);
                if (numericCompare != 0)
                {
                    return numericCompare;
                }

                var lengthCompare = leftPart.Length.CompareTo(rightPart.Length);
                if (lengthCompare != 0)
                {
                    return lengthCompare;
                }

                continue;
            }

            var textCompare = StringComparer.OrdinalIgnoreCase.Compare(leftPart, rightPart);
            if (textCompare != 0)
            {
                return textCompare;
            }
        }

        return StringComparer.OrdinalIgnoreCase.Compare(left, right);
    }

    private static List<string> SplitNatural(string value)
    {
        var parts = new List<string>();
        var start = 0;
        while (start < value.Length)
        {
            var index = start;
            var digit = char.IsDigit(value[index]);
            index++;
            while (index < value.Length && char.IsDigit(value[index]) == digit)
            {
                index++;
            }

            parts.Add(value[start..index]);
            start = index;
        }

        return parts;
    }
}
