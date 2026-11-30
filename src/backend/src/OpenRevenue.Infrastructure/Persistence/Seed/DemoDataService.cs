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

        // SQL Server runs with a retrying execution strategy, which requires user transactions to go through it.
        var summary = await db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // Children first; FKs are RESTRICT except quote lines/approvals, which cascade with their quote.
            // AI artefacts of the demo tenant (spend history in ai_usage is global and deliberately kept).
            await db.CollectionDrafts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.AccountSignals.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.AiConversations.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.KnowledgeChunks.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.KnowledgeArticles.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.PaymentLinks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Payments.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.CreditNotes.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.SubscriptionChanges.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Invoices.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Subscriptions.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.TaxRules.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Contracts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.PreviousContractId, (Guid?)null), ct);
            await db.Contracts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Signatures.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Quotes.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Activities.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Deals.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Contacts.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Companies.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.PriceBookEntries.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.PriceBooks.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.Products.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.DiscountRules.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.QuoteTemplates.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.NumberSequences.Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.OutboxEmails.IgnoreQueryFilters().Where(x => x.TenantId == tenantId).ExecuteDeleteAsync(ct);
            db.ChangeTracker.Clear();

            var staff = await seeder.GetStaffIdsAsync(ct);
            var summary = await crmSeeder.SeedAsync(staff, ct);
            var (products, quotes) = await cpqSeeder.SeedAsync(staff, ct);
            var contracts = await contractSeeder.SeedAsync(ct);
            var billing = await billingSeeder.SeedAsync(ct);
            await aiSeeder.SeedArticlesAsync(ct);
            await transaction.CommitAsync(ct);
            return summary with { Products = products, Quotes = quotes, Contracts = contracts, Subscriptions = billing.Subscriptions, Invoices = billing.Invoices };
        }, cancellationToken);
        await aiSeeder.IndexAsync(cancellationToken); // embeddings after commit: a model hiccup never rolls back the reset

        logger.LogWarning("Demo data reset for tenant {TenantId}: {Summary}", tenantId, summary);
        return summary;
    }
}
