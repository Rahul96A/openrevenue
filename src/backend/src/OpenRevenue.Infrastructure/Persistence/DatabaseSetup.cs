using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using OpenRevenue.Infrastructure.Persistence.Configurations;

namespace OpenRevenue.Infrastructure.Persistence;

/// <summary>Which relational database the API talks to.</summary>
public enum DatabaseProvider
{
    /// <summary>PostgreSQL 16 + pgvector — docker compose and the default everywhere.</summary>
    Postgres,

    /// <summary>SQL Server 2025 / Azure SQL Database (e.g. the free offer) — native VECTOR type, LIKE-based search.</summary>
    SqlServer,
}

/// <summary>
/// Chooses and configures the EF Core provider from <c>Database:Provider</c> (Postgres | SqlServer) and the matching
/// connection string (<c>ConnectionStrings:Postgres</c> or <c>ConnectionStrings:SqlServer</c>).
/// </summary>
public static class DatabaseSetup
{
    public const string ProviderKey = "Database:Provider";
    public const string MigrationsHistoryTable = "__ef_migrations_history";
    public const string SqlServerMigrationsAssembly = "OpenRevenue.Migrations.SqlServer";

    public static DatabaseProvider GetProvider(IConfiguration configuration)
    {
        var value = configuration[ProviderKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return DatabaseProvider.Postgres;
        }

        return Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider) && Enum.IsDefined(provider)
            ? provider
            : throw new InvalidOperationException($"{ProviderKey} must be 'Postgres' or 'SqlServer' (got '{value}').");
    }

    public static string ConnectionStringName(DatabaseProvider provider) =>
        provider == DatabaseProvider.SqlServer ? "SqlServer" : "Postgres";

    public static string GetConnectionString(IConfiguration configuration, DatabaseProvider provider)
    {
        var name = ConnectionStringName(provider);
        return configuration.GetConnectionString(name)
               ?? throw new InvalidOperationException($"Connection string '{name}' is not configured ({ProviderKey}={provider}).");
    }

    public static void Configure(DbContextOptionsBuilder options, DatabaseProvider provider, string connectionString)
    {
        if (provider == DatabaseProvider.SqlServer)
        {
            options.UseSqlServer(connectionString, sql =>
            {
                sql.MigrationsHistoryTable(MigrationsHistoryTable);
                sql.MigrationsAssembly(SqlServerMigrationsAssembly);
                // Azure SQL serverless databases pause when idle; the first connection after a pause fails with
                // 40613 ("database not currently available") for up to a minute while it resumes.
                sql.ExecutionStrategy(dependencies => new ResilientSqlServerExecutionStrategy(dependencies));
                sql.CommandTimeout(60);
            });
        }
        else
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable(MigrationsHistoryTable);
                npgsql.MigrationsAssembly(typeof(AppDbContext).Assembly.FullName);
            });
        }

        options
            .UseSnakeCaseNamingConvention()
            // Required navigations (e.g. Deal → Company) cross the soft-delete filter. Deleting a company
            // soft-deletes its deals and contacts too, so the interaction EF warns about can't occur.
            .ConfigureWarnings(w => w.Ignore(CoreEventId.PossibleIncorrectRequiredNavigationWithQueryFilterInteractionWarning));
    }
}

/// <summary>
/// SQL Server retries for Azure SQL: the usual transient errors, 40613 while a paused serverless database resumes, and
/// broken pooled connections. When a request is aborted mid-query (e.g. a user closes a streaming AI chat), SqlClient can
/// return a connection whose cancelled read is still pending to the pool; the next command on it fails with a transport
/// error ("another read operation is pending"). SqlClient discards that connection, so a retry gets a healthy one.
/// </summary>
internal sealed class ResilientSqlServerExecutionStrategy(ExecutionStrategyDependencies dependencies)
    : SqlServerRetryingExecutionStrategy(dependencies, maxRetryCount: 8, maxRetryDelay: TimeSpan.FromSeconds(15), errorNumbersToAdd: [40613])
{
    protected override bool ShouldRetryOn(Exception exception) =>
        base.ShouldRetryOn(exception) || IsBrokenConnection(exception);

    internal static bool IsBrokenConnection(Exception exception) =>
        exception is SqlException { InnerException: NotSupportedException or IOException or ObjectDisposedException };
}

/// <summary>
/// The entity configurations are written for Postgres (the migrations snapshot depends on them, so they stay as they
/// are). On SQL Server this pass swaps the few Postgres-only bits for equivalents after they've been applied.
/// </summary>
internal static class SqlServerModelAdjustments
{
    public static void Apply(ModelBuilder builder)
    {
        foreach (var entityType in builder.Model.GetEntityTypes().ToList())
        {
            // Generated tsvector columns + GIN indexes: SQL Server search uses LIKE over the source columns instead.
            if (entityType.FindProperty(SearchVector.Property) is { } searchVector)
            {
                foreach (var index in entityType.GetIndexes().Where(i => i.Properties.Contains(searchVector)).ToList())
                {
                    entityType.RemoveIndex(index);
                }

                entityType.RemoveProperty(searchVector);
            }

            // jsonb → nvarchar(max); the JSON is only stored and read back whole.
            foreach (var property in entityType.GetProperties())
            {
                if (string.Equals(property.GetColumnType(), "jsonb", StringComparison.OrdinalIgnoreCase))
                {
                    property.SetColumnType("nvarchar(max)");
                }
            }

            // Filtered indexes use Postgres boolean literals; SQL Server bit columns compare with 0/1.
            foreach (var index in entityType.GetIndexes())
            {
                if (index.GetFilter() is { } filter)
                {
                    index.SetFilter(filter.Replace("= true", "= 1", StringComparison.Ordinal)
                        .Replace("= false", "= 0", StringComparison.Ordinal));
                }
            }
        }
    }
}
