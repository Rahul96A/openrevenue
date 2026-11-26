using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Tenants;

namespace OpenRevenue.Api.Endpoints;

public static class TenantEndpoints
{
    public static IEndpointRouteBuilder MapTenantEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/tenant").WithTags("Tenant").RequireAuthorization();

        group.MapGet("/", async Task<Ok<TenantDto>> (ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetCurrentTenantQuery(), ct)))
            .WithName("GetCurrentTenant")
            .WithSummary("Branding and settings for the signed-in user's tenant");

        return app;
    }
}
