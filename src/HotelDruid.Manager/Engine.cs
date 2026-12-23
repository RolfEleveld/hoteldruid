using System.Diagnostics;

namespace HotelDruid.Manager;

public sealed class Engine
{
    private readonly ManagerStore _store;
    private readonly HouseRuntime _runtime;
    private readonly HttpClient _http;

    public Engine(ManagerStore store, HouseRuntime runtime, HttpClient http)
    {
        _store = store;
        _runtime = runtime;
        _http = http;
    }

    public async Task TickAsync(CancellationToken cancellationToken)
    {
        await RecoverAsync(cancellationToken);
        var document = _store.Load();
        if (CheckIsDue(document))
        {
            await CheckAsync(stageOnly: false, cancellationToken);
            return;
        }

        await RunDueSwitchesAsync(cancellationToken);
    }

    public async Task RecoverAsync(CancellationToken cancellationToken)
    {
        var document = _store.Load();
        foreach (var house in document.Houses)
        {
            var port = PublicPort(house);
            var https = UseHttps(document, house);
            var smoke = await _runtime.SmokeAsync(house, port, house.InstalledLabel ?? "", https, cancellationToken);
            if (smoke.Passed)
                continue;

            if (house.State is "switching" && _runtime.HasBuild(house.PreviousLabel))
            {
                await RollbackHouseAsync(document, house, cancellationToken);
                house.LastError = "The machine restarted during a switch. The previous build was started again.";
            }
            else if (!string.IsNullOrWhiteSpace(house.InstalledLabel))
            {
                var process = _runtime.StartHouse(document, house, house.InstalledLabel, port, standby: false, https);
                house.PublicPid = process.Id;
            }
        }
        _store.Save(document);
    }

    public async Task CheckAsync(bool stageOnly, CancellationToken cancellationToken)
    {
        var document = _store.Load();
        await RecoverAsync(cancellationToken);
        document = _store.Load();

        VersionFile version;
        try
        {
            var url = document.VersionUrl ?? "https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest/version.json";
            version = await Versioning.DownloadVersionAsync(_http, url, cancellationToken);
            document.LatestLabel = version.Label;
            document.LatestPublishedUtc = version.PublishedUtc;
            document.LastCheckFailed = false;
            document.LastCheckError = null;
        }
        catch (Exception ex)
        {
            document.LastCheckFailed = true;
            document.LastCheckError = ex.Message;
            document.LastCheckUtc = DateTime.UtcNow.ToString("o");
            document.NextCheckUtc = NextCheck(document).ToString("o");
            _store.Save(document);
            return;
        }

        document.LastCheckUtc = DateTime.UtcNow.ToString("o");
        document.NextCheckUtc = NextCheck(document).ToString("o");
        foreach (var house in document.Houses.Where(house => house.State == "idle" && Versioning.IsNoPreviousBuild(house.LastError)))
            house.LastError = null;
        _store.Save(document);

        var newer = document.Houses.Where(house => Versioning.IsNewer(house.InstalledBuild, version.Build)).ToList();
        if (newer.Count == 0)
        {
            await RunDueSwitchesAsync(cancellationToken);
            return;
        }

        try
        {
            await DownloadAndUnpackAsync(document, version, cancellationToken);
        }
        catch (Exception ex)
        {
            document = _store.Load();
            document.LastCheckFailed = true;
            document.LastCheckError = ex.Message;
            foreach (var house in newer)
            {
                house.State = "idle";
                house.LastError = ex.Message;
            }
            _store.Save(document);
            return;
        }

        if (string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase))
            await StageResortAsync(document, version, cancellationToken);
        else
        {
            foreach (var house in newer)
                await StageHouseAsync(document, house, version, cancellationToken);
        }

