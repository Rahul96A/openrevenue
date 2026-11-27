using System.Buffers.Text;
using System.Security.Cryptography;
using Bogus;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Infrastructure.Persistence.Seed;

/// <summary>
/// Deterministic catalog + CPQ demo data: 15 products, two price books (standard and partner),
/// four guardrails, two templates and 30 quotes across every status, with deal amounts synced to quote totals.
/// The Acme "Pro seats expansion" deal is left without a quote so the demo can create one live.
/// </summary>
public sealed class DemoCpqSeeder(AppDbContext db, ISequenceGenerator sequences, TimeProvider clock)
{
    public const string AcmeDemoDealName = "Acme Corporation — Pro seats expansion";
    public const string GlobexPendingDealName = "Globex Industries — Enterprise plan";
    public const int QuoteNumbers = 30;

    private sealed record ProductSpec(
        string Sku, string Name, string Description, ProductType Type, BillingPeriod? Period, string Unit, string Category,
        PricingModel Model, decimal Price, (int From, int? UpTo, decimal Price)[]? Tiers = null);

    private static readonly ProductSpec[] Products =
    [
        new("OR-STARTER", "Starter seat", "Core CRM, quoting and invoicing for small teams.", ProductType.Recurring, BillingPeriod.Monthly, "seat", "Subscriptions", PricingModel.Flat, 29),
        new("OR-PRO", "Pro seat", "CPQ with approvals, e-signature and subscription billing.", ProductType.Recurring, BillingPeriod.Annual, "seat", "Subscriptions", PricingModel.Volume, 588,
            [(1, 24, 588), (25, 99, 528), (100, null, 468)]),
        new("OR-ENT", "Enterprise seat", "Multi-step approvals, audit log, SSO and priority support.", ProductType.Recurring, BillingPeriod.Annual, "seat", "Subscriptions", PricingModel.Volume, 1080,
            [(1, 49, 1080), (50, null, 960)]),
        new("OR-ANALYTICS", "Revenue analytics add-on", "Dashboards for MRR, churn, AR aging and win rates.", ProductType.Recurring, BillingPeriod.Annual, "organization", "Add-ons", PricingModel.Flat, 2400),
        new("OR-AI", "AI agents add-on", "Quote Copilot, collections and renewal agents with spend controls.", ProductType.Recurring, BillingPeriod.Monthly, "organization", "Add-ons", PricingModel.Flat, 400),
        new("OR-API", "API access tier", "Higher rate limits, outbound webhooks and a sandbox key.", ProductType.Recurring, BillingPeriod.Monthly, "organization", "Add-ons", PricingModel.Flat, 250),
        new("OR-SSO", "SSO & SCIM", "SAML single sign-on and automated user provisioning.", ProductType.Recurring, BillingPeriod.Annual, "organization", "Add-ons", PricingModel.Flat, 3000),
        new("OR-SUPPORT", "Premium support", "24/7 support with a named customer success manager.", ProductType.Recurring, BillingPeriod.Annual, "organization", "Support", PricingModel.Flat, 6000),
        new("OR-SANDBOX", "Sandbox environment", "Full-copy sandbox for testing configuration changes.", ProductType.Recurring, BillingPeriod.Monthly, "environment", "Add-ons", PricingModel.Flat, 300),
        new("OR-STORAGE", "Document storage (100 GB block)", "Extra storage for signed contracts and invoice archives.", ProductType.Recurring, BillingPeriod.Monthly, "block", "Add-ons", PricingModel.Graduated, 40,
            [(1, 5, 40), (6, 20, 30), (21, null, 20)]),
        new("OR-ONBOARD", "Onboarding package", "Guided setup, data import and two admin trainings.", ProductType.OneTime, null, "package", "Services", PricingModel.Flat, 5000),
        new("OR-MIGRATE", "Data migration", "Migration of historical quotes, contracts and invoices.", ProductType.OneTime, null, "project", "Services", PricingModel.Flat, 8500),
        new("OR-TRAIN", "Admin training session", "Half-day remote training for administrators.", ProductType.OneTime, null, "session", "Services", PricingModel.Flat, 1200),
        new("OR-INTEGRATE", "Custom integration", "Integration engineering, billed per day.", ProductType.OneTime, null, "day", "Services", PricingModel.Flat, 1800),
        new("OR-HEALTH", "RevOps health check", "Workshop reviewing quote-to-cash process and metrics.", ProductType.OneTime, null, "workshop", "Services", PricingModel.Flat, 2500),
    ];

