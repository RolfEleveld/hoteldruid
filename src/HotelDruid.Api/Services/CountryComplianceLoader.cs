using System.Reflection;
using HotelDruid.Shared;
using HotelDruid.Shared.Compliance;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Discovers optional country compliance add-ons by country code and assembly name in the application
/// folder, loading each pack assembly through reflection ONLY when the hotel's configured country and
/// pack settings enable it. Core has no compile-time reference to any country pack.
/// </summary>
public sealed class CountryComplianceLoader
{
    public sealed record KnownPackEntry(
        string CountryCode,
        string CountryName,
        string PackId,
        string DisplayName,
        string AssemblyName,
        string FactoryTypeName,
        string FactoryMethodName,
        int TotalObligationCount,
        Func<SystemConfiguration?, bool> IsEnabledPredicate);

    public const string ItalyAssembly = "HotelDruid.Compliance.Italy";
    public const string GermanyAssembly = "HotelDruid.Compliance.Germany";
    public const string SpainAssembly = "HotelDruid.Compliance.Spain";
    public const string SwitzerlandAssembly = "HotelDruid.Compliance.Switzerland";
    public const string AustriaAssembly = "HotelDruid.Compliance.Austria";
    public const string UnitedKingdomAssembly = "HotelDruid.Compliance.UnitedKingdom";

    public static readonly IReadOnlyDictionary<string, KnownPackEntry> KnownPacks =
        new Dictionary<string, KnownPackEntry>(StringComparer.OrdinalIgnoreCase)
        {
            [ItalyComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: ItalyComplianceRegistration.CountryCode,
                CountryName: "Italy",
                PackId: ItalyComplianceRegistration.PackId,
                DisplayName: "Italy Compliance Pack (Alloggiati Web, ISTAT, Imposta di Soggiorno, FatturaPA, Corrispettivi)",
                AssemblyName: ItalyAssembly,
                FactoryTypeName: "HotelDruid.Compliance.Italy.ItalyCompliancePackFactory",
                FactoryMethodName: "Create",
                TotalObligationCount: 6,
                IsEnabledPredicate: ItalyComplianceRegistration.IsPackEnabled),
            [GermanyComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: GermanyComplianceRegistration.CountryCode,
                CountryName: "Germany",
                PackId: GermanyComplianceRegistration.PackId,
                DisplayName: "Germany Compliance Pack (Meldeschein, Beherbergungsstatistik, E-Rechnung/ZUGFeRD, Übernachtungssteuer, KassenSichV)",
                AssemblyName: GermanyAssembly,
                FactoryTypeName: "HotelDruid.Compliance.Germany.GermanyCompliancePackFactory",
                FactoryMethodName: "Create",
                TotalObligationCount: 6,
                IsEnabledPredicate: GermanyComplianceRegistration.IsPackEnabled),
            [SpainComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: SpainComplianceRegistration.CountryCode,
                CountryName: "Spain",
                PackId: SpainComplianceRegistration.PackId,
                DisplayName: "Spain Compliance Pack (SES.HOSPEDAJES / Mossos / Ertzaintza, INE EOH, VeriFactu, IEET/ITS)",
                AssemblyName: SpainAssembly,
                FactoryTypeName: "HotelDruid.Compliance.Spain.SpainCompliancePackFactory",
                FactoryMethodName: "Create",
                TotalObligationCount: 5,
                IsEnabledPredicate: SpainComplianceRegistration.IsPackEnabled),
            [SwitzerlandComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: SwitzerlandComplianceRegistration.CountryCode,
                CountryName: "Switzerland",
                PackId: SwitzerlandComplianceRegistration.PackId,
                DisplayName: "Switzerland Compliance Pack (Meldeschein, BFS HESTA, QR-bill, Kurtaxe)",
                AssemblyName: SwitzerlandAssembly,
                FactoryTypeName: SwitzerlandComplianceRegistration.FactoryTypeName,
                FactoryMethodName: "Create",
                TotalObligationCount: 4,
                IsEnabledPredicate: SwitzerlandComplianceRegistration.IsPackEnabled),
            [AustriaComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: AustriaComplianceRegistration.CountryCode,
                CountryName: "Austria",
                PackId: AustriaComplianceRegistration.PackId,
                DisplayName: "Austria Compliance Pack (Gästeverzeichnis, Statistik Austria, ebInterface/PEPPOL, RKSV, Ortstaxe)",
                AssemblyName: AustriaAssembly,
                FactoryTypeName: AustriaComplianceRegistration.FactoryTypeName,
                FactoryMethodName: "Create",
                TotalObligationCount: 5,
                IsEnabledPredicate: AustriaComplianceRegistration.IsPackEnabled),
            [UkComplianceRegistration.CountryCode] = new KnownPackEntry(
                CountryCode: UkComplianceRegistration.CountryCode,
                CountryName: "United Kingdom",
                PackId: UkComplianceRegistration.PackId,
                DisplayName: "United Kingdom Compliance Pack (Hotel Records 1972, HMRC MTD VAT, Scotland/Wales Visitor Levies, Occupancy Survey)",
                AssemblyName: UnitedKingdomAssembly,
                FactoryTypeName: UkComplianceRegistration.FactoryTypeName,
                FactoryMethodName: "Create",
                TotalObligationCount: 4,
                IsEnabledPredicate: UkComplianceRegistration.IsPackEnabled)
        };

