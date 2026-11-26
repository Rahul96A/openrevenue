using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Tenants;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class TenancyTests(ApiFactory factory)
{
    [Fact]
    public async Task Auditing_stamps_created_and_soft_delete_hides_rows()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var slug = $"t-{Guid.NewGuid():N}"[..20];

        var tenant = new Tenant { Name = "Soft Delete Co", Slug = slug };
        db.Tenants.Add(tenant);
        await db.SaveChangesAsync();

        Assert.NotEqual(default, tenant.CreatedAt);
        Assert.Equal("system", tenant.CreatedBy);

        db.Tenants.Remove(tenant);
        await db.SaveChangesAsync();

        Assert.False(await db.Tenants.AnyAsync(t => t.Slug == slug));
        var raw = await db.Tenants.IgnoreQueryFilters().SingleAsync(t => t.Slug == slug);
        Assert.True(raw.IsDeleted);
        Assert.NotNull(raw.DeletedAt);
    }

    [Fact]
    public async Task Tenant_context_override_is_scoped()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var tenantContext = scope.ServiceProvider.GetRequiredService<ITenantContext>();
        var other = Guid.CreateVersion7();

        Assert.Null(tenantContext.TenantId);
        using (tenantContext.UseTenant(DemoTenant.Id))
        {
            Assert.Equal(DemoTenant.Id, tenantContext.TenantId);
            using (tenantContext.UseTenant(other))
            {
                Assert.Equal(other, tenantContext.TenantId);
            }

            Assert.Equal(DemoTenant.Id, tenantContext.TenantId);
        }

        Assert.Null(tenantContext.TenantId);
    }
}
