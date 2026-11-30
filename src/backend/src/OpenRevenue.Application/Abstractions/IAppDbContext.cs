using Microsoft.EntityFrameworkCore;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Tenants;

namespace OpenRevenue.Application.Abstractions;

/// <summary>Unit of work exposed to Application handlers. Tenant and soft-delete filters are applied automatically.</summary>
public interface IAppDbContext
{
    DbSet<Tenant> Tenants { get; }
    DbSet<Company> Companies { get; }
    DbSet<Contact> Contacts { get; }
    DbSet<Deal> Deals { get; }
    DbSet<ActivityLog> Activities { get; }
    DbSet<Product> Products { get; }
    DbSet<PriceBook> PriceBooks { get; }
    DbSet<PriceBookEntry> PriceBookEntries { get; }
    DbSet<DiscountRule> DiscountRules { get; }
    DbSet<QuoteTemplate> QuoteTemplates { get; }
    DbSet<Quote> Quotes { get; }
    DbSet<QuoteLineItem> QuoteLineItems { get; }
    DbSet<QuoteApproval> QuoteApprovals { get; }
    DbSet<Signature> Signatures { get; }
    DbSet<Contract> Contracts { get; }
    DbSet<Subscription> Subscriptions { get; }
    DbSet<SubscriptionItem> SubscriptionItems { get; }
    DbSet<SubscriptionChange> SubscriptionChanges { get; }
    DbSet<TaxRule> TaxRules { get; }
    DbSet<Invoice> Invoices { get; }
    DbSet<InvoiceLine> InvoiceLines { get; }
    DbSet<CreditNote> CreditNotes { get; }
    DbSet<Payment> Payments { get; }
    DbSet<PaymentLink> PaymentLinks { get; }
    DbSet<AiUsage> AiUsages { get; }
    DbSet<AiConversation> AiConversations { get; }
    DbSet<AiMessage> AiMessages { get; }
    DbSet<KnowledgeArticle> KnowledgeArticles { get; }
    DbSet<KnowledgeChunk> KnowledgeChunks { get; }
    DbSet<CollectionDraft> CollectionDrafts { get; }
    DbSet<AccountSignal> AccountSignals { get; }
    DbSet<Domain.Integrations.WebhookEndpoint> WebhookEndpoints { get; }
    DbSet<Domain.Integrations.WebhookDelivery> WebhookDeliveries { get; }
    DbSet<Domain.Integrations.OutboxEmail> OutboxEmails { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
