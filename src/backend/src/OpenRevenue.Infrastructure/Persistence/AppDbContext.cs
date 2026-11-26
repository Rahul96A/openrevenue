using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Tenants;
using OpenRevenue.Infrastructure.Identity;

namespace OpenRevenue.Infrastructure.Persistence;

public static class QueryFilters
{
    public const string Tenant = "Tenant";
    public const string SoftDelete = "SoftDelete";
}

public sealed class AppDbContext(DbContextOptions<AppDbContext> options, ITenantContext tenantContext)
    : IdentityDbContext<AppUser, AppRole, Guid>(options), IAppDbContext, IDataProtectionKeyContext
{
    /// <summary>ASP.NET Core Data Protection keys, persisted so tokens (e.g. magic links) survive container restarts.</summary>
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();

    /// <summary>
    /// Read by the tenant query filter on every query. EF Core parameterises member access on the context,
    /// so each DbContext instance filters by its own tenant. A null tenant matches nothing (fail closed).
    /// </summary>
    internal Guid? CurrentTenantId => tenantContext.TenantId;

    public DbSet<Tenant> Tenants => Set<Tenant>();
    public DbSet<Company> Companies => Set<Company>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Deal> Deals => Set<Deal>();
    public DbSet<ActivityLog> Activities => Set<ActivityLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money everywhere is decimal(18,2); currency codes are fixed-length ISO-4217.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        foreach (var entityType in builder.Model.GetEntityTypes().Where(t => t.BaseType is null))
        {
            var clrType = entityType.ClrType;
            if (typeof(ITenantEntity).IsAssignableFrom(clrType))
            {
                ApplyTenantFilterMethod.MakeGenericMethod(clrType).Invoke(this, [builder]);
            }

            if (typeof(ISoftDelete).IsAssignableFrom(clrType))
            {
                ApplySoftDeleteFilterMethod.MakeGenericMethod(clrType).Invoke(this, [builder]);
            }
        }
    }

    private static readonly MethodInfo ApplyTenantFilterMethod =
        typeof(AppDbContext).GetMethod(nameof(ApplyTenantFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ApplySoftDeleteFilterMethod =
        typeof(AppDbContext).GetMethod(nameof(ApplySoftDeleteFilter), BindingFlags.Instance | BindingFlags.NonPublic)!;

    private void ApplyTenantFilter<TEntity>(ModelBuilder builder) where TEntity : class, ITenantEntity
    {
        builder.Entity<TEntity>().HasQueryFilter(QueryFilters.Tenant, e => e.TenantId == CurrentTenantId);
        builder.Entity<TEntity>().HasIndex(e => e.TenantId);
    }

    private void ApplySoftDeleteFilter<TEntity>(ModelBuilder builder) where TEntity : class, ISoftDelete
    {
        builder.Entity<TEntity>().HasQueryFilter(QueryFilters.SoftDelete, e => !e.IsDeleted);
    }
}