        document = _store.Load();
        if (!stageOnly && document.AutoUpdate)
            await SwitchAsync(null, cancellationToken);
        else
            await RunDueSwitchesAsync(cancellationToken);
    }

    public async Task SwitchAsync(string? houseName, CancellationToken cancellationToken)
    {
        var document = _store.Load();
        if (string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(houseName))
        {
            await SwitchResortAsync(document, cancellationToken);
            return;
        }

        var houses = document.Houses
            .Where(house => string.IsNullOrWhiteSpace(houseName) || string.Equals(house.Name, houseName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var switched = false;
        foreach (var house in houses)
        {
            var staged = house.StagedLabel;
            await SwitchHouseAsync(document, house, cancellationToken);
            if (!string.IsNullOrWhiteSpace(staged) && house.State == "idle" && string.IsNullOrWhiteSpace(house.StagedLabel))
                switched = true;
        }
        if (switched)
            ClearStaleNoPreviousBuild(document);
        _store.Save(document);
    }

    public async Task RetestAsync(string? houseName, CancellationToken cancellationToken)
    {
        var document = _store.Load();
        foreach (var house in document.Houses.Where(h => string.IsNullOrWhiteSpace(houseName) || string.Equals(h.Name, houseName, StringComparison.OrdinalIgnoreCase)))
        {
            var https = UseHttps(document, house);
            var port = PublicPort(house);
            var failedSwitchSmoke = house.SwitchSmoke;
            var keepFailedSwitch = ResortStatus.IsFailed(house.State) || !ResortStatus.CanBecomeIdle(document, house);
            var retestSmoke = await _runtime.SmokeAsync(house, port, house.InstalledLabel ?? "", https, cancellationToken);
            if (!retestSmoke.Passed && !string.IsNullOrWhiteSpace(house.InstalledLabel))
            {
                var running = _runtime.ProcessIsRunning(house);
                var answering = running && await _runtime.AnswersAsync(port, https, cancellationToken);
                if (!running || !answering)
                {
                    _runtime.StopHouse(house);
                    var process = _runtime.StartHouse(document, house, house.InstalledLabel, port, standby: false, https);
                    house.PublicPid = process.Id;
                    retestSmoke = await _runtime.SmokeAsync(house, port, house.InstalledLabel, https, cancellationToken);
                }
            }

            house.SwitchSmoke = retestSmoke;
            // A restart must not clear a failed house that is still behind the resort build.
            if (retestSmoke.Passed
                && ResortStatus.IsFailed(house.State)
                && ResortStatus.CanBecomeIdle(document, house))
            {
                house.State = "idle";
                house.LastError = null;
            }
            else if (retestSmoke.Passed && house.State == "idle" && Versioning.IsNoPreviousBuild(house.LastError))
            {
                house.LastError = null;
            }
            else if (keepFailedSwitch && failedSwitchSmoke is not null)
            {
                house.SwitchSmoke = failedSwitchSmoke;
            }
        }
        ResortStatus.RefreshMixed(document);
        _store.Save(document);
    }

    public async Task RetryAsync(string? houseName, CancellationToken cancellationToken)
    {
        var document = _store.Load();
        foreach (var house in document.Houses.Where(h => string.IsNullOrWhiteSpace(houseName) || string.Equals(h.Name, houseName, StringComparison.OrdinalIgnoreCase)))
        {
            if (string.IsNullOrWhiteSpace(house.StagedLabel) && string.IsNullOrWhiteSpace(document.LatestLabel))
                continue;
            var label = house.StagedLabel ?? document.LatestLabel!;
            var previousLabel = house.InstalledLabel;
            var previousBuild = house.InstalledBuild;
            _runtime.StopHouse(house);
            Process? process = null;
            try
            {
                process = _runtime.StartHouse(document, house, label, PublicPort(house), standby: false, UseHttps(document, house), house.ForceSmokeFailure);
                house.PublicPid = process.Id;
            }
            catch (Exception ex)
            {
                house.PublicPid = null;
                house.LastError = ex.Message;
                house.State = "needs attention";
                continue;
            }

            house.SwitchSmoke = await _runtime.SmokeAsync(house, PublicPort(house), label, UseHttps(document, house), cancellationToken);
            if (house.SwitchSmoke.Passed)
            {
                house.PreviousLabel = previousLabel;
                house.PreviousBuild = previousBuild;
                house.InstalledLabel = label;
                house.InstalledBuild = house.StagedBuild > 0 ? house.StagedBuild : ParseBuild(label);
                house.State = "idle";
                house.LastError = null;
            }
            else
            {
                _runtime.StopHouse(house);
                if (!string.IsNullOrWhiteSpace(previousLabel))
                {
                    var restored = _runtime.StartHouse(document, house, previousLabel, PublicPort(house), standby: false, UseHttps(document, house));
                    house.PublicPid = restored.Id;
                }
                house.InstalledLabel = previousLabel;
                house.InstalledBuild = previousBuild;
                house.State = "needs attention";
                house.LastError = house.SwitchSmoke.Detail;
            }
        }
        ResortStatus.RefreshMixed(document);
        _store.Save(document);
    }

    public async Task RollbackAllAsync(CancellationToken cancellationToken)
    {
        var document = _store.Load();
        foreach (var house in document.Houses)
        {
            try
            {
                await RollbackOneAsync(document, house, cancellationToken);
            }
            catch (Exception ex)
            {
                house.State = "needs attention";
                house.LastError = ex.Message;
                await RestartInstalledAsync(document, house, cancellationToken);
            }
            ResortStatus.RefreshMixed(document);
            _store.Save(document);
        }
    }

    public void ConfirmMixed()
    {
        var document = _store.Load();
        document.MixedState = "confirmed";
        _store.Save(document);
    }

    public async Task StartHouseAsync(string name, CancellationToken cancellationToken)
    {
        var document = _store.Load();
        var house = document.Houses.FirstOrDefault(h => string.Equals(h.Name, name, StringComparison.OrdinalIgnoreCase));
        if (house is null || string.IsNullOrWhiteSpace(house.InstalledLabel))
            return;
        if (house.InstalledBuild <= 0)
            house.InstalledBuild = Versioning.ParseBuild(house.InstalledLabel);
        var process = _runtime.StartHouse(document, house, house.InstalledLabel, PublicPort(house), standby: false, UseHttps(document, house));
        house.PublicPid = process.Id;
        _store.Save(document);
        await Task.CompletedTask;
    }

    public bool CheckIsDue(ManagerDocument document)
    {
        if (string.IsNullOrWhiteSpace(document.LastCheckUtc))
            return true;
        if (!DateTime.TryParse(document.LastCheckUtc, out var last))
            return true;
        return DateTime.UtcNow >= NextCheckFrom(document, last.ToUniversalTime());
    }

    private async Task RunDueSwitchesAsync(CancellationToken cancellationToken)
    {
        var document = _store.Load();
        var due = document.Houses.Where(house =>
            house.State == "scheduled"
            && DateTime.TryParse(house.ScheduledSwitchUtc, out var when)
            && when.ToUniversalTime() <= DateTime.UtcNow).ToList();
        if (due.Count == 0)
            return;

        if (!string.IsNullOrWhiteSpace(document.LatestLabel))
        {
            foreach (var house in due.Where(h => h.StagedLabel != document.LatestLabel && h.InstalledBuild < ParseBuild(document.LatestLabel)))
            {
                // A newer build appeared; the next check stages it. Skip this due switch until then.
            }
        }

        if (string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase))
            await SwitchResortAsync(document, cancellationToken);
        else
        {
            foreach (var house in due)
                await SwitchHouseAsync(document, house, cancellationToken);
            _store.Save(document);
        }
    }

    private async Task DownloadAndUnpackAsync(ManagerDocument document, VersionFile version, CancellationToken cancellationToken)
    {
        var key = Versioning.PackageKey();
        if (!version.Packages.TryGetValue(key, out var package) && !version.Packages.TryGetValue("desktop", out package))
            throw new InvalidOperationException("version.json has no package for this platform.");

        var dest = Path.Combine(_store.Root, "downloads", package.File);
        var baseUrl = document.PackageBaseUrl ?? "https://github.com/RolfEleveld/hoteldruid/releases/download/blazor-latest";
        var url = baseUrl.TrimEnd('/') + "/" + package.File;
        try
        {
            await Versioning.DownloadPackageAsync(_http, url, dest, cancellationToken);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("Download failed: " + ex.Message, ex);
        }

        if (!Versioning.HashMatches(dest, package.Sha256))
        {
            File.Delete(dest);
            throw new InvalidOperationException("The download hash does not match version.json.");
        }

        _runtime.Unpack(dest, version.Label);
    }

    private async Task StageHouseAsync(ManagerDocument document, ManagerHouse house, VersionFile version, CancellationToken cancellationToken)
    {
        house.State = "downloading";
        _store.Save(document);
        _runtime.StopPid(house.SidePid);
        house.SidePort = Ports.ChooseSidePort(document, house);
        house.State = "staged";
        house.StagedLabel = version.Label;
        house.StagedBuild = version.Build;
        house.LastError = null;
        house.PreloadWarning = null;
        try
        {
            var process = _runtime.StartHouse(document, house, version.Label, house.SidePort, standby: true, https: false);
            house.SidePid = process.Id;
            house.StagedSmoke = await _runtime.SmokeAsync(house, house.SidePort, version.Label, https: false, cancellationToken);
            if (!house.StagedSmoke.Passed)
            {
                _runtime.StopPid(house.SidePid);
                house.SidePid = null;
                house.State = "idle";
                house.LastError = house.StagedSmoke.Detail;
                house.StagedLabel = null;
                house.StagedBuild = 0;
            }
        }
        catch (Exception ex)
        {
            house.State = "idle";
            house.LastError = ex.Message;
        }
        _store.Save(document);
    }

    private async Task StageResortAsync(ManagerDocument document, VersionFile version, CancellationToken cancellationToken)
    {
        foreach (var house in document.Houses.Where(h => Versioning.IsNewer(h.InstalledBuild, version.Build)))
            await StageHouseAsync(document, house, version, cancellationToken);
    }

    private async Task SwitchHouseAsync(ManagerDocument document, ManagerHouse house, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(house.StagedLabel))
            return;

        house.State = "switching";
        var previousLabel = string.IsNullOrWhiteSpace(house.InstalledLabel) ? null : house.InstalledLabel;
        var previousBuild = house.InstalledBuild;
        var label = house.StagedLabel;
        house.PreviousLabel = previousLabel;
        house.PreviousBuild = previousBuild;
        _store.Save(document);
        _runtime.CopyData(house, BackupLabel(previousLabel));
        _runtime.StopHouse(house);

        Process process;
        try
        {
            process = _runtime.StartHouse(document, house, label, PublicPort(house), standby: false, UseHttps(document, house), house.ForceSmokeFailure);
        }
        catch (Exception ex)
        {
            house.PublicPid = null;
            var failedSmoke = new ManagerSmoke { Passed = false, Detail = ex.Message, AtUtc = DateTime.UtcNow.ToString("o") };
            house.SwitchSmoke = failedSmoke;
            await RollbackHouseAsync(document, house, cancellationToken);
            house.SwitchSmoke = failedSmoke;
            house.State = FailedSwitchState(document, previousLabel);
            house.LastError = ex.Message;
            return;
        }
        house.PublicPid = process.Id;
        house.SwitchSmoke = await _runtime.SmokeAsync(house, PublicPort(house), label, UseHttps(document, house), cancellationToken);
        if (house.SwitchSmoke.Passed)
        {
            house.PreviousLabel = previousLabel;
            house.PreviousBuild = previousBuild;
            house.InstalledLabel = label;
            house.InstalledBuild = house.StagedBuild;
            house.StagedLabel = null;
            house.StagedBuild = 0;
            house.State = "idle";
            house.ScheduledSwitchUtc = null;
            house.LastError = null;
        }
        else if (string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase))
        {
            var failedSmoke = house.SwitchSmoke;
            await RollbackHouseAsync(document, house, cancellationToken);
            house.SwitchSmoke = failedSmoke;
            house.State = "needs attention";
            house.LastError = failedSmoke.Detail;
        }
        else
        {
            var failedSmoke = house.SwitchSmoke;
            await RollbackHouseAsync(document, house, cancellationToken);
            house.SwitchSmoke = failedSmoke;
            house.State = FailedSwitchState(document, previousLabel);
            house.LastError = failedSmoke.Detail;
        }
        _runtime.KeepCurrentAndPrevious(document);
    }

    private async Task SwitchResortAsync(ManagerDocument document, CancellationToken cancellationToken)
    {
        var pending = document.Houses.Where(h => !string.IsNullOrWhiteSpace(h.StagedLabel)).ToList();
        if (pending.Count == 0)
            return;
        var latest = document.LatestLabel;
        var notReady = document.Houses.Where(h =>
            !string.Equals(h.InstalledLabel, latest, StringComparison.OrdinalIgnoreCase)
            && h.StagedSmoke?.Passed != true).ToList();
        if (notReady.Count > 0)
        {
            document.LastCheckError = "Resort switch waits until every house is staged and healthy.";
            _store.Save(document);
            return;
        }

        var switched = false;
        foreach (var house in document.Houses)
        {
            var staged = house.StagedLabel;
            await SwitchHouseAsync(document, house, cancellationToken);
            if (!string.IsNullOrWhiteSpace(staged) && house.State == "idle" && string.IsNullOrWhiteSpace(house.StagedLabel))
                switched = true;
        }

        if (switched)
            ClearStaleNoPreviousBuild(document);
        ResortStatus.RefreshMixed(document);
        _store.Save(document);
    }

    private async Task RollbackOneAsync(ManagerDocument document, ManagerHouse house, CancellationToken cancellationToken)
    {
        if (!_runtime.HasBuild(house.PreviousLabel))
        {
            if (house.State is "staged" or "scheduled")
                return;

            if (string.IsNullOrWhiteSpace(house.StagedLabel))
            {
                house.StagedSmoke = null;
                house.StagedBuild = 0;
                house.SidePid = null;
            }
            house.LastError = Versioning.NoPreviousBuild;
            return;
        }

        await RollbackHouseAsync(document, house, cancellationToken);
        house.StagedLabel = null;
        house.StagedBuild = 0;
        house.StagedSmoke = null;
        house.ScheduledSwitchUtc = null;
        if (house.SwitchSmoke?.Passed == true)
        {
            house.State = "idle";
            house.LastError = null;
        }
        else
        {
            house.State = "needs attention";
            house.LastError = house.SwitchSmoke?.Detail ?? house.LastError;
        }
    }

    private async Task RollbackHouseAsync(ManagerDocument document, ManagerHouse house, CancellationToken cancellationToken)
    {
        _runtime.StopHouse(house);
        var previous = house.PreviousLabel;
        if (!_runtime.HasBuild(previous))
        {
            _runtime.RestoreData(house, BackupLabel(previous));
            house.PublicPid = null;
            house.SidePid = null;
            house.SwitchSmoke = new ManagerSmoke
            {
                Passed = false,
                Detail = Versioning.NoPreviousBuild,
                AtUtc = DateTime.UtcNow.ToString("o")
            };
            return;
        }

        _runtime.RestoreData(house, previous!);
        var process = _runtime.StartHouse(document, house, previous!, PublicPort(house), standby: false, UseHttps(document, house));
        house.PublicPid = process.Id;
        house.InstalledLabel = previous;
        house.InstalledBuild = Versioning.RestoredBuild(house.PreviousBuild, previous);
        house.SidePid = null;
        house.SwitchSmoke = await _runtime.SmokeAsync(house, PublicPort(house), previous!, UseHttps(document, house), cancellationToken);
    }

    private async Task RestartInstalledAsync(ManagerDocument document, ManagerHouse house, CancellationToken cancellationToken)
    {
        if (!_runtime.HasBuild(house.InstalledLabel) || _runtime.ProcessIsRunning(house))
            return;
        try
        {
            var process = _runtime.StartHouse(document, house, house.InstalledLabel!, PublicPort(house), standby: false, UseHttps(document, house));
            house.PublicPid = process.Id;
            house.SwitchSmoke = await _runtime.SmokeAsync(house, PublicPort(house), house.InstalledLabel!, UseHttps(document, house), cancellationToken);
        }
        catch (Exception ex)
        {
            house.LastError = ex.Message;
        }
    }

    private static void ClearStaleNoPreviousBuild(ManagerDocument document)
    {
        foreach (var house in document.Houses.Where(house => house.State == "idle" && Versioning.IsNoPreviousBuild(house.LastError)))
            house.LastError = null;
    }

    private string FailedSwitchState(ManagerDocument document, string? previousLabel)
    {
        if (!_runtime.HasBuild(previousLabel))
            return "needs attention";
        return string.Equals(document.HouseMode, "resort", StringComparison.OrdinalIgnoreCase) ? "needs attention" : "rolled back";
    }

    private static string BackupLabel(string? previousLabel)
        => string.IsNullOrWhiteSpace(previousLabel) ? "unknown" : previousLabel;

    private static int PublicPort(ManagerHouse house) => house.HttpsPort > 0 ? house.HttpsPort : house.HttpPort;

    private static bool UseHttps(ManagerDocument document, ManagerHouse house)
        => house.HttpsPort > 0
            && (!string.IsNullOrWhiteSpace(document.CertificatePath)
                || !string.IsNullOrWhiteSpace(document.CertificateThumbprint));

    private static DateTime NextCheck(ManagerDocument document)
        => NextCheckFrom(document, DateTime.UtcNow);

    private static DateTime NextCheckFrom(ManagerDocument document, DateTime fromUtc)
    {
        if (string.Equals(document.CheckKind, "interval", StringComparison.OrdinalIgnoreCase))
            return fromUtc.AddHours(Math.Max(1, document.CheckIntervalHours));

        var local = TimeZoneInfo.ConvertTimeFromUtc(fromUtc, TimeZoneInfo.Local);
        if (!TimeSpan.TryParse(document.CheckAt, out var at))
            at = new TimeSpan(3, 0, 0);
        var nextLocal = local.Date.Add(at);
        if (nextLocal <= local)
            nextLocal = nextLocal.AddDays(1);
        return TimeZoneInfo.ConvertTimeToUtc(nextLocal, TimeZoneInfo.Local);
    }

    private static int ParseBuild(string? label) => Versioning.ParseBuild(label);
}
