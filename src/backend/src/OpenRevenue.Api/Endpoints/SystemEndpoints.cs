using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;

namespace OpenRevenue.Api.Endpoints;

/// <param name="EmailOutbox">Emails are captured in the in-app Outbox instead of being sent (hosted demo).</param>
public sealed record SystemInfo(string Name, string Version, string Environment, string AiMode, bool EmailOutbox);

public static class SystemEndpoints
{
    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/system/info", Ok<SystemInfo> (IConfiguration config, IHostEnvironment env) =>
                TypedResults.Ok(new SystemInfo(
                    "OpenRevenue",
                    Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                        ?.Split('+')[0] ?? "0.0.0",
                    env.EnvironmentName,
                    config["AI:Mode"] ?? "Mock",
                    string.Equals(config["Email:Delivery"], "Outbox", StringComparison.OrdinalIgnoreCase))))
            .AllowAnonymous()
            .WithTags("System")
            .WithName("GetSystemInfo")
            .WithSummary("Version, environment and AI mode (no secrets)");

        return app;
    }
}
