using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.Ai;
using OpenRevenue.Domain.Ai;

namespace OpenRevenue.Infrastructure.Persistence.Seed;

/// <summary>
/// Hand-written FAQ and terms for the Closing Agent's knowledge base (deterministic seed content, never generated),
/// then embeds articles and timeline notes for retrieval. Agents themselves are not run during seeding.
/// </summary>
public sealed class DemoAiSeeder(AppDbContext db, KnowledgeService knowledge, ILogger<DemoAiSeeder> logger)
{
    private static readonly (string Category, string Title, string Body)[] Articles =
    [
        ("Security", "Security and data protection",
            "All customer data is encrypted in transit with TLS 1.2 or later and at rest with AES-256. Access to production systems requires single sign-on with multi-factor authentication and is logged.\n\n" +
            "We run annual third-party penetration tests and continuous vulnerability scanning. A summary of the latest test and our security questionnaire answers are available under NDA from your account manager."),
        ("Security", "Data residency and backups",
            "Customer data is hosted in the EU (Frankfurt) or the US (Virginia); you choose the region when your workspace is created and it does not move without your written approval.\n\n" +
            "Databases are backed up every hour and retained for 35 days. Backups are encrypted and stored in a separate availability zone. We test restores every quarter."),
        ("Service", "Uptime and service levels",
            "We commit to 99.9% monthly uptime for the application, excluding scheduled maintenance announced at least 72 hours in advance. Current and historical availability is published on our status page.\n\n" +
            "If we miss the commitment, you receive a service credit of 10% of that month's subscription fee for each full 0.1% below 99.9%, up to 50%. Credits are applied to the next invoice."),
        ("Service", "Support plans and response times",
            "Standard support is included with every subscription: email and in-app chat, Monday to Friday 08:00–18:00 in your region, with a first response within one business day.\n\n" +
            "Premium support adds 24/7 coverage for urgent issues with a one-hour first response, a named customer success manager and quarterly business reviews."),
        ("Billing", "Payment terms and invoicing",
            "Subscriptions are invoiced in advance for each billing period (monthly, quarterly or annually) and are due 30 days from the invoice date. One-time services such as onboarding are invoiced with the first subscription invoice.\n\n" +
            "You can pay by card through the secure link on every invoice, or by bank transfer quoting the invoice number. Purchase order numbers can be added to invoices on request."),
        ("Billing", "Taxes on invoices",
            "Quoted prices exclude sales tax and VAT. Tax is calculated on each invoice based on your billing address; reverse charge applies to eligible EU business customers who provide a valid VAT number."),
        ("Contract", "Contract term, renewal and cancellation",
            "Subscriptions run for the term on your signed quote, usually 12 months, and renew automatically for the same term unless either party gives written notice at least 30 days before the end date.\n\n" +
            "You can cancel at any time; service continues until the end of the paid period and no further invoices are issued. Fees already paid for the current period are not refunded."),
        ("Contract", "Price protection at renewal",
            "Your per-seat price is locked for the full contract term. At renewal, list price increases for existing customers are capped at 7% per year, and we notify you at least 60 days before the renewal date."),
        ("Contract", "Adding or removing seats mid-term",
            "You can add seats at any time. Added seats are charged pro rata for the rest of the current billing period and then renew with the rest of your subscription.\n\n" +
            "Removing seats takes effect immediately; the unused part of the period is credited to your next invoice. The minimum is the number of seats on your signed quote unless agreed otherwise."),
        ("Onboarding", "Onboarding and implementation",
            "The onboarding package includes a kickoff workshop, guided configuration of your catalog, quote templates and approval rules, a data import of up to 50,000 records and two admin training sessions.\n\n" +
            "Most customers go live within three to four weeks of signing. Data migrations of historical quotes, contracts and invoices are available as a separate fixed-price project."),
        ("Product", "Single sign-on and user provisioning",
            "SAML 2.0 single sign-on works with Microsoft Entra ID, Okta, Google Workspace and other standard identity providers. SCIM provisioning creates, updates and deactivates users automatically.\n\n" +
            "SSO and SCIM are included in the Enterprise plan and available as the SSO & SCIM add-on for Pro."),
        ("Product", "API access and integrations",
            "Every plan includes a REST API with OpenAPI documentation and outbound webhooks for events such as quote signed and invoice paid. The API access tier raises rate limits and adds a sandbox key.\n\n" +
            "Accounting exports are available as CSV, and connectors for common accounting systems are on the roadmap."),
        ("Billing", "Refunds",
            "Because subscriptions can be cancelled at the end of any paid period, we don't offer refunds for partial periods. If you were charged in error, contact billing within 60 days and we will correct the invoice or issue a credit note."),
        ("Contract", "Getting your data out",
            "You own your data. Admins can export quotes, contracts, invoices and CRM records as CSV at any time. After cancellation, your workspace remains available read-only for 30 days for exports, then data is deleted within 30 days."),
    ];

    public async Task<int> SeedArticlesAsync(CancellationToken ct)
    {
        if (await db.KnowledgeArticles.AnyAsync(ct))
        {
            return 0;
        }

        db.KnowledgeArticles.AddRange(Articles.Select(a => new KnowledgeArticle { Category = a.Category, Title = a.Title, Body = a.Body }));
        await db.SaveChangesAsync(ct);
        return Articles.Length;
    }

    /// <summary>Embeds articles and notes. Never fails seeding: retrieval just stays empty until the index job runs.</summary>
    public async Task IndexAsync(CancellationToken ct)
    {
        try
        {
            var articles = await knowledge.IndexArticlesAsync(ct);
            var notes = await knowledge.IndexNotesAsync(1000, ct);
            logger.LogInformation("Indexed {Articles} knowledge chunks and {Notes} notes for retrieval", articles, notes);
        }
        catch (Exception ex) when (ex is AiBudgetExceededException or HttpRequestException or System.ClientModel.ClientResultException)
        {
            logger.LogWarning("Knowledge indexing skipped: {Message}", ex.Message);
        }
    }
}
