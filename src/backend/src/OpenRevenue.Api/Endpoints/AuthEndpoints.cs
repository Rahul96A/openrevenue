using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Api.Hosting;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Auth;

namespace OpenRevenue.Api.Endpoints;

public static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        group.MapPost("/login", async Task<Ok<AuthResponse>> (LoginCommand command, ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(command, ct)))
            .AllowAnonymous()
            .RequireRateLimiting(ApiServiceCollectionExtensions.AuthRateLimit)
            .WithName("Login")
            .WithSummary("Exchange email + password for a JWT access token")
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        group.MapGet("/me", async Task<Ok<UserDto>> (ISender sender, CancellationToken ct) =>
                TypedResults.Ok(await sender.SendAsync(new GetCurrentUserQuery(), ct)))
            .RequireAuthorization()
            .WithName("GetCurrentUser")
            .WithSummary("The signed-in user, tenant and roles")
            .ProducesProblem(StatusCodes.Status401Unauthorized);

        return app;
    }
}
