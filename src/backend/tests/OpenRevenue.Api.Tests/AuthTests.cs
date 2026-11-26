using System.Net;
using System.Net.Http.Json;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Features.Auth;
using OpenRevenue.Application.Features.Tenants;
using OpenRevenue.Domain.Identity;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AuthTests(ApiFactory factory)
{
    [Fact]
    public async Task Login_with_seeded_admin_returns_token_and_profile()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginCommand(ApiFactory.AdminEmail, ApiFactory.DemoPassword));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var auth = await response.Content.ReadFromJsonAsync<AuthResponse>();
        Assert.NotNull(auth);
        Assert.False(string.IsNullOrWhiteSpace(auth.AccessToken));
        Assert.True(auth.ExpiresAt > DateTimeOffset.UtcNow);
        Assert.Equal(DemoTenant.Id, auth.User.TenantId);
        Assert.Equal(DemoTenant.Name, auth.User.TenantName);
        Assert.Contains(Roles.Admin, auth.User.Roles);
    }

    [Fact]
    public async Task Login_with_wrong_password_returns_401_problem()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login",
            new LoginCommand(ApiFactory.AdminEmail, "not-the-password"));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Login_with_invalid_payload_returns_validation_errors()
    {
        var client = factory.CreateClient();

        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginCommand("not-an-email", ""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("\"email\"", body);
        Assert.Contains("\"password\"", body);
    }

    [Theory]
    [InlineData("/api/auth/me")]
    [InlineData("/api/tenant")]
    public async Task Protected_endpoints_require_a_token(string path)
    {
        var response = await factory.CreateClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("finance@northwind.test", Roles.Finance)]
    [InlineData("sam.rivera@northwind.test", Roles.SalesRep)]
    [InlineData("buyer@acme.test", Roles.Customer)]
    public async Task Me_returns_role_for_each_persona(string email, string expectedRole)
    {
        var client = await factory.CreateAuthenticatedClientAsync(email);

        var me = await client.GetFromJsonAsync<UserDto>("/api/auth/me");

        Assert.NotNull(me);
        Assert.Equal(email, me.Email);
        Assert.Equal([expectedRole], me.Roles);
    }

    [Fact]
    public async Task Current_tenant_is_resolved_from_token()
    {
        var client = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);

        var tenant = await client.GetFromJsonAsync<TenantDto>("/api/tenant");

        Assert.NotNull(tenant);
        Assert.Equal(DemoTenant.Id, tenant.Id);
        Assert.Equal(DemoTenant.Slug, tenant.Slug);
        Assert.Equal("USD", tenant.DefaultCurrency);
    }

    [Fact]
    public async Task Health_and_system_info_are_public()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var info = await client.GetStringAsync("/api/system/info");
        Assert.Contains("\"aiMode\":\"Mock\"", info);
    }
}
