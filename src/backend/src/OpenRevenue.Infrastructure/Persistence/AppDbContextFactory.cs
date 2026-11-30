using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using OpenRevenue.Application.Abstractions;

namespace OpenRevenue.Infrastructure.Persistence;

/// <summary>
/// Used only by `dotnet ef` at design time for the Postgres migrations in this assembly. Never used at runtime.
/// SQL Server migrations have their own factory in OpenRevenue.Migrations.SqlServer.
/// </summary>
internal sealed class AppDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__Postgres")
                               ?? "Host=localhost;Port=15432;Database=openrevenue;Username=openrevenue";
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseSetup.Configure(options, DatabaseProvider.Postgres, connectionString);
        return new AppDbContext(options.Options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid? TenantId => null;
        public IDisposable UseTenant(Guid tenantId) => throw new NotSupportedException();
    }
}
