using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;

namespace OpenRevenue.Infrastructure.Persistence.Seed;

/// <summary>
/// One-click "reset before the client meeting": hard-deletes the demo tenant's business data
/// (including soft-deleted rows) and re-runs the deterministic seed, in one transaction.
/// Users, roles and tenant settings are kept. Only the demo tenant can be reset.
/// </summary>
internal sealed class DemoDataService(
    AppDbContext db,
    ITenantContext tenantContext,
    DemoSeeder seeder,
    DemoCrmSeeder crmSeeder,
    IOptions<SeedOptions> options,
    ILogger<DemoDataService> logger) : IDemoDataService
{
    public async Task<DemoDataSummary> ResetAsync(CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId ?? throw new ForbiddenException("No tenant in context.");
        if (!options.Value.AllowReset || tenantId != DemoTenant.Id)
        {
            throw new BusinessRuleException("reset_not_allowed", "Only the demo tenant can be reset, and resets must be enabled (Seed:AllowReset).");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // Children first; FKs are RESTRICT. Phase 3+ tables are added here as they appear.
        await db.Activities.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Deals.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Contacts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        db.ChangeTracker.Clear();

        var summary = await crmSeeder.SeedAsync(await seeder.GetStaffIdsAsync(cancellationToken), cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        logger.LogWarning("Demo data reset for tenant {TenantId}: {Summary}", tenantId, summary);
        return summary;
    }
}