    private readonly object _gate = new();
    private readonly Dictionary<string, ICountryCompliancePack> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<CountryComplianceLoader>? _logger;
    private readonly string _probeDirectory;

    public CountryComplianceLoader(ILogger<CountryComplianceLoader>? logger = null, string? probeDirectory = null)
    {
        _logger = logger;
        _probeDirectory = probeDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>True when the named compliance add-on assembly is currently loaded in this AppDomain.</summary>
    public static bool IsAssemblyLoaded(string assemblyName)
        => AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Returns summaries for all known country packs without loading disabled assemblies.</summary>
    public IReadOnlyList<CompliancePackSummaryDto> ListKnownPackSummaries(SystemConfiguration? config)
    {
        var list = new List<CompliancePackSummaryDto>();
        foreach (var entry in KnownPacks.Values.OrderBy(e => e.CountryCode, StringComparer.OrdinalIgnoreCase))
        {
            var enabled = entry.IsEnabledPredicate(config);
            var enabledObligations = 0;
            if (enabled)
            {
                var pack = GetEnabledPack(entry.CountryCode, config);
                if (pack is not null)
                    enabledObligations = pack.Describe().Obligations.Count(o => pack.IsObligationEnabled(config, o.ObligationId));
            }
            list.Add(new CompliancePackSummaryDto(
                CountryCode: entry.CountryCode,
                CountryName: entry.CountryName,
                PackId: entry.PackId,
                DisplayName: entry.DisplayName,
                PackEnabled: enabled,
                AssemblyLoaded: IsAssemblyLoaded(entry.AssemblyName),
                EnabledObligationCount: enabledObligations,
                TotalObligationCount: entry.TotalObligationCount));
        }
        return list;
    }

    /// <summary>Returns the enabled country compliance pack, loading its assembly lazily on first use; null while disabled or missing.</summary>
    public ICountryCompliancePack? GetEnabledPack(string countryCode, SystemConfiguration? config)
    {
        if (string.IsNullOrWhiteSpace(countryCode))
            return null;
        if (!KnownPacks.TryGetValue(countryCode.Trim(), out var entry))
            return null;
        if (!entry.IsEnabledPredicate(config))
            return null;
        return Load(entry);
    }

    /// <summary>Returns all currently enabled country compliance packs for the given configuration.</summary>
    public IReadOnlyList<ICountryCompliancePack> GetEnabledPacks(SystemConfiguration? config)
    {
        var packs = new List<ICountryCompliancePack>();
        foreach (var entry in KnownPacks.Values)
        {
            if (entry.IsEnabledPredicate(config))
            {
                var pack = Load(entry);
                if (pack is not null)
                    packs.Add(pack);
            }
        }
        return packs;
    }

    /// <summary>
    /// Returns the document renderer for <paramref name="format"/> contributed by the country's pack,
    /// loading the pack lazily only when it is enabled for the hotel; null while the pack is disabled,
    /// missing, or contributes no renderer for that format.
    /// </summary>
    public IComplianceDocumentRenderer? GetDocumentRenderer(string countryCode, string format, SystemConfiguration? config)
    {
        var pack = GetEnabledPack(countryCode, config);
        if (pack is not IComplianceDocumentRendererContributor contributor)
            return null;
        return contributor.GetDocumentRenderers()
            .FirstOrDefault(r => string.Equals(r.Format, format, StringComparison.OrdinalIgnoreCase));
    }

    private ICountryCompliancePack? Load(KnownPackEntry entry)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(entry.CountryCode, out var existing))
                return existing;

