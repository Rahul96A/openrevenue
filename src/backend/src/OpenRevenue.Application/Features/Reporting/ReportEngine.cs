using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;
using static OpenRevenue.Application.Features.Reporting.ReportMath;

namespace OpenRevenue.Application.Features.Reporting;

/// <summary>
/// Loads the narrow projections a report needs for one filter (tenant-scoped by the query filters), then computes
/// every report in memory. Volumes are those of a single SMB workspace (hundreds to low thousands of invoices).
/// Only documents in the workspace currency are included; nothing is converted.
/// </summary>
public sealed class ReportEngine(IAppDbContext db, IUserDirectory users, TimeProvider clock)
{
    public async Task<ReportDataset> LoadAsync(ReportFilter filter, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var currency = await db.Tenants.Select(t => t.DefaultCurrency).FirstOrDefaultAsync(ct) ?? Currencies.Usd;
        var fromTs = new DateTimeOffset(filter.From.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toTs = new DateTimeOffset(filter.To.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);

        var companies = await db.Companies.AsNoTracking().Select(c => new { c.Id, c.Name, c.OwnerId }).ToDictionaryAsync(c => c.Id, ct);
        var companyNames = companies.ToDictionary(c => c.Key, c => c.Value.Name);
        var companyOwners = companies.ToDictionary(c => c.Key, c => c.Value.OwnerId);

        var subscriptionRows = await db.Subscriptions.AsNoTracking()
            .Where(s => s.Currency == currency)
            .Select(s => new
            {
                s.Id, s.CompanyId, s.OwnerId, s.BillingCycle, s.StartDate, s.CanceledAt,
                Items = s.Items.Select(i => new ItemSnapshot(i.Name, i.ProductId, i.Quantity, i.UnitPrice, i.IsRecurring)).ToList(),
            })
            .ToListAsync(ct);
        var changes = (await db.SubscriptionChanges.AsNoTracking()
                .Where(c => c.Kind == SubscriptionChangeKind.QuantityChange && c.ItemName != null && c.OldQuantity != null && c.NewQuantity != null)
                .Select(c => new { c.SubscriptionId, c.ItemName, c.OldQuantity, c.NewQuantity, c.EffectiveDate })
                .ToListAsync(ct))
            .ToLookup(c => c.SubscriptionId, c => new QuantityChangeSnapshot(c.ItemName!, c.OldQuantity!.Value, c.NewQuantity!.Value, c.EffectiveDate));
        var subscriptions = subscriptionRows.Select(s => new SubscriptionSnapshot(
            s.Id, s.CompanyId, s.OwnerId ?? companyOwners.GetValueOrDefault(s.CompanyId), s.BillingCycle, s.StartDate,
            s.CanceledAt is { } canceled ? DateOnly.FromDateTime(canceled.UtcDateTime) : null, s.Items, changes[s.Id].ToList())).ToList();
        var subscriptionOwners = subscriptions.ToDictionary(s => s.Id, s => s.OwnerId);

        Guid? OwnerOf(Guid companyId, Guid? subscriptionId) =>
            subscriptionId is { } sid && subscriptionOwners.TryGetValue(sid, out var owner) && owner is not null ? owner : companyOwners.GetValueOrDefault(companyId);

        var billable = db.Invoices.AsNoTracking().Where(i => i.Currency == currency && i.Status != InvoiceStatus.Void && i.Status != InvoiceStatus.Draft);

        var invoiceRows = await billable
            .Where(i => i.IssueDate >= filter.From && i.IssueDate <= filter.To)
            .Select(i => new { i.Id, i.CompanyId, i.SubscriptionId, i.IssueDate, i.Total, i.TaxTotal, Lines = i.Lines.Select(l => new LineRow(l.ProductId, l.Amount)).ToList() })
            .ToListAsync(ct);
        var invoices = invoiceRows.Select(i => new InvoiceRow(i.Id, i.CompanyId, OwnerOf(i.CompanyId, i.SubscriptionId), i.IssueDate, i.Total, i.TaxTotal, i.Lines)).ToList();

        var paymentRows = await db.Payments.AsNoTracking()
            .Where(p => p.Currency == currency && p.ReceivedAt >= fromTs && p.ReceivedAt < toTs)
            .Select(p => new
            {
                p.Amount, p.ReceivedAt, p.Invoice!.CompanyId, p.Invoice.SubscriptionId, p.Invoice.Total, p.Invoice.TaxTotal,
                Lines = p.Invoice.Lines.Select(l => new LineRow(l.ProductId, l.Amount)).ToList(),
            })
            .ToListAsync(ct);
        var payments = paymentRows.Select(p => new PaymentRow(
            DateOnly.FromDateTime(p.ReceivedAt.UtcDateTime), p.Amount, p.CompanyId, OwnerOf(p.CompanyId, p.SubscriptionId), p.Total, p.TaxTotal, p.Lines)).ToList();

        var openRows = await billable
            .Where(i => i.AmountDue > 0 && (i.Status == InvoiceStatus.Open || i.Status == InvoiceStatus.PartiallyPaid || i.Status == InvoiceStatus.Overdue))
            .Select(i => new { i.CompanyId, i.SubscriptionId, i.DueDate, i.AmountDue })
            .ToListAsync(ct);
        var open = openRows.Select(i => new OpenInvoiceRow(i.CompanyId, OwnerOf(i.CompanyId, i.SubscriptionId), i.DueDate, i.AmountDue)).ToList();

        var dsoFrom = today.AddDays(-ReportDataset.DsoWindowDays + 1);
        var recentBilledRows = await billable.Where(i => i.IssueDate >= dsoFrom && i.IssueDate <= today)
            .Select(i => new { i.CompanyId, i.SubscriptionId, i.Total }).ToListAsync(ct);
        var recentBilled = recentBilledRows.Select(i => (Owner: OwnerOf(i.CompanyId, i.SubscriptionId), i.Total)).ToList();

        var quotes = await db.Quotes.AsNoTracking()
            .Where(q => q.Currency == currency && q.SentAt >= fromTs && q.SentAt < toTs && q.Status != QuoteStatus.Superseded)
            .Select(q => new QuoteRow(q.OwnerId, DateOnly.FromDateTime(q.SentAt!.Value.UtcDateTime), q.Total,
                q.Lines.Select(l => new LineRow(l.ProductId, l.AnnualizedNetAmount)).ToList()))
            .ToListAsync(ct);

        var deals = await db.Deals.AsNoTracking()
            .Where(d => d.Currency == currency && ((d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost) || (d.ClosedAt >= fromTs && d.ClosedAt < toTs)))
            .Select(d => new DealRow(d.OwnerId, d.Stage, d.Amount, d.Probability))
            .ToListAsync(ct);

        var productNames = await db.Products.AsNoTracking().Select(p => new { p.Id, p.Name }).ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var staff = (await users.ListStaffAsync(ct)).Where(u => u.Roles.Contains(Roles.SalesRep) || u.Roles.Contains(Roles.Admin)).ToList();
        var ownerIds = deals.Select(d => d.OwnerId).Concat(subscriptions.Select(s => s.OwnerId)).Concat(staff.Select(s => (Guid?)s.Id));
        var ownerNames = (await users.GetManyAsync(ownerIds, ct)).ToDictionary(u => u.Key, u => u.Value.DisplayName);

        return new ReportDataset(filter, currency, today, now, subscriptions, invoices, payments, open, recentBilled, quotes, deals,
            companyNames, productNames, ownerNames,
            staff.OrderBy(s => s.DisplayName).Select(s => new ReportOptionDto(s.Id, s.DisplayName)).ToList());
    }
}

public sealed record LineRow(Guid? ProductId, decimal Amount);
public sealed record InvoiceRow(Guid Id, Guid CompanyId, Guid? OwnerId, DateOnly IssueDate, decimal Total, decimal TaxTotal, IReadOnlyList<LineRow> Lines);
public sealed record PaymentRow(DateOnly ReceivedOn, decimal Amount, Guid CompanyId, Guid? OwnerId, decimal InvoiceTotal, decimal InvoiceTax, IReadOnlyList<LineRow> InvoiceLines);
public sealed record OpenInvoiceRow(Guid CompanyId, Guid? OwnerId, DateOnly DueDate, decimal AmountDue);
public sealed record QuoteRow(Guid? OwnerId, DateOnly SentOn, decimal Total, IReadOnlyList<LineRow> Lines);
public sealed record DealRow(Guid? OwnerId, DealStage Stage, decimal Amount, int Probability);

/// <summary>The loaded data for one filter, with every report as a pure computation over it.</summary>
public sealed record ReportDataset(
    ReportFilter Filter,
    string Currency,
    DateOnly Today,
    DateTimeOffset GeneratedAt,
    IReadOnlyList<SubscriptionSnapshot> Subscriptions,
    IReadOnlyList<InvoiceRow> Invoices,
    IReadOnlyList<PaymentRow> Payments,
    IReadOnlyList<OpenInvoiceRow> OpenInvoices,
    IReadOnlyList<(Guid? Owner, decimal Total)> RecentBilled,
    IReadOnlyList<QuoteRow> Quotes,
    IReadOnlyList<DealRow> Deals,
    IReadOnlyDictionary<Guid, string> CompanyNames,
    IReadOnlyDictionary<Guid, string> ProductNames,
    IReadOnlyDictionary<Guid, string> OwnerNames,
    IReadOnlyList<ReportOptionDto> Reps)
{
    public const int DsoWindowDays = 90;

    private Guid? Owner => Filter.OwnerId;
    private Guid? Product => Filter.ProductId;
    private bool OwnerMatches(Guid? owner) => Owner is null || owner == Owner;

    /// <summary>MRR is reported as of the end of the range, or today when the range runs into the future.</summary>
    public DateOnly MrrDate => Filter.To < Today ? Filter.To : Today;

    private IEnumerable<SubscriptionSnapshot> OwnedSubscriptions => Subscriptions.Where(s => OwnerMatches(s.OwnerId));

    // ---- building blocks (all exclude tax) -------------------------------------------------------------------

    private decimal QuotedIn(DateOnly from, DateOnly to) => Quotes
        .Where(q => q.SentOn >= from && q.SentOn <= to && OwnerMatches(q.OwnerId))
        .Sum(q => Product is null ? q.Total : q.Lines.Where(l => l.ProductId == Product).Sum(l => l.Amount));

    private static decimal NetLines(decimal total, decimal tax, IEnumerable<LineRow> lines, Guid? product)
    {
        var all = lines.ToList();
        var subtotal = all.Sum(l => l.Amount);
        var net = total - tax;
        if (product is null) return net;
        return subtotal == 0 ? 0 : net * all.Where(l => l.ProductId == product).Sum(l => l.Amount) / subtotal;
    }

    private decimal BilledIn(DateOnly from, DateOnly to, Func<InvoiceRow, bool>? where = null) => PricingEngine.Round(Invoices
        .Where(i => i.IssueDate >= from && i.IssueDate <= to && OwnerMatches(i.OwnerId) && (where?.Invoke(i) ?? true))
        .Sum(i => NetLines(i.Total, i.TaxTotal, i.Lines, Product)));

    private static decimal CollectedNet(PaymentRow p, Guid? product) =>
        p.InvoiceTotal == 0 ? 0 : p.Amount / p.InvoiceTotal * NetLines(p.InvoiceTotal, p.InvoiceTax, p.InvoiceLines, product);

    private decimal CollectedIn(DateOnly from, DateOnly to, Func<PaymentRow, bool>? where = null) => PricingEngine.Round(Payments
        .Where(p => p.ReceivedOn >= from && p.ReceivedOn <= to && OwnerMatches(p.OwnerId) && (where?.Invoke(p) ?? true))
        .Sum(p => CollectedNet(p, Product)));

    private decimal MrrAt(DateOnly date) => OwnedSubscriptions.Sum(s => MrrOn(s, date, Product));

    private (decimal Mrr, int Count) NewIn(DateOnly from, DateOnly to)
    {
        var started = OwnedSubscriptions.Where(s => s.StartDate >= from && s.StartDate <= to).ToList();
        return (started.Sum(s => MrrOn(s, s.StartDate, Product)), started.Count);
    }

    private (decimal Mrr, int Count) ChurnedIn(DateOnly from, DateOnly to)
    {
        var churned = OwnedSubscriptions.Where(s => s.CanceledOn is { } c && c >= from && c <= to).ToList();
        return (churned.Sum(s => MrrOn(s, s.CanceledOn!.Value.AddDays(-1), Product)), churned.Count);
    }

    // ---- reports ----------------------------------------------------------------------------------------------

    public RevenueSummaryDto Summary()
    {
        var mrr = MrrAt(MrrDate);
        var mrrAtStart = MrrAt(Filter.From.AddDays(-1));
        var (newMrr, _) = NewIn(Filter.From, Filter.To);
        var (churnedMrr, churnedCount) = ChurnedIn(Filter.From, Filter.To);
        var open = OpenInvoices.Where(i => OwnerMatches(i.OwnerId)).ToList();
        var receivables = open.Sum(i => i.AmountDue);
        var closed = Deals.Where(d => d.Stage.IsClosed() && OwnerMatches(d.OwnerId)).ToList();
        var won = closed.Count(d => d.Stage == DealStage.ClosedWon);
        var openDeals = Deals.Where(d => !d.Stage.IsClosed() && OwnerMatches(d.OwnerId)).ToList();

        return new RevenueSummaryDto(
            Currency,
            PricingEngine.Round(QuotedIn(Filter.From, Filter.To)),
            BilledIn(Filter.From, Filter.To),
            CollectedIn(Filter.From, Filter.To),
            mrr,
            mrr * 12,
            mrrAtStart,
            newMrr,
            churnedMrr,
            Percent(churnedMrr, mrrAtStart),
            OwnedSubscriptions.Count(s => IsActiveOn(s, MrrDate) && MrrOn(s, MrrDate, Product) > 0),
            churnedCount,
            receivables,
            open.Where(i => i.DueDate < Today).Sum(i => i.AmountDue),
            Dso(receivables, RecentBilled.Where(b => OwnerMatches(b.Owner)).Sum(b => b.Total), DsoWindowDays),
            won,
            closed.Count - won,
            Percent(won, closed.Count),
            openDeals.Sum(d => d.Amount),
            PricingEngine.Round(openDeals.Sum(d => d.Amount * d.Probability / 100m)));
    }

    public IReadOnlyList<RevenueTrendPointDto> Trend() => Months(Filter.From, Filter.To).Select(month =>
    {
        var start = month < Filter.From ? Filter.From : month;
        var monthEnd = month.AddMonths(1).AddDays(-1);
        var end = monthEnd > Filter.To ? Filter.To : monthEnd;
        var mrrDate = end > Today ? Today : end;
        return new RevenueTrendPointDto(
            month.ToString("yyyy-MM"),
            PricingEngine.Round(QuotedIn(start, end)),
            BilledIn(start, end),
            CollectedIn(start, end),
            start > Today ? 0 : MrrAt(mrrDate),
            NewIn(start, end).Mrr,
            ChurnedIn(start, end).Mrr);
    }).ToList();

    public IReadOnlyList<AgingBucketReportDto> Aging()
    {
        var buckets = AgingLabels.Select(l => (Label: l, Amount: 0m, Count: 0)).ToArray();
        foreach (var invoice in OpenInvoices.Where(i => OwnerMatches(i.OwnerId)))
        {
            var b = AgingBucket(Math.Max(0, Today.DayNumber - invoice.DueDate.DayNumber));
            buckets[b] = (buckets[b].Label, buckets[b].Amount + invoice.AmountDue, buckets[b].Count + 1);
        }

        return buckets.Select(b => new AgingBucketReportDto(b.Label, b.Amount, b.Count)).ToList();
    }

    public IReadOnlyList<PipelineStageDto> Pipeline() => Enum.GetValues<DealStage>()
        .Where(s => !s.IsClosed())
        .Select(stage =>
        {
            var deals = Deals.Where(d => d.Stage == stage && OwnerMatches(d.OwnerId)).ToList();
            return new PipelineStageDto(stage, deals.Count, deals.Sum(d => d.Amount), PricingEngine.Round(deals.Sum(d => d.Amount * d.Probability / 100m)));
        })
        .ToList();

    public IReadOnlyList<RepWinRateDto> WinRates() => Deals
        .Where(d => d.Stage.IsClosed() && OwnerMatches(d.OwnerId))
        .GroupBy(d => d.OwnerId)
        .Select(g =>
        {
            var won = g.Count(d => d.Stage == DealStage.ClosedWon);
            return new RepWinRateDto(g.Key, g.Key is { } id && OwnerNames.TryGetValue(id, out var name) ? name : "Unassigned",
                won, g.Count() - won, Percent(won, g.Count()), g.Where(d => d.Stage == DealStage.ClosedWon).Sum(d => d.Amount));
        })
        .OrderByDescending(r => r.WonAmount)
        .ToList();

    public IReadOnlyList<TopCustomerDto> TopCustomers(int limit = 10)
    {
        var companyIds = Invoices.Select(i => i.CompanyId).Concat(Payments.Select(p => p.CompanyId)).Distinct();
        return companyIds
            .Select(id => new TopCustomerDto(
                id,
                CompanyNames.GetValueOrDefault(id, "Unknown company"),
                BilledIn(Filter.From, Filter.To, i => i.CompanyId == id),
                CollectedIn(Filter.From, Filter.To, p => p.CompanyId == id),
                OpenInvoices.Where(i => i.CompanyId == id && OwnerMatches(i.OwnerId)).Sum(i => i.AmountDue),
                OwnedSubscriptions.Where(s => s.CompanyId == id).Sum(s => MrrOn(s, MrrDate, Product))))
            .Where(c => c.Billed > 0 || c.Collected > 0)
            .OrderByDescending(c => c.Billed).ThenByDescending(c => c.Collected)
            .Take(Math.Clamp(limit, 1, 100))
            .ToList();
    }

    public IReadOnlyList<ProductRevenueDto> Products()
    {
        var invoices = Invoices.Where(i => i.IssueDate >= Filter.From && i.IssueDate <= Filter.To && OwnerMatches(i.OwnerId)).ToList();
        var payments = Payments.Where(p => OwnerMatches(p.OwnerId)).ToList();
        var productIds = invoices.SelectMany(i => i.Lines).Select(l => l.ProductId)
            .Concat(OwnedSubscriptions.SelectMany(s => s.Items).Where(i => i.IsRecurring).Select(i => i.ProductId))
            .Distinct()
            .Where(id => Product is null || id == Product);

        return productIds
            .Select(id => new ProductRevenueDto(
                id,
                id is { } pid ? ProductNames.GetValueOrDefault(pid, "Unknown product") : "Other (not in catalog)",
                PricingEngine.Round(invoices.Sum(i => LineShare(i.Total, i.TaxTotal, i.Lines, id))),
                PricingEngine.Round(payments.Sum(p => p.InvoiceTotal == 0 ? 0 : p.Amount / p.InvoiceTotal * LineShare(p.InvoiceTotal, p.InvoiceTax, p.InvoiceLines, id))),
                OwnedSubscriptions.Sum(s => MrrOnProduct(s, id))))
            .Where(p => p.Billed != 0 || p.Collected != 0 || p.Mrr != 0)
            .OrderByDescending(p => p.Billed)
            .ToList();

        static decimal LineShare(decimal total, decimal tax, IReadOnlyList<LineRow> lines, Guid? product)
        {
            var subtotal = lines.Sum(l => l.Amount);
            return subtotal == 0 ? 0 : (total - tax) * lines.Where(l => l.ProductId == product).Sum(l => l.Amount) / subtotal;
        }
    }

    /// <summary>MRR for one product, where null means items without a catalog product.</summary>
    private decimal MrrOnProduct(SubscriptionSnapshot s, Guid? productId) =>
        productId is null
            ? MrrOn(s with { Items = s.Items.Where(i => i.ProductId is null).ToList() }, MrrDate)
            : MrrOn(s, MrrDate, productId);
}
