using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.Auth;
using OpenRevenue.Infrastructure.Persistence.Seed;
using Testcontainers.PostgreSql;

namespace OpenRevenue.Api.Tests.Infrastructure;

/// <summary>Boots the real API against a throwaway Postgres (pgvector image, same as docker compose).</summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string DemoPassword = "Demo123!";
    public const string StripeWebhookSecret = "whsec_integration_tests_only";

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("pgvector/pgvector:pg16")
        .WithDatabase("openrevenue_tests")
        .Build();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseSetting("ConnectionStrings:Postgres", _postgres.GetConnectionString());
        builder.UseSetting("Jwt:SigningKey", "integration-tests-signing-key-0123456789abcdef");
        builder.UseSetting("Seed:DemoPassword", DemoPassword);
        builder.UseSetting("AI:Mode", "Mock");
        builder.UseSetting("App:PublicBaseUrl", "http://app.test");
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", "1000");
        builder.UseSetting("RateLimiting:PublicPermitPerMinute", "1000");
        builder.UseSetting("Jobs:Enabled", "false");
        builder.UseSetting("Stripe:WebhookSecret", StripeWebhookSecret);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Emails);
            // Webhook receivers are simulated; nothing leaves the test process.
            services.AddHttpClient("webhooks").ConfigurePrimaryHttpMessageHandler(() => Webhooks).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        });
    }

    /// <summary>Every email the app tried to send during the test run.</summary>
    public CapturingEmailSender Emails { get; } = new();

    /// <summary>Every webhook request the app sent during the test run.</summary>
    public CapturingWebhookHandler Webhooks { get; } = new();

    public async Task InitializeAsync() => await _postgres.StartAsync();

    public new async Task DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string email)
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand(email, DemoPassword));
        response.EnsureSuccessStatusCode();
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth!.AccessToken);
        return client;
    }

    public static string AdminEmail => DemoTenant.Users[0].Email;
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFactory>
{
    public const string Name = "api";
}