            var path = Path.Combine(_probeDirectory, entry.AssemblyName + ".dll");
            if (!File.Exists(path))
            {
                _logger?.LogWarning("Country compliance pack {Pack} is enabled but {Path} was not found.", entry.PackId, path);
                return null;
            }

            var assembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => string.Equals(a.GetName().Name, entry.AssemblyName, StringComparison.OrdinalIgnoreCase))
                ?? Assembly.LoadFrom(path);

            var factoryType = assembly.GetType(entry.FactoryTypeName, throwOnError: false);
            var method = factoryType?.GetMethod(entry.FactoryMethodName, BindingFlags.Public | BindingFlags.Static, Type.EmptyTypes);
            if (method is null)
            {
                _logger?.LogError("Country compliance pack {Pack} is missing {Type}.{Method}().", entry.PackId, entry.FactoryTypeName, entry.FactoryMethodName);
                return null;
            }

            if (method.Invoke(null, null) is not ICountryCompliancePack pack)
            {
                _logger?.LogError("Country compliance pack {Pack} factory did not return ICountryCompliancePack.", entry.PackId);
                return null;
            }

            _loaded[entry.CountryCode] = pack;
            return pack;
        }
    }
}

/// <summary>
/// Core stand-in for country compliance MCP tools. Never loads any country pack assembly while disabled.
/// </summary>
public sealed class CountryComplianceMcpContributor(
    CountryComplianceLoader loader,
    ISystemConfigurationStore configStore) : IMcpToolContributor
{
    public string AddOnId => "compliance-packs";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        return CountryComplianceLoader.KnownPacks.Values.Any(e => e.IsEnabledPredicate(config));
    }

    public async Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        var packs = loader.GetEnabledPacks(config);
        if (packs.Count == 0)
            return Array.Empty<McpToolDefinition>();

        var tools = new List<McpToolDefinition>();
        foreach (var pack in packs)
            tools.AddRange(pack.GetMcpTools(config));
        return tools;
    }
}

/// <summary>
/// Core stand-in for country compliance pub/sub event types. Exposes pack events only while enabled.
/// </summary>
public sealed class CountryComplianceEventTypeContributor(
    CountryComplianceLoader loader,
    ISystemConfigurationStore configStore) : IEventTypeContributor
{
    public string AddOnId => "compliance-packs";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        return CountryComplianceLoader.KnownPacks.Values.Any(e => e.IsEnabledPredicate(config));
    }

    public async Task<IReadOnlyList<EventTypeDescriptor>> GetEventTypesAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        var packs = loader.GetEnabledPacks(config);
        if (packs.Count == 0)
            return Array.Empty<EventTypeDescriptor>();

        var list = new List<EventTypeDescriptor>();
        foreach (var pack in packs)
            list.AddRange(pack.GetEventTypes(config));
        return list;
    }
}

/// <summary>
/// Core stand-in for country compliance statutory retention rules. Layers national legal holds
/// onto core GDPR retention evaluation only while the hotel's country pack is enabled.
/// </summary>
public sealed class CountryComplianceRetentionRuleProvider(
    CountryComplianceLoader loader) : IRetentionRuleProvider
{
    public string ProviderId => "compliance-packs";
    public string DisplayName => "Active country compliance statutory retention rules";

    public IReadOnlyList<PrivacyRetentionHold> Evaluate(PrivacyRetentionContext context, DateOnly asOfDate)
    {
        var packs = loader.GetEnabledPacks(context.Configuration);
        if (packs.Count == 0)
            return Array.Empty<PrivacyRetentionHold>();

        var holds = new List<PrivacyRetentionHold>();
        foreach (var pack in packs)
            holds.AddRange(pack.EvaluateRetention(context, asOfDate));
        return holds;
    }
}