    private const string DefaultTerms =
        "1. Prices exclude applicable taxes, which are added at invoicing.\n" +
        "2. Subscription fees are billed in advance for each billing period; one-time fees are invoiced on signature.\n" +
        "3. Payment terms: net 30 days from invoice date.\n" +
        "4. The subscription term is 12 months and renews automatically unless cancelled 30 days before the end of the term.";

    public async Task<(int Products, int Quotes)> SeedAsync(IReadOnlyDictionary<string, Guid> staff, CancellationToken ct)
    {
        var faker = new Faker("en") { Random = new Randomizer(DemoCrmSeeder.RandomSeed + 3) };
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);

        // ---- Catalog ------------------------------------------------------------------------------
        var products = Products.ToDictionary(p => p.Sku, p => new Product
        {
            Sku = p.Sku, Name = p.Name, Description = p.Description, Type = p.Type, BillingPeriod = p.Period, Unit = p.Unit, Category = p.Category,
            CreatedAt = now.AddDays(-400),
        });
        db.Products.AddRange(products.Values);

        var standard = new PriceBook { Name = "Standard (USD)", Currency = "USD", IsDefault = true, Description = "List prices for direct customers.", CreatedAt = now.AddDays(-400) };
        var partner = new PriceBook { Name = "Partner & non-profit (USD)", Currency = "USD", Description = "20% below list for resellers and registered non-profits.", CreatedAt = now.AddDays(-300) };
        db.PriceBooks.AddRange(standard, partner);

        var standardEntries = new Dictionary<string, PriceBookEntry>();
        foreach (var spec in Products)
        {
            standardEntries[spec.Sku] = Entry(standard, products[spec.Sku], spec, 1m);
            Entry(partner, products[spec.Sku], spec, 0.8m);
        }

        db.DiscountRules.AddRange(
            new DiscountRule { Name = "Discounts above 15% need Finance approval", Metric = GuardrailMetric.DiscountPercent, Threshold = 15, Action = GuardrailAction.RequireApproval, ApproverRole = Roles.Finance, Step = 1 },
            new DiscountRule { Name = "Discounts above 25% also need Admin approval", Metric = GuardrailMetric.DiscountPercent, Threshold = 25, Action = GuardrailAction.RequireApproval, ApproverRole = Roles.Admin, Step = 2 },
            new DiscountRule { Name = "Quotes over $150,000 need Admin approval", Metric = GuardrailMetric.QuoteTotal, Threshold = 150_000, Action = GuardrailAction.RequireApproval, ApproverRole = Roles.Admin, Step = 2 },
            new DiscountRule { Name = "Maximum discount is 30%", Metric = GuardrailMetric.DiscountPercent, Threshold = 30, Action = GuardrailAction.Block });

        var template = new QuoteTemplate
        {
            Name = "Standard proposal",
            IsDefault = true,
            HeaderText = "Thank you for considering Northwind Demo. This proposal covers the subscription and services we discussed.",
            FooterText = "Northwind Demo Inc. · 100 Example Street, New York, NY · billing@northwind.test",
            DefaultTerms = DefaultTerms,
        };
        db.QuoteTemplates.AddRange(template, new QuoteTemplate
        {
            Name = "Partner proposal",
            AccentColor = "#7C3AED",
            HeaderText = "Partner pricing as agreed in your reseller agreement.",
            FooterText = "Northwind Demo Inc. · Partner program",
            DefaultTerms = DefaultTerms,
        });

        await db.SaveChangesAsync(ct);

        // ---- Quotes -------------------------------------------------------------------------------
        var rules = await db.DiscountRules.AsNoTracking().ToListAsync(ct);
        var deals = await db.Deals.Include(d => d.Company).OrderBy(d => d.Name).ToListAsync(ct);
        var finance = (Id: staff["finance@northwind.test"], Name: "Morgan Patel");
        var admin = (Id: staff["admin@northwind.test"], Name: "Avery Admin");

