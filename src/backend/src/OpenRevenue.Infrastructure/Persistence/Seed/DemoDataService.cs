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
    DemoCpqSeeder cpqSeeder,
    DemoContractSeeder contractSeeder,
    DemoBillingSeeder billingSeeder,
    DemoAiSeeder aiSeeder,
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

        // Children first; FKs are RESTRICT except quote lines/approvals, which cascade with their quote.
        // AI artefacts of the demo tenant (spend history in ai_usage is global and deliberately kept).
        await db.CollectionDrafts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.AccountSignals.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.AiConversations.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.KnowledgeChunks.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.KnowledgeArticles.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.PaymentLinks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Payments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.CreditNotes.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.SubscriptionChanges.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Invoices.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Subscriptions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.TaxRules.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Contracts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId)
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.PreviousContractId, (Guid?)null), cancellationToken);
        await db.Contracts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Signatures.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Quotes.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Activities.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Deals.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Contacts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.PriceBookEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.PriceBooks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.Products.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.DiscountRules.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.QuoteTemplates.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        await db.NumberSequences.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(cancellationToken);
        db.ChangeTracker.Clear();

        var staff = await seeder.GetStaffIdsAsync(cancellationToken);
        var summary = await crmSeeder.SeedAsync(staff, cancellationToken);
        var (products, quotes) = await cpqSeeder.SeedAsync(staff, cancellationToken);
        var contracts = await contractSeeder.SeedAsync(cancellationToken);
        var billing = await billingSeeder.SeedAsync(cancellationToken);
        await aiSeeder.SeedArticlesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        await aiSeeder.IndexAsync(cancellationToken); // embeddings after commit: a model hiccup never rolls back the reset

        summary = summary with { Products = products, Quotes = quotes, Contracts = contracts, Subscriptions = billing.Subscriptions, Invoices = billing.Invoices };
        logger.LogWarning("Demo data reset for tenant {TenantId}: {Summary}", tenantId, summary);
        return summary;
    }
}
