using System.ComponentModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Application.Features.Reporting;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Ai;

public sealed record ProposedLine(
    [property: Description("Catalog SKU, e.g. OR-PRO")] string Sku,
    [property: Description("Quantity (seats, packages…)")] int Quantity,
    [property: Description("Line discount in percent, 0-100")] decimal DiscountPercent);

public sealed record QuoteProposalLine(Guid ProductId, string Sku, string Name, string Cadence, int Quantity, decimal DiscountPercent, decimal ListUnitPrice, decimal NetAmount, decimal FirstYearAmount);

public sealed record QuoteProposal(
    Guid DealId, string DealName, string CompanyName, Guid PriceBookId, string Title, string Currency,
    IReadOnlyList<QuoteProposalLine> Lines, decimal Total, decimal RecurringAnnualTotal, decimal OneTimeTotal, decimal MaxDiscountPercent,
    bool NeedsApproval, IReadOnlyList<string> ApprovalReasons, bool Blocked, IReadOnlyList<string> BlockReasons);

public sealed record EmailDraft(Guid QuoteId, string QuoteNumber, string To, string Subject, string Body);

/// <summary>Agent 1 — Quote Copilot (internal). Proposes draft quotes, summarises deals, drafts cover emails.</summary>
public sealed class QuoteCopilotAgent(IAppDbContext db, QuotePricer pricer, ISender sender, TimeProvider clock) : IAgent
{
    public AgentKind Kind => AgentKind.QuoteCopilot;
    public IReadOnlyList<string> AllowedRoles { get; } = [Roles.Admin, Roles.SalesRep, Roles.Finance];

