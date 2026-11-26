using System.Reflection;
using Microsoft.AspNetCore.Http.HttpResults;

namespace OpenRevenue.Api.Endpoints;

public sealed record SystemInfo(string Name, string Version, string Environment, string AiMode);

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
                    config["AI:Mode"] ?? "Mock")))
            .AllowAnonymous()
            .WithTags("System")
            .WithName("GetSystemInfo")
            .WithSummary("Version, environment and AI mode (no secrets)");

        return app;
    }
}
