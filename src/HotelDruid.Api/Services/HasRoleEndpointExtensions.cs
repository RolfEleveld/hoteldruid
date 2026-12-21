using HotelDruid.Shared;

namespace HotelDruid.Api.Services;

public static class HasRoleEndpointExtensions
{
    /// <summary>
    /// The caller may open this route group or endpoint when the profile holds any of these roles.
    /// </summary>
    public static TBuilder HasRole<TBuilder>(this TBuilder builder, params DeskRole[] roles)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpointBuilder =>
        {
            endpointBuilder.Metadata.Add(new HasRoleMetadata(DeskRoleMaskExtensions.FromRoles(roles)));
        });
        return builder;
    }

    public static TBuilder HasRole<TBuilder>(this TBuilder builder, DeskRoleMask mask)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpointBuilder =>
        {
            endpointBuilder.Metadata.Add(new HasRoleMetadata(mask));
        });
        return builder;
    }

    /// <summary>
    /// Any signed-in caller may open this route. Used by GET /api/me.
    /// </summary>
    public static TBuilder SignedIn<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpointBuilder =>
        {
            endpointBuilder.Metadata.Add(new HasRoleMetadata(DeskRoleMask.AnySignedIn, signedInOnly: true));
        });
        return builder;
    }

    /// <summary>
    /// Stamp the route tree: a group prefix plus the roles that may enter it.
    /// Child endpoints inherit the group metadata unless they declare their own.
    /// </summary>
    public static RouteGroupBuilder MapDeskGroup(this IEndpointRouteBuilder routes, string prefix, params DeskRole[] roles)
        => routes.MapGroup(prefix).HasRole(roles);
}
