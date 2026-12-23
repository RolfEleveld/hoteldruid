namespace HotelDruid.Manager;

public static class ResortStatus
{
    public static bool IsFailed(string? state)
        => state is "needs attention" or "rolled back";

    public static bool IsResort(ManagerDocument document)
        => string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase);

    public static string? TargetLabel(ManagerDocument document)
    {
        var healthy = document.Houses.Where(house => !IsFailed(house.State) && !string.IsNullOrWhiteSpace(house.InstalledLabel)).ToList();
        if (!string.IsNullOrWhiteSpace(document.LatestLabel)
            && healthy.Any(house => string.Equals(house.InstalledLabel, document.LatestLabel, StringComparison.OrdinalIgnoreCase)))
            return document.LatestLabel;

        var healthyLabels = healthy
            .Select(house => house.InstalledLabel!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (healthyLabels.Count == 1)
            return healthyLabels[0];
        if (healthy.Count > 0)
            return healthy.OrderByDescending(house => house.InstalledBuild).First().InstalledLabel;

        if (!string.IsNullOrWhiteSpace(document.LatestLabel))
            return document.LatestLabel;

        return document.Houses
            .Where(house => !string.IsNullOrWhiteSpace(house.InstalledLabel))
            .OrderByDescending(house => house.InstalledBuild)
            .Select(house => house.InstalledLabel)
            .FirstOrDefault();
    }

    public static bool CanBecomeIdle(ManagerDocument document, ManagerHouse house)
    {
        if (!IsResort(document))
            return true;

        var target = TargetLabel(document);
        return !string.IsNullOrWhiteSpace(target)
            && string.Equals(house.InstalledLabel, target, StringComparison.OrdinalIgnoreCase);
    }

    public static void RefreshMixed(ManagerDocument document)
    {
        if (!IsResort(document))
        {
            document.MixedState = null;
            document.MixedHouses = [];
            return;
        }

        var target = TargetLabel(document);
        var behindOrFailed = document.Houses
            .Where(house => IsFailed(house.State)
                || (!string.IsNullOrWhiteSpace(target)
                    && !string.Equals(house.InstalledLabel, target, StringComparison.OrdinalIgnoreCase)))
            .Select(house => house.Name)
            .ToList();
        var labels = document.Houses
            .Select(house => house.InstalledLabel ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (behindOrFailed.Count > 0 || labels.Count > 1)
        {
            document.MixedState = "needs attention";
            document.MixedHouses = behindOrFailed;
        }
        else
        {
            document.MixedState = null;
            document.MixedHouses = [];
        }
    }
}