        List<Deal> InStage(DealStage stage) => deals.Where(d => d.Stage == stage && d.Name != AcmeDemoDealName).ToList();
        var anchors = new[] { "Acme Corporation", "Globex Industries", "Initech" };
        var won = InStage(DealStage.ClosedWon).OrderByDescending(d => anchors.Contains(d.Company!.Name)).ToList();
        var lost = InStage(DealStage.ClosedLost);
        var negotiation = InStage(DealStage.Negotiation);
        var proposal = InStage(DealStage.Proposal).OrderByDescending(d => d.Name == GlobexPendingDealName).ToList();
        var discovery = InStage(DealStage.Discovery);
        var qualification = InStage(DealStage.Qualification);

        var plan = new List<(Deal Deal, QuoteStatus Status, decimal? Discount, bool Revised)>();
        plan.AddRange(won.Take(6).Select(d => (d, QuoteStatus.Accepted, (decimal?)null, false)));
        plan.AddRange(lost.Take(2).Select(d => (d, QuoteStatus.Declined, (decimal?)null, false)));
        plan.AddRange(negotiation.Take(4).Select((d, i) => (d, QuoteStatus.Sent, (decimal?)null, i < 2)));
        plan.AddRange(negotiation.Skip(4).Take(2).Select(d => (d, QuoteStatus.Expired, (decimal?)null, false)));
        plan.Add((negotiation[6], QuoteStatus.PendingApproval, 18m, false));
        plan.Add((proposal[0], QuoteStatus.PendingApproval, 20m, false)); // Globex anchor → Finance inbox
        plan.AddRange(proposal.Skip(1).Take(3).Select(d => (d, QuoteStatus.Sent, (decimal?)null, false)));
        plan.Add((proposal[4], QuoteStatus.PendingApproval, 27m, false)); // Finance then Admin
        plan.Add((proposal[5], QuoteStatus.Approved, 17m, false));
        plan.Add((proposal[6], QuoteStatus.Approved, null, false));
        plan.Add((proposal[7], QuoteStatus.Rejected, 28m, false));
        plan.AddRange(discovery.Take(4).Select(d => (d, QuoteStatus.Draft, (decimal?)null, false)));
        plan.AddRange(qualification.Take(3).Select(d => (d, QuoteStatus.Draft, (decimal?)null, false)));

        var built = new List<(Quote Quote, Quote? Previous)>();
        foreach (var (deal, status, discount, revised) in plan)
        {
            var quote = NewQuote(deal, standard, template, today);
            quote.ReplaceLines(Lines(faker, standardEntries, products, discount));
            ApplyStatus(quote, deal, status, faker, now, today, rules, finance, admin);

            Quote? previous = null;
            if (revised)
            {
                // v1 had fewer seats and was replaced by the quote that's out now.
                previous = NewQuote(deal, standard, template, today);
                previous.ReplaceLines(quote.Lines.Select(l => l.CopyForNewVersion()).Select((l, i) => i == 0 ? Reprice(l, standardEntries, products, Math.Max(5, l.Quantity * 3 / 4)) : l).ToList());
                previous.Status = QuoteStatus.Superseded;
                previous.SentAt = quote.SentAt!.Value.AddDays(-9);
                previous.SubmittedAt = previous.ApprovedAt = previous.SentAt;
                previous.CreatedAt = previous.SentAt.Value.AddDays(-1);
                previous.ValidUntil = DateOnly.FromDateTime(previous.SentAt.Value.UtcDateTime).AddDays(30);
            }

            built.Add((quote, previous));
            if (status != QuoteStatus.Declined)
            {
                deal.Amount = quote.Total; // pipeline reflects the latest quote
            }
        }

        // Numbers follow creation order, like they would in real use.
        foreach (var (quote, previous) in built.OrderBy(b => (b.Previous ?? b.Quote).CreatedAt))
        {
            var number = (int)await sequences.NextAsync(Sequences.Quote, Sequences.QuoteStart, ct);
            quote.Number = number;
            if (previous is not null)
            {
                previous.Number = number;
                previous.Version = 1;
                quote.Version = 2;
                db.Quotes.Add(previous);
            }

            db.Quotes.Add(quote);
            AddTimeline(quote, previous);
        }

        await db.SaveChangesAsync(ct);
        return (products.Count, built.Count);