    public async Task<string> BuildSystemPromptAsync(AgentContext context, CancellationToken ct)
    {
        var deal = context.DealId is { } id
            ? await db.Deals.AsNoTracking().Where(d => d.Id == id).Select(d => new { d.Id, d.Name, Company = d.Company!.Name, d.Stage }).FirstOrDefaultAsync(ct)
            : null;
        return $"""
            You are Quote Copilot inside OpenRevenue, assisting {context.ActorName}. Today is {Today:yyyy-MM-dd}.
            You can: find open deals, look up catalog products, propose draft quotes, summarise a deal's history and draft quote cover emails.
            Rules:
            - Never invent prices or totals; they come only from propose_quote. Use catalog SKUs from search_products.
            - You only propose. A person reviews every quote and email before anything is saved or sent; say so briefly.
            - If the request names a company, call find_deals first to get the deal id (prefer the current deal when one is open).
            - If a discount triggers an approval, mention who must approve.
            - Answer in at most 120 words, plain text, no tables.
            {(deal is null ? "No deal is open." : $"Current deal id: {deal.Id} — \"{deal.Name}\" for {deal.Company} (stage {deal.Stage}).")}
            """;
    }

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public IReadOnlyList<AIFunction> BuildTools(AgentContext context, AgentToolRecorder recorder) =>
    [
        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Company name or part of it")] string companyName, CancellationToken ct) =>
            {
                var term = companyName.Trim().ToLowerInvariant();
                return await db.Deals.AsNoTracking()
                    .Where(d => d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost && d.Company!.Name.ToLower().Contains(term))
                    .OrderByDescending(d => d.Amount).Take(5)
                    .Select(d => new { dealId = d.Id, deal = d.Name, company = d.Company!.Name, stage = d.Stage.ToString(), amount = d.Amount })
                    .ToListAsync(ct);
            }, "find_deals", "Find open deals by company name."), "deal search"),

        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Words to match in the product name or SKU; empty for the whole catalog")] string? query = null, CancellationToken ct = default) =>
            {
                var book = await DefaultPriceBookAsync(ct);
                var q = db.PriceBookEntries.AsNoTracking().Where(e => e.PriceBookId == book && e.Product!.IsActive);
                if (!string.IsNullOrWhiteSpace(query))
                {
                    var term = query.Trim().ToLowerInvariant();
                    q = q.Where(e => e.Product!.Name.ToLower().Contains(term) || e.Product!.Sku.ToLower().Contains(term));
                }

                return await q.OrderBy(e => e.Product!.Sku).Take(15)
                    .Select(e => new { sku = e.Product!.Sku, name = e.Product.Name, type = e.Product.Type.ToString(), period = e.Product.BillingPeriod.ToString(), listPrice = e.UnitPrice })
                    .ToListAsync(ct);
            }, "search_products", "List catalog products with SKU, billing period and list price."), "catalog lookup"),

        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Deal id from find_deals or the current deal")] Guid dealId,
                [Description("Quote lines")] ProposedLine[] lines,
                CancellationToken ct) => await ProposeAsync(dealId, lines, recorder, ct),
            "propose_quote", "Price a draft quote for a deal (not saved). Returns totals and whether approval is needed."), "quote proposal",
            args => (null, args.TryGetValue("dealId", out var d) && Guid.TryParse(d?.ToString(), out var g) ? g : null)),

        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Deal id")] Guid dealId, CancellationToken ct) =>
            {
                var deal = await db.Deals.AsNoTracking().Include(d => d.Company).SingleOrDefaultAsync(d => d.Id == dealId, ct) ?? throw new NotFoundException("Deal", dealId);
                var activities = await db.Activities.AsNoTracking().Where(a => a.DealId == dealId && a.Kind != ActivityKind.AiAction)
                    .OrderByDescending(a => a.OccurredAt).Take(15)
                    .Select(a => new { date = a.OccurredAt, kind = a.Kind.ToString(), a.Subject, body = a.Body != null && a.Body.Length > 200 ? a.Body.Substring(0, 200) : a.Body, done = a.CompletedAt != null })
                    .ToListAsync(ct);
                var quotes = await db.Quotes.AsNoTracking().Where(q => q.DealId == dealId).OrderByDescending(q => q.CreatedAt).Take(5)
                    .Select(q => new { number = "Q-" + q.Number, q.Version, status = q.Status.ToString(), q.Total }).ToListAsync(ct);
                return new { deal = deal.Name, company = deal.Company!.Name, stage = deal.Stage.ToString(), deal.Amount, closeDate = deal.CloseDate, quotes, activities };
            }, "summarize_deal", "Get a deal's facts, quotes and recent timeline to summarise it."), "deal history",
            args => (null, args.TryGetValue("dealId", out var d) && Guid.TryParse(d?.ToString(), out var g) ? g : null)),

        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Deal id; the latest quote on the deal is used")] Guid dealId, CancellationToken ct) =>
            {
                var quote = await LatestQuoteAsync(dealId, ct);
                return new
                {
                    quoteId = quote.Id, number = quote.DisplayNumber, quote.Version, status = quote.Status.ToString(), quote.Title, quote.Total, quote.Currency,
                    validUntil = quote.ValidUntil, contact = quote.Contact is null ? null : $"{quote.Contact.FirstName} {quote.Contact.LastName}",
                    company = quote.Company!.Name, lines = quote.Lines.OrderBy(l => l.SortOrder).Select(l => new { l.Name, l.Quantity, l.DiscountPercent }),
                };
            }, "get_latest_quote", "Get the latest quote on a deal (for writing its cover email)."), "quote lookup",
            args => (null, args.TryGetValue("dealId", out var d) && Guid.TryParse(d?.ToString(), out var g) ? g : null)),

        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Quote id from get_latest_quote")] Guid quoteId,
                [Description("Email subject")] string subject,
                [Description("Email body, plain text, signed by the rep")] string body, CancellationToken ct) =>
            {
                var quote = await db.Quotes.AsNoTracking().Include(q => q.Contact).SingleOrDefaultAsync(q => q.Id == quoteId, ct) ?? throw new NotFoundException("Quote", quoteId);
                var draft = new EmailDraft(quote.Id, quote.DisplayNumber, quote.Contact?.Email ?? "(no contact email)", Trim(subject, 200), Trim(body, 4000));
                recorder.Attach("emailDraft", draft);
                return new { proposed = true, to = draft.To, note = "Shown to the user for review; nothing was sent." };
            }, "propose_cover_email", "Show a drafted quote cover email to the user for review (does not send)."), "email draft"),
    ];

    private async Task<object> ProposeAsync(Guid dealId, ProposedLine[] lines, AgentToolRecorder recorder, CancellationToken ct)
    {
        if (lines.Length == 0) throw new ArgumentException("Add at least one line.");
        if (lines.Length > 20) throw new ArgumentException("At most 20 lines.");
        var deal = await db.Deals.AsNoTracking().Include(d => d.Company).SingleOrDefaultAsync(d => d.Id == dealId, ct) ?? throw new NotFoundException("Deal", dealId);
        if (deal.Stage.IsClosed()) throw new BusinessRuleException("deal_closed", $"“{deal.Name}” is closed; quotes need an open deal.");

        var bookId = await DefaultPriceBookAsync(ct);
        var skus = lines.Select(l => l.Sku.Trim().ToUpperInvariant()).ToList();
        var products = await db.Products.AsNoTracking().Where(p => skus.Contains(p.Sku)).ToDictionaryAsync(p => p.Sku, ct);
        var unknown = skus.Where(s => !products.ContainsKey(s)).ToList();
        if (unknown.Count > 0) throw new ArgumentException($"Unknown SKU(s): {string.Join(", ", unknown)}. Use search_products.");

        var inputs = lines.Select(l => new QuoteLineInput(products[l.Sku.Trim().ToUpperInvariant()].Id, Math.Clamp(l.Quantity, 1, 100_000), Math.Clamp(l.DiscountPercent, 0, 100), null)).ToList();
        var (book, priced) = await pricer.PriceAsync(bookId, inputs, ct);
        var draft = new Quote { Title = deal.Name, Currency = book.Currency };
        draft.ReplaceLines(priced);
        var guardrails = draft.EvaluateGuardrails(await db.DiscountRules.AsNoTracking().ToListAsync(ct));

        var proposal = new QuoteProposal(
            deal.Id, deal.Name, deal.Company!.Name, book.Id, deal.Name, book.Currency,
            draft.Lines.Select(l => new QuoteProposalLine(l.ProductId, l.Sku, l.Name,
                l.ProductType == ProductType.OneTime ? "one-time" : AgentLabels.Cadence(l.BillingPeriod),
                l.Quantity, l.DiscountPercent, l.ListUnitPrice, l.NetAmount, l.AnnualizedNetAmount)).ToList(),
            draft.Total, draft.RecurringAnnualTotal, draft.OneTimeTotal, draft.MaxDiscountPercent,
            guardrails.NeedsApproval, guardrails.RequiredApprovals.SelectMany(a => a.Reasons.Select(r => $"{a.ApproverRole}: {r}")).ToList(),
            guardrails.IsBlocked, guardrails.Violations.Select(v => v.Message).ToList());
        recorder.Attach("quoteProposal", proposal);

        return new
        {
            proposal.CompanyName, deal = proposal.DealName, proposal.Currency, total = proposal.Total, firstYearRecurring = proposal.RecurringAnnualTotal, oneTime = proposal.OneTimeTotal,
            lines = proposal.Lines.Select(l => new { l.Sku, l.Name, l.Quantity, l.DiscountPercent, l.NetAmount, l.Cadence }),
            needsApproval = proposal.NeedsApproval, approvals = proposal.ApprovalReasons, blocked = proposal.Blocked, blockReasons = proposal.BlockReasons,
            note = "Shown to the user as a draft; nothing is saved until they click Create draft quote.",
        };
    }

    private async Task<Guid> DefaultPriceBookAsync(CancellationToken ct) =>
        await db.PriceBooks.AsNoTracking().Where(p => p.IsDefault && p.IsActive).Select(p => (Guid?)p.Id).FirstOrDefaultAsync(ct)
        ?? throw new BusinessRuleException("no_price_book", "There is no default price book.");

    private async Task<Quote> LatestQuoteAsync(Guid dealId, CancellationToken ct) =>
        await db.Quotes.AsNoTracking().Include(q => q.Lines).Include(q => q.Contact).Include(q => q.Company)
            .Where(q => q.DealId == dealId && q.Status != QuoteStatus.Superseded)
            .OrderByDescending(q => q.CreatedAt).FirstOrDefaultAsync(ct)
        ?? throw new BusinessRuleException("no_quote", "This deal has no quote yet. Propose one first.");

    private static string Trim(string value, int max) => value.Length <= max ? value.Trim() : value[..max].Trim();

    /// <summary>Used by the confirm button: creates the draft through the normal quote commands (validation, ownership, audit).</summary>
    public async Task<QuoteDetailDto> CreateDraftAsync(CreateDraftFromProposalRequest request, CancellationToken ct)
    {
        var quote = await sender.SendAsync(new CreateQuoteCommand(new CreateQuoteRequest(request.DealId, request.PriceBookId, null, request.Title)), ct);
        return await sender.SendAsync(new UpdateQuoteCommand(quote.Summary.Id, new UpdateQuoteRequest(
            quote.Summary.Title, quote.ContactId, quote.Summary.ValidUntil, request.PriceBookId, quote.TemplateId, quote.Terms,
            "Drafted with Quote Copilot (AI suggestion, reviewed by a person).",
            request.Lines.Select(l => new QuoteLineInput(l.ProductId, l.Quantity, l.DiscountPercent, null)).ToList())), ct);
    }
}

