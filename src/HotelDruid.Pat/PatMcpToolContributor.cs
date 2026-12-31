using HotelDruid.Shared;

namespace HotelDruid.Pat;

/// <summary>
/// Contributes Personal Access Token (PAT) MCP tools only while PAT support is enabled.
/// </summary>
public sealed class PatMcpToolContributor(PatService pats) : IMcpToolContributor
{
    public const string AddOnKey = "pat";

    public string AddOnId => AddOnKey;

    public Task<bool> IsEnabledAsync(CancellationToken cancellationToken = default)
        => pats.FeatureAllowedAsync();

    public Task<IReadOnlyList<McpToolDefinition>> GetToolsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<McpToolDefinition> tools =
        [
            new McpToolDefinition(
                Name: "pat_get_status",
                Title: "Get PAT feature status",
                Description: "Read Personal Access Token feature status, available scopes, and scope areas (GET /api/pat/status).",
                HttpMethod: "GET",
                RouteTemplate: "/api/pat/status",
                Parameters: [],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_list_tokens",
                Title: "List own PAT tokens",
                Description: "List the caller's Personal Access Tokens (GET /api/pat/tokens).",
                HttpMethod: "GET",
                RouteTemplate: "/api/pat/tokens",
                Parameters: [],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_list_scopes",
                Title: "List allowed PAT scopes",
                Description: "List the PAT scopes the current caller is permitted to grant (GET /api/pat/scopes).",
                HttpMethod: "GET",
                RouteTemplate: "/api/pat/scopes",
                Parameters: [],
                ReadOnly: true,
                Idempotent: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_create_token",
                Title: "Create a PAT token",
                Description: "Create a new Personal Access Token for the current caller (POST /api/pat/tokens).",
                HttpMethod: "POST",
                RouteTemplate: "/api/pat/tokens",
                Parameters: [],
                HasBody: true,
                BodyDescription: "PatWriteRequest JSON object with name, scopes, and optional expiresAt.",
                BodyProperties:
                [
                    new McpToolBodyProperty("name", "string", Required: true),
                    new McpToolBodyProperty("scopes", "array", Required: true),
                    new McpToolBodyProperty("expiresAt", "string", Required: false)
                ],
                ReadOnly: false,
                Idempotent: false,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_update_token",
                Title: "Update a PAT token",
                Description: "Update an existing Personal Access Token owned by the caller (PUT /api/pat/tokens/{id}).",
                HttpMethod: "PUT",
                RouteTemplate: "/api/pat/tokens/{id}",
                Parameters:
                [
                    new McpToolParameter("id", "route", "string", Required: true, Description: "PAT record ID.")
                ],
                HasBody: true,
                BodyDescription: "PatWriteRequest JSON object with name, scopes, and optional expiresAt.",
                BodyProperties:
                [
                    new McpToolBodyProperty("name", "string", Required: true),
                    new McpToolBodyProperty("scopes", "array", Required: true),
                    new McpToolBodyProperty("expiresAt", "string", Required: false)
                ],
                ReadOnly: false,
                Idempotent: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_revoke_token",
                Title: "Revoke a PAT token",
                Description: "Revoke a Personal Access Token owned by the caller (DELETE /api/pat/tokens/{id}).",
                HttpMethod: "DELETE",
                RouteTemplate: "/api/pat/tokens/{id}",
                Parameters:
                [
                    new McpToolParameter("id", "route", "string", Required: true, Description: "PAT record ID.")
                ],
                ReadOnly: false,
                Idempotent: true,
                Destructive: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_revoke_all_tokens",
                Title: "Revoke all own PAT tokens",
                Description: "Revoke all Personal Access Tokens owned by the current caller (POST /api/pat/tokens/revoke-all).",
                HttpMethod: "POST",
                RouteTemplate: "/api/pat/tokens/revoke-all",
                Parameters: [],
                ReadOnly: false,
                Idempotent: true,
                Destructive: true,
                AddOnId: AddOnKey),
            new McpToolDefinition(
                Name: "pat_revoke_principal_tokens",
                Title: "Revoke all PAT tokens for a principal",
                Description: "Revoke all Personal Access Tokens for a specified access principal (POST /api/access/principals/{id}/tokens/revoke-all). Requires Administrator role.",
                HttpMethod: "POST",
                RouteTemplate: "/api/access/principals/{id}/tokens/revoke-all",
                Parameters:
                [
                    new McpToolParameter("id", "route", "string", Required: true, Description: "Access principal ID.")
                ],
                ReadOnly: false,
                Idempotent: true,
                Destructive: true,
                AddOnId: AddOnKey)
        ];
        return Task.FromResult(tools);
    }
}