        void AddTimeline(Quote quote, Quote? previous)
        {
            var deal = deals.Single(d => d.Id == quote.DealId);
            var actorId = deal.OwnerId;
            var actor = actorId == staff["sam.rivera@northwind.test"] ? "Sam Rivera" : actorId == staff["jordan.lee@northwind.test"] ? "Jordan Lee" : "Avery Admin";
            void Log(string subject, DateTimeOffset at, string? body = null) => db.Activities.Add(new ActivityLog
            {
                Kind = ActivityKind.System, Subject = subject, Body = body, CompanyId = deal.CompanyId, DealId = deal.Id,
                ActorId = actorId, ActorName = actor, OccurredAt = at, CreatedAt = at,
            });

            Log($"Quote {quote.DisplayNumber} created", (previous ?? quote).CreatedAt);
            if (previous?.SentAt is { } firstSent) Log($"{quote.DisplayNumber} v1 sent", firstSent);
            if (previous is not null) Log($"{quote.DisplayNumber} revised: v1 → v2", quote.CreatedAt, "Customer asked for more seats at the volume price.");
            if (quote.SubmittedAt is { } submitted && quote.Approvals.Count > 0) Log($"{quote.DisplayNumber} v{quote.Version} submitted for approval", submitted);
            if (quote.SentAt is { } sent) Log($"{quote.DisplayNumber} v{quote.Version} sent", sent);
            if (quote.AcceptedAt is { } accepted) Log($"{quote.DisplayNumber} v{quote.Version} accepted by the customer", accepted);
            if (quote.DeclinedAt is { } declined) Log($"{quote.DisplayNumber} v{quote.Version} declined by the customer", declined);
        }
    }

    private PriceBookEntry Entry(PriceBook book, Product product, ProductSpec spec, decimal factor)
    {
        var entry = new PriceBookEntry
        {
            PriceBookId = book.Id,
            ProductId = product.Id,
            PricingModel = spec.Model,
            UnitPrice = decimal.Round(spec.Price * factor, 2),
            Tiers = spec.Tiers?.Select(t => new PriceTier { FromQuantity = t.From, UpTo = t.UpTo, UnitPrice = decimal.Round(t.Price * factor, 2) }).ToList() ?? [],
        };
        db.PriceBookEntries.Add(entry);
        return entry;
    }

    private static Quote NewQuote(Deal deal, PriceBook book, QuoteTemplate template, DateOnly today) => new()
    {
        Title = deal.Name,
        DealId = deal.Id,
        CompanyId = deal.CompanyId,
        ContactId = deal.PrimaryContactId,
        OwnerId = deal.OwnerId,
        PriceBookId = book.Id,
        TemplateId = template.Id,
        Currency = book.Currency,
        ValidUntil = today.AddDays(30),
        Terms = template.DefaultTerms,
    };

    private static List<QuoteLineItem> Lines(Faker faker, Dictionary<string, PriceBookEntry> entries, Dictionary<string, Product> products, decimal? discount)
    {
        var seatSku = faker.Random.WeightedRandom(["OR-PRO", "OR-ENT", "OR-STARTER"], [0.6f, 0.25f, 0.15f]);
        var seats = seatSku switch
        {
            "OR-STARTER" => faker.Random.Int(5, 40),
            "OR-ENT" => faker.Random.Int(20, 110), // keeps ordinary quotes under the $150k admin threshold
            _ => faker.Random.Int(10, 120),
        };
        var baseDiscount = discount ?? faker.PickRandom(0m, 0m, 5m, 8m, 10m, 12m);

        var lines = new List<QuoteLineItem> { Line(seatSku, seats, baseDiscount) };
        var addOns = seatSku == "OR-ENT" ? new[] { "OR-SSO", "OR-SUPPORT", "OR-ANALYTICS" } : new[] { "OR-ANALYTICS", "OR-AI", "OR-API", "OR-SANDBOX" };
        foreach (var sku in faker.PickRandom(addOns, faker.Random.Int(0, 2)))
        {
            lines.Add(Line(sku, 1, faker.Random.Bool(0.5f) ? baseDiscount : 0));
        }

        if (faker.Random.Bool(0.7f)) lines.Add(Line("OR-ONBOARD", 1, 0));
        if (faker.Random.Bool(0.25f)) lines.Add(Line("OR-MIGRATE", 1, 0));
        if (faker.Random.Bool(0.2f)) lines.Add(Line("OR-TRAIN", faker.Random.Int(1, 3), 0));
        return lines;

        QuoteLineItem Line(string sku, int quantity, decimal pct) => QuoteLineItem.Create(products[sku], entries[sku], quantity, pct);
    }

    private static QuoteLineItem Reprice(QuoteLineItem line, Dictionary<string, PriceBookEntry> entries, Dictionary<string, Product> products, int quantity) =>
        QuoteLineItem.Create(products[line.Sku], entries[line.Sku], quantity, line.DiscountPercent);

    private static void ApplyStatus(
        Quote quote, Deal deal, QuoteStatus status, Faker faker, DateTimeOffset now, DateOnly today,
        IReadOnlyList<DiscountRule> rules, (Guid Id, string Name) finance, (Guid Id, string Name) admin)
    {
        quote.Status = status;
        switch (status)
        {
            case QuoteStatus.Draft:
                quote.CreatedAt = now.AddDays(-faker.Random.Int(1, 10));
                break;

            case QuoteStatus.Sent:
            {
                var sent = now.AddDays(-faker.Random.Int(2, 20)).AddHours(-faker.Random.Int(0, 8));
                quote.CreatedAt = sent.AddDays(-2);
                quote.SubmittedAt = quote.ApprovedAt = quote.SentAt = sent;
                quote.ValidUntil = today.AddDays(faker.Random.Int(7, 30));
                quote.PublicToken = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
                quote.PublicTokenExpiresAt = new DateTimeOffset(quote.ValidUntil.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.Zero);
                break;
            }

            case QuoteStatus.Expired:
            {
                var sent = now.AddDays(-faker.Random.Int(40, 60));
                quote.CreatedAt = sent.AddDays(-2);
                quote.SubmittedAt = quote.ApprovedAt = quote.SentAt = sent;
                quote.ValidUntil = DateOnly.FromDateTime(sent.UtcDateTime).AddDays(30);
                break;
            }

            case QuoteStatus.Accepted or QuoteStatus.Declined:
            {
                var closed = deal.ClosedAt ?? now.AddDays(-30);
                var sent = closed.AddDays(-faker.Random.Int(5, 15));
                quote.CreatedAt = sent.AddDays(-3);
                quote.SubmittedAt = quote.ApprovedAt = quote.SentAt = sent;
                quote.ValidUntil = DateOnly.FromDateTime(sent.UtcDateTime).AddDays(30);
                if (status == QuoteStatus.Accepted) quote.AcceptedAt = closed;
                else quote.DeclinedAt = closed;
                break;
            }

            case QuoteStatus.PendingApproval or QuoteStatus.Approved or QuoteStatus.Rejected:
            {
                var submitted = now.AddHours(-faker.Random.Int(3, 60));
                quote.CreatedAt = submitted.AddHours(-faker.Random.Int(2, 30));
                quote.SubmittedAt = submitted;
                var guardrails = quote.EvaluateGuardrails(rules);
                var firstStep = guardrails.RequiredApprovals.Select(a => a.Step).DefaultIfEmpty(1).Min();
                foreach (var required in guardrails.RequiredApprovals)
                {
                    var approval = new QuoteApproval
                    {
                        Step = required.Step,
                        ApproverRole = required.ApproverRole,
                        Reason = string.Join("; ", required.Reasons),
                        Status = required.Step == firstStep ? ApprovalStatus.Pending : ApprovalStatus.Waiting,
                        CreatedAt = submitted,
                    };

                    if (status == QuoteStatus.Approved)
                    {
                        Decide(approval, ApprovalStatus.Approved, required.ApproverRole == Roles.Admin ? admin : finance, submitted.AddHours(3), "Approved — strategic account with a multi-year roadmap.");
                    }
                    else if (status == QuoteStatus.Rejected)
                    {
                        if (required.Step == firstStep)
                        {
                            Decide(approval, ApprovalStatus.Rejected, finance, submitted.AddHours(5),
                                "28% is too deep for a one-year term. Offer 18% with a two-year commitment instead.");
                        }
                        else
                        {
                            approval.Status = ApprovalStatus.Cancelled;
                        }
                    }

                    quote.Approvals.Add(approval);
                }

                if (status == QuoteStatus.Approved) quote.ApprovedAt = submitted.AddHours(3);
                break;
            }
        }
    }

    private static void Decide(QuoteApproval approval, ApprovalStatus status, (Guid Id, string Name) by, DateTimeOffset at, string comment)
    {
        approval.Status = status;
        approval.DecidedById = by.Id;
        approval.DecidedByName = by.Name;
        approval.DecidedAt = at;
        approval.Comment = comment;
    }
}
