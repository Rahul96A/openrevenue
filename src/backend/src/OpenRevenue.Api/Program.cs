using OpenRevenue.Api.Endpoints;
using OpenRevenue.Api.Hosting;
using OpenRevenue.Application;
using OpenRevenue.Infrastructure;
using OpenRevenue.Infrastructure.Ai;
using OpenRevenue.Infrastructure.Jobs;
using OpenRevenue.Infrastructure.Persistence;
using Scalar.AspNetCore;
using Serilog;

Log.Logger = new LoggerConfiguration().WriteTo.Console().CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, logger) => logger
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services)
        .Enrich.FromLogContext()
        .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}"));

    builder.Services
        .AddApplication()
        .AddInfrastructure(builder.Configuration, builder.Environment)
        .AddApiServices(builder.Configuration);

    // Optional read-only MCP server for external AI clients (search deals, invoice status, AR summary).
    var mcpEnabled = builder.Configuration.GetValue("Integrations:McpEnabled", true);
    if (mcpEnabled)
    {
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<OpenRevenueMcpTools>();
    }

    var app = builder.Build();

    if (app.Configuration.GetValue("Api:TrustForwardedHeaders", false))
    {
        app.UseForwardedHeaders();
    }

    // Request logging wraps the exception handler so it records the final (mapped) status code.
    app.UseSerilogRequestLogging();
    app.UseExceptionHandler();
    app.UseStatusCodePages();
    app.UseCors(ApiServiceCollectionExtensions.CorsPolicy);
    app.UseAuthentication();
    app.UseAuthorization();
    app.UseRateLimiter();

    if (app.Configuration.GetValue("Api:EnableDocs", true))
    {
        app.MapOpenApi();
        app.MapScalarApiReference("/scalar", options => options
            .WithTitle("OpenRevenue API")
            .AddPreferredSecuritySchemes("Bearer"));
    }

    app.MapHealthChecks("/health");
    app.MapSystemEndpoints();
    app.MapAuthEndpoints();
    app.MapTenantEndpoints();
    app.MapCrmEndpoints();
    app.MapCpqEndpoints();
    app.MapPublicQuoteEndpoints();
    app.MapContractEndpoints();
    app.MapBillingEndpoints();
    app.MapPortalEndpoints();
    app.MapPublicPaymentEndpoints();
    app.MapReportEndpoints();
    app.MapAiEndpoints();
    app.MapIntegrationEndpoints();
    if (mcpEnabled)
    {
        app.MapMcp("/mcp").RequireAuthorization(OpenRevenue.Domain.Identity.Policies.Staff).RequireRateLimiting(ApiServiceCollectionExtensions.PublicRateLimit);
    }
    app.MapJobsDashboard();

    // Build-time OpenAPI generation boots the app without a database.
    if (!BuildTimeTooling.IsActive && app.Configuration.GetValue("Database:MigrateOnStartup", true))
    {
        await app.Services.InitializeDatabaseAsync(app.Lifetime.ApplicationStopping);
        app.Services.ScheduleRecurringJobs();
        app.Services.LogAiMode();
    }

    await app.RunAsync();
}
catch (Exception ex) when (ex is not HostAbortedException && ex.GetType().Name != "StopTheHostException")
{
    Log.Fatal(ex, "OpenRevenue API terminated unexpectedly");
    throw;
}
finally
{
    await Log.CloseAndFlushAsync();
}

public partial class Program;
