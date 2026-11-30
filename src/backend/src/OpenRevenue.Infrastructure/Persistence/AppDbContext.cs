using System.Reflection;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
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
    public DbSet<Product> Products => Set<Product>();
    public DbSet<PriceBook> PriceBooks => Set<PriceBook>();
    public DbSet<PriceBookEntry> PriceBookEntries => Set<PriceBookEntry>();
    public DbSet<DiscountRule> DiscountRules => Set<DiscountRule>();
    public DbSet<QuoteTemplate> QuoteTemplates => Set<QuoteTemplate>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<QuoteLineItem> QuoteLineItems => Set<QuoteLineItem>();
    public DbSet<QuoteApproval> QuoteApprovals => Set<QuoteApproval>();
    public DbSet<Signature> Signatures => Set<Signature>();
    public DbSet<Contract> Contracts => Set<Contract>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<SubscriptionItem> SubscriptionItems => Set<SubscriptionItem>();
    public DbSet<SubscriptionChange> SubscriptionChanges => Set<SubscriptionChange>();
    public DbSet<TaxRule> TaxRules => Set<TaxRule>();
    public DbSet<Invoice> Invoices => Set<Invoice>();
    public DbSet<InvoiceLine> InvoiceLines => Set<InvoiceLine>();
    public DbSet<CreditNote> CreditNotes => Set<CreditNote>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<PaymentLink> PaymentLinks => Set<PaymentLink>();
    public DbSet<AiUsage> AiUsages => Set<AiUsage>();
    public DbSet<AiCacheEntry> AiCacheEntries => Set<AiCacheEntry>();
    public DbSet<AiConversation> AiConversations => Set<AiConversation>();
    public DbSet<AiMessage> AiMessages => Set<AiMessage>();
    public DbSet<KnowledgeArticle> KnowledgeArticles => Set<KnowledgeArticle>();
    public DbSet<KnowledgeChunk> KnowledgeChunks => Set<KnowledgeChunk>();
    public DbSet<CollectionDraft> CollectionDrafts => Set<CollectionDraft>();
    public DbSet<AccountSignal> AccountSignals => Set<AccountSignal>();
    public DbSet<Domain.Integrations.WebhookEndpoint> WebhookEndpoints => Set<Domain.Integrations.WebhookEndpoint>();
    public DbSet<Domain.Integrations.WebhookDelivery> WebhookDeliveries => Set<Domain.Integrations.WebhookDelivery>();
    public DbSet<Domain.Integrations.OutboxEmail> OutboxEmails => Set<Domain.Integrations.OutboxEmail>();
    public DbSet<Configurations.NumberSequence> NumberSequences => Set<Configurations.NumberSequence>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Money everywhere is decimal(18,2); currency codes are fixed-length ISO-4217.
        configurationBuilder.Properties<decimal>().HavePrecision(18, 2);
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // The tenants table itself is scoped too: queries like "the tenant's currency" can only ever see
        // the caller's own tenant. Login and seeding opt out explicitly with IgnoreQueryFilters().
        builder.Entity<Tenant>().HasQueryFilter(QueryFilters.Tenant, t => t.Id == CurrentTenantId);

        foreach (var entityType in builder.Model.GetEntityTypes().Where(t => t.BaseType is null))
        {
            var clrType = entityType.ClrType;

            // Domain entities assign their own UUIDv7 ids. Declaring the key as never store-generated lets EF
            // treat new children found through navigations (e.g. quote lines) as inserts instead of updates.
            if (typeof(Entity).IsAssignableFrom(clrType))
            {
                builder.Entity(clrType).Property(nameof(Entity.Id)).ValueGeneratedNever();
            }
            if (typeof(ITenantEntity).IsAssignableFrom(clrType))
            {
                ApplyTenantFilterMethod.MakeGenericMethod(clrType).Invoke(this, [builder]);
            }

            if (typeof(ISoftDelete).IsAssignableFrom(clrType))
            {
                ApplySoftDeleteFilterMethod.MakeGenericMethod(clrType).Invoke(this, [builder]);
            }
        }

        if (Database.IsSqlServer())
        {
            SqlServerModelAdjustments.Apply(builder);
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
