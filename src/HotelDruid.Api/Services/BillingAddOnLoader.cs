using System.Reflection;
using HotelDruid.Shared;
using HotelDruid.Shared.Configuration;

namespace HotelDruid.Api.Services;

/// <summary>
/// Discovers optional billing add-ons by assembly name in the application folder and loads them
/// through reflection only when the hotel enabled them with a valid registration.
/// Core has no compile-time reference to any add-on; add-ons ship in the same package but stay
/// unloaded (no services, endpoints, background work or UI) until enabled.
/// </summary>
public sealed class BillingAddOnLoader
{
    /// <summary>Known optional billing add-ons: assembly file name -> registration method.</summary>
    private static readonly IReadOnlyDictionary<string, (string TypeName, string MethodName)> KnownAddOns =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["HotelDruid.Billing.FatturaPA"] = ("HotelDruid.Billing.FatturaPA.FatturaPaServiceCollectionExtensions", "AddFatturaPaBillingAddOn"),
        };

    public const string FatturaPaAssembly = "HotelDruid.Billing.FatturaPA";

    private readonly object _gate = new();
    private readonly Dictionary<string, LoadedAddOn> _loaded = new(StringComparer.OrdinalIgnoreCase);
    private readonly ILogger<BillingAddOnLoader>? _logger;
    private readonly string _probeDirectory;

    public BillingAddOnLoader(ILogger<BillingAddOnLoader>? logger = null, string? probeDirectory = null)
    {
        _logger = logger;
        _probeDirectory = probeDirectory ?? AppContext.BaseDirectory;
    }

    /// <summary>True when the named add-on assembly is present in the current AppDomain.</summary>
    public static bool IsAssemblyLoaded(string assemblyName)
        => AppDomain.CurrentDomain.GetAssemblies()
            .Any(a => string.Equals(a.GetName().Name, assemblyName, StringComparison.OrdinalIgnoreCase));

    /// <summary>The FatturaPA format, loading the add-on on first use; null while disabled, invalid, or missing.</summary>
    public IEInvoiceFormat? GetFatturaPaFormat(SystemConfiguration? config)
        => FatturaPaRegistration.IsEnabledWithValidRegistration(config?.FatturaPa)
            ? Load(FatturaPaAssembly)?.Formats.FirstOrDefault(f => string.Equals(f.FormatId, FatturaPaFormatId, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The FatturaPA transmission channel (dry-run only), loading the add-on on first use.</summary>
    public IEInvoiceTransmissionService? GetFatturaPaTransmission(SystemConfiguration? config)
        => FatturaPaRegistration.IsEnabledWithValidRegistration(config?.FatturaPa)
            ? Load(FatturaPaAssembly)?.Transmitters.FirstOrDefault(t => string.Equals(t.FormatId, FatturaPaFormatId, StringComparison.OrdinalIgnoreCase))
            : null;

    /// <summary>The FatturaPA MCP tool contributors, loading the add-on on first use; empty while disabled, invalid, or missing.</summary>
    public IReadOnlyList<IMcpToolContributor> GetMcpContributors(SystemConfiguration? config)
        => FatturaPaRegistration.IsEnabledWithValidRegistration(config?.FatturaPa)
            ? Load(FatturaPaAssembly)?.McpContributors ?? Array.Empty<IMcpToolContributor>()
            : Array.Empty<IMcpToolContributor>();

    private const string FatturaPaFormatId = "fatturapa";

    private LoadedAddOn? Load(string assemblyName)
    {
        lock (_gate)
        {
            if (_loaded.TryGetValue(assemblyName, out var existing))
                return existing;
            if (!KnownAddOns.TryGetValue(assemblyName, out var entry))
                return null;

            var path = Path.Combine(_probeDirectory, assemblyName + ".dll");
            if (!File.Exists(path))
            {
                _logger?.LogWarning("Billing add-on {AddOn} is enabled but {Path} is not in the application folder.", assemblyName, path);
                return null;
            }

            try
            {
                var assembly = Assembly.LoadFrom(path);
                var type = assembly.GetType(entry.TypeName, throwOnError: true)!;
                var method = type.GetMethod(entry.MethodName, BindingFlags.Public | BindingFlags.Static)
                    ?? throw new MissingMethodException(entry.TypeName, entry.MethodName);
                var services = new ServiceCollection();
                method.Invoke(null, new object[] { services });
                using var provider = services.BuildServiceProvider();
                var loaded = new LoadedAddOn(
                    provider.GetServices<IEInvoiceFormat>().ToList(),
                    provider.GetServices<IEInvoiceTransmissionService>().ToList(),
                    provider.GetServices<IMcpToolContributor>().ToList());
                _loaded[assemblyName] = loaded;
                _logger?.LogInformation("Billing add-on {AddOn} loaded.", assemblyName);
                return loaded;
            }
            catch (Exception ex)
            {
                _logger?.LogError(ex, "Billing add-on {AddOn} could not be loaded.", assemblyName);
                return null;
            }
        }
    }

    private sealed record LoadedAddOn(
        IReadOnlyList<IEInvoiceFormat> Formats,
        IReadOnlyList<IEInvoiceTransmissionService> Transmitters,
        IReadOnlyList<IMcpToolContributor> McpContributors);
}

/// <summary>
/// Core stand-in for the FatturaPA format. It never loads the add-on unless the stored configuration
/// enables it with a valid Partita IVA and SDI registration ID, so enabling takes effect without a restart.
/// </summary>
public sealed class FatturaPaAddOnFormat : IEInvoiceFormat
{
    private readonly BillingAddOnLoader _loader;

    public FatturaPaAddOnFormat(BillingAddOnLoader loader)
    {
        _loader = loader;
    }

    public string FormatId => "fatturapa";
    public string DisplayName => "FatturaPA (Italy v1.2.4 / FPR12)";

    public bool IsActive(SystemConfiguration config)
        => _loader.GetFatturaPaFormat(config) is not null;

    public string? ValidateConfiguration(SystemConfiguration config)
        => FatturaPaRegistration.ValidateSettings(config?.FatturaPa);

    public EInvoiceDocumentResult Generate(BillingDocumentDto document, SystemConfiguration config, string? progressiveId = null)
    {
        var format = _loader.GetFatturaPaFormat(config)
            ?? throw new InvalidOperationException(ValidateConfiguration(config) ?? "FatturaPA add-on is not available.");
        return format.Generate(document, config, progressiveId);
    }

    public IReadOnlyList<EInvoiceAdditionalLine> GetAdditionalInvoiceLines(BillingDocumentDto document, SystemConfiguration config)
    {
        var format = _loader.GetFatturaPaFormat(config);
        return format is null ? Array.Empty<EInvoiceAdditionalLine>() : format.GetAdditionalInvoiceLines(document, config);
    }
}

/// <summary>Core stand-in for the FatturaPA SDI channel. Live transmission stays off; the add-on only dry-runs.</summary>
public sealed class FatturaPaAddOnTransmission : IEInvoiceTransmissionService
{
    private readonly BillingAddOnLoader _loader;

    public FatturaPaAddOnTransmission(BillingAddOnLoader loader)
    {
        _loader = loader;
    }

    public string FormatId => "fatturapa";

    public bool IsLiveTransmissionEnabled(SystemConfiguration config) => false;

    public async Task<EInvoiceTransmissionResult> TransmitAsync(EInvoiceDocumentResult document, SystemConfiguration config, CancellationToken cancellationToken = default)
    {
        var transmitter = _loader.GetFatturaPaTransmission(config)
            ?? throw new InvalidOperationException(FatturaPaRegistration.ValidateSettings(config?.FatturaPa) ?? "FatturaPA add-on is not available.");
        var result = await transmitter.TransmitAsync(document, config, cancellationToken);
        // Live SDI submission is parked: never report a live transmission.
        return result with { Transmitted = false, DryRun = true };
    }
}

/// <summary>
/// Core stand-in for FatturaPA MCP tool contribution. Never loads the add-on assembly unless the stored
/// configuration enables FatturaPA with a valid Partita IVA and SDI registration ID, so enabling takes
/// effect at runtime without a restart and disabled hotels expose zero FatturaPA MCP tools.
/// </summary>
public sealed class FatturaPaAddOnMcpContributor(
    BillingAddOnLoader loader,
    ISystemConfigurationStore configStore) : IMcpToolContributor
{
    public string AddOnId => "fatturapa";

    public async Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        return FatturaPaRegistration.IsEnabledWithValidRegistration(config?.FatturaPa);
    }

    public async Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default)
    {
        var config = await configStore.GetAsync();
        var contributors = loader.GetMcpContributors(config);
        if (contributors.Count == 0)
            return Array.Empty<McpToolDefinition>();

        var tools = new List<McpToolDefinition>();
        foreach (var contributor in contributors)
        {
            if (await contributor.IsEnabledAsync(cancellationToken))
                tools.AddRange(await contributor.GetToolsAsync(cancellationToken));
        }
        return tools;
    }
}
