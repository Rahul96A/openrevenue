using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Migrations.SqlServer;

/// <summary>
/// Used only by `dotnet ef` at design time to build the SQL Server model for these migrations:
/// <code>dotnet ef migrations add &lt;Name&gt; -p src/OpenRevenue.Migrations.SqlServer -s src/OpenRevenue.Migrations.SqlServer</code>
/// No database connection is needed to add a migration.
/// </summary>
internal sealed class SqlServerDesignTimeFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__SqlServer")
                               ?? "Server=localhost,11433;Database=openrevenue;User Id=sa;TrustServerCertificate=True";
        var options = new DbContextOptionsBuilder<AppDbContext>();
        DatabaseSetup.Configure(options, DatabaseProvider.SqlServer, connectionString);
        return new AppDbContext(options.Options, new DesignTimeTenantContext());
    }

    private sealed class DesignTimeTenantContext : ITenantContext
    {
        public Guid? TenantId => null;
        public IDisposable UseTenant(Guid tenantId) => throw new NotSupportedException();
    }
}