public sealed record CreateDraftFromProposalRequest(Guid DealId, Guid PriceBookId, string? Title, IReadOnlyList<CreateDraftLine> Lines);

public sealed record CreateDraftLine(Guid ProductId, int Quantity, decimal DiscountPercent);

public sealed record ReportChartSeries(string Key, string Label);

public sealed record ReportChartSpec(string Type, string XKey, IReadOnlyList<ReportChartSeries> Series, bool Horizontal);

public sealed record ReportAnswer(ReportTable Table, ReportChartSpec? Chart, ReportFilter Filter);

/// <summary>
/// Agent 6 — Data Q&amp;A. The model only picks one of the fixed, parameterised report functions; it never writes SQL.
/// The answer is a table plus a chart spec the UI renders.
/// </summary>
public sealed class DataQaAgent(ReportEngine reports, TimeProvider clock) : IAgent
{
    public AgentKind Kind => AgentKind.DataQa;
    public IReadOnlyList<string> AllowedRoles { get; } = [Roles.Admin, Roles.SalesRep, Roles.Finance];

    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public Task<string> BuildSystemPromptAsync(AgentContext context, CancellationToken ct) => Task.FromResult($"""
        You are Data Q&A in OpenRevenue. Today is {Today:yyyy-MM-dd}. Answer revenue questions by calling run_report exactly once
        with the best matching report, then explain the result in at most 80 words (lead with the key number or trend).
        Reports: Summary (headline KPIs), Trend (monthly quoted/billed/collected/MRR; set metric to mrr, quoted, billed or collected),
        ArAging, Pipeline, WinRate (by rep), TopCustomers, Products (revenue by product; metric billed or collected).
        Dates: from/to are yyyy-MM-dd. "Last 6 months" = from the first day of the month 5 months ago to today; "Q3" = Jul 1–Sep 30
        of this year (or last year if not finished); default = last 12 months. Revenue excludes tax. Never invent numbers.
        """);

