using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;

namespace OpenRevenue.Application.Features.Reporting;

/// <summary>Pure revenue calculations (no I/O), shared by the report engine and unit tests.</summary>
public static class ReportMath
{
    public sealed record SubscriptionSnapshot(
        Guid Id,
        Guid CompanyId,
        Guid? OwnerId,
        BillingCycle Cycle,
        DateOnly StartDate,
        DateOnly? CanceledOn,
        IReadOnlyList<ItemSnapshot> Items,
        IReadOnlyList<QuantityChangeSnapshot> Changes);

    public sealed record ItemSnapshot(string Name, Guid? ProductId, int Quantity, decimal UnitPrice, bool IsRecurring);

    public sealed record QuantityChangeSnapshot(string ItemName, int OldQuantity, int NewQuantity, DateOnly EffectiveDate);

    public static bool IsActiveOn(SubscriptionSnapshot s, DateOnly date) =>
        s.StartDate <= date && (s.CanceledOn is not { } canceled || canceled > date);

    /// <summary>
    /// MRR of a subscription on <paramref name="date"/>: recurring items at the quantities in effect that day
    /// (later quantity changes are undone), normalised to one month.
    /// </summary>
    public static decimal MrrOn(SubscriptionSnapshot s, DateOnly date, Guid? productId = null)
    {
        if (!IsActiveOn(s, date))
        {
            return 0;
        }

        var total = 0m;
        foreach (var item in s.Items.Where(i => i.IsRecurring && (productId is null || i.ProductId == productId)))
        {
            var quantity = item.Quantity;
            foreach (var change in s.Changes.Where(c => c.ItemName == item.Name && c.EffectiveDate > date).OrderByDescending(c => c.EffectiveDate))
            {
                quantity = change.OldQuantity;
            }

            total += quantity * item.UnitPrice / (int)s.Cycle;
        }

        return PricingEngine.Round(total);
    }

    /// <summary>Spec buckets by days past due; invoices not yet due count as 0 days.</summary>
    public static readonly string[] AgingLabels = ["0–30 days", "31–60 days", "61–90 days", "90+ days"];

    public static int AgingBucket(int daysPastDue) => daysPastDue switch
    {
        <= 30 => 0,
        <= 60 => 1,
        <= 90 => 2,
        _ => 3,
    };

    /// <summary>Days sales outstanding: receivables ÷ credit sales over the window × days in the window.</summary>
    public static decimal Dso(decimal receivables, decimal salesInWindow, int windowDays) =>
        salesInWindow <= 0 ? 0 : decimal.Round(receivables / salesInWindow * windowDays, 1);

    public static decimal Percent(decimal part, decimal whole) => whole == 0 ? 0 : decimal.Round(part / whole * 100, 1);

    /// <summary>Share of an invoice amount that is revenue (excludes tax, for both inclusive and exclusive rules).</summary>
    public static decimal NetShare(decimal total, decimal taxTotal) => total == 0 ? 0 : (total - taxTotal) / total;

    /// <summary>First day of each month from <paramref name="from"/>'s month to <paramref name="to"/>'s month.</summary>
    public static IEnumerable<DateOnly> Months(DateOnly from, DateOnly to)
    {
        for (var month = new DateOnly(from.Year, from.Month, 1); month <= to; month = month.AddMonths(1))
        {
            yield return month;
        }
    }
}
