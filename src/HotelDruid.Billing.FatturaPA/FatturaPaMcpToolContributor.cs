using HotelDruid.Shared;

namespace HotelDruid.Billing.FatturaPA;

/// <summary>
/// Contributes FatturaPA MCP tools only once the FatturaPA add-on is loaded with a valid registration.
/// </summary>
public sealed class FatturaPaMcpToolContributor : IMcpToolContributor
{
    public const string AddOnKey = "fatturapa";

    public string AddOnId => AddOnKey;

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
        => Task.FromResult(true);

    public Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<McpToolDefinition> tools =
        [
            new McpToolDefinition(
                Name: "fatturapa_download",
                Title: "Download FatturaPA XML",
                Description: "Generate and download FatturaPA v1.2.4 (FPR12) XML for an issued billing document (GET /api/billing/documents/{id}/fatturapa). Requires Administrator role.",
                HttpMethod: "GET",
                RouteTemplate: "/api/billing/documents/{id}/fatturapa",
                Parameters:
                [
                    new McpToolParameter("id", "route", "string", Required: true, Description: "Billing document ID."),
                    new McpToolParameter("progressiveId", "query", "string", Required: false, Description: "Optional 5-character progressive transmission ID.")
                ],
                ReadOnly: true,
                Idempotent: true,
                Destructive: false,
                ExpectsTextResponse: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "fatturapa_transmit_dry_run",
                Title: "Dry-run FatturaPA SDI transmission",
                Description: "Run a dry-run SDI transmission check for a FatturaPA billing document (POST /api/billing/documents/{id}/einvoice/fatturapa/transmit). Live SDI submission stays off. Requires Administrator role.",
                HttpMethod: "POST",
                RouteTemplate: "/api/billing/documents/{id}/einvoice/fatturapa/transmit",
                Parameters:
                [
                    new McpToolParameter("id", "route", "string", Required: true, Description: "Billing document ID."),
                    new McpToolParameter("progressiveId", "query", "string", Required: false, Description: "Optional 5-character progressive transmission ID.")
                ],
                ReadOnly: false,
                Idempotent: true,
                Destructive: false,
                ExpectsTextResponse: false,
                AddOnId: AddOnKey)
        ];
        return Task.FromResult(tools);
    }
}