    public IReadOnlyList<AIFunction> BuildTools(AgentContext context, AgentToolRecorder recorder) =>
    [
        recorder.Wrap(AIFunctionFactory.Create(
            async ([Description("Report: Summary, Trend, ArAging, Pipeline, WinRate, TopCustomers or Products")] string report,
                [Description("Start date yyyy-MM-dd (optional)")] string? from = null,
                [Description("End date yyyy-MM-dd (optional)")] string? to = null,
                [Description("Rep's name to filter by (optional)")] string? rep = null,
                [Description("Product name or SKU to filter by (optional)")] string? product = null,
                [Description("For Trend/Products: mrr, quoted, billed or collected")] string? metric = null,
                CancellationToken ct = default) => await RunAsync(
                    Enum.TryParse<ReportKind>(report?.Replace(" ", ""), ignoreCase: true, out var kind) && Enum.IsDefined(kind) ? kind
                        : throw new ArgumentException($"Unknown report “{report}”. Use one of: {string.Join(", ", Enum.GetNames<ReportKind>())}."),
                    from, to, rep, product, metric, recorder, ct),
            "run_report", "Run one revenue report and return its table."), "report"),
    ];

    private async Task<object> RunAsync(ReportKind kind, string? from, string? to, string? rep, string? product, string? metric, AgentToolRecorder recorder, CancellationToken ct)
    {
        var filter = ReportFilter.Resolve(ParseDate(from), ParseDate(to), null, null, Today);
        if (filter.To < filter.From) filter = filter with { From = filter.To, To = filter.From };
        if (filter.To.DayNumber - filter.From.DayNumber > ReportFilter.MaxDays) filter = filter with { From = filter.To.AddDays(-ReportFilter.MaxDays) };

        // Resolve names to ids from the same option lists the dashboard offers.
        var options = await reports.LoadAsync(filter, ct);
        if (!string.IsNullOrWhiteSpace(rep))
        {
            var match = options.Reps.FirstOrDefault(r => r.Name.Contains(rep.Trim(), StringComparison.OrdinalIgnoreCase))
                        ?? throw new ArgumentException($"No rep named “{rep}”. Reps: {string.Join(", ", options.Reps.Select(r => r.Name))}.");
            filter = filter with { OwnerId = match.Id };
        }

        if (!string.IsNullOrWhiteSpace(product))
        {
            var term = product.Trim();
            var match = options.ProductNames.FirstOrDefault(p => p.Value.Contains(term, StringComparison.OrdinalIgnoreCase));
            if (match.Key == Guid.Empty) throw new ArgumentException($"No product matching “{product}”.");
            filter = filter with { ProductId = match.Key };
        }

        var data = filter.OwnerId is null && filter.ProductId is null ? options : await reports.LoadAsync(filter, ct);
        var table = ReportTables.Build(kind, data);
        var chart = ChartFor(kind, metric?.Trim().ToLowerInvariant());
        recorder.Attach("report", new ReportAnswer(table, chart, filter));

        return new
        {
            table.Title, table.Currency, from = filter.From, to = filter.To,
            columns = table.Columns.Select(c => c.Label),
            rows = table.Rows.Take(24),
            note = "The user sees this table and a chart.",
        };
    }

    private static ReportChartSpec? ChartFor(ReportKind kind, string? metric) => kind switch
    {
        ReportKind.Trend when metric is "mrr" => new("line", "month", [new("mrr", "MRR")], false),
        ReportKind.Trend when metric is "quoted" or "billed" or "collected" => new("bar", "month", [new(metric, char.ToUpperInvariant(metric[0]) + metric[1..])], false),
        ReportKind.Trend => new("bar", "month", [new("quoted", "Quoted"), new("billed", "Billed"), new("collected", "Collected")], false),
        ReportKind.ArAging => new("bar", "bucket", [new("amount", "Amount")], false),
        ReportKind.Pipeline => new("bar", "stage", [new("amount", "Amount")], true),
        ReportKind.WinRate => new("bar", "rep", [new("winRate", "Win rate %")], true),
        ReportKind.TopCustomers => new("bar", "customer", [new("billed", "Billed")], true),
        ReportKind.Products => new("bar", "product", [metric == "collected" ? new("collected", "Collected") : new("billed", "Billed")], true),
        _ => null,
    };

    private static DateOnly? ParseDate(string? value) => DateOnly.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var d) ? d : null;
}
