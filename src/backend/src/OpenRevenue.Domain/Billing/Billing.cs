using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Domain.Billing;

/// <summary>How often a subscription is invoiced; the value is months per cycle.</summary>
public enum BillingCycle
{
    Monthly = 1,
    Quarterly = 3,
    Annual = 12,
}

public enum SubscriptionStatus
{
    Active = 0,

    /// <summary>Cancels at the end of the current paid period.</summary>
    Canceling = 1,
    Canceled = 2,
}

/// <summary>Pure billing calculations shared by the billing run, change previews, the seed and tests.</summary>
public static class BillingMath
{
    public static DateOnly PeriodEnd(DateOnly start, BillingCycle cycle) => start.AddMonths((int)cycle).AddDays(-1);

    /// <summary>Price per billing cycle for a price quoted per <paramref name="productPeriod"/>.</summary>
    public static decimal ToCycle(decimal amountPerProductPeriod, BillingPeriod productPeriod, BillingCycle cycle) =>
        amountPerProductPeriod * (int)cycle / (int)productPeriod;

    /// <summary>
    /// Share of a cycle amount for the days from <paramref name="effective"/> to the end of the period (inclusive).
    /// Positive deltas are charged now; negative deltas become a credit.
    /// </summary>
    public static decimal Prorate(decimal deltaPerCycle, DateOnly periodStart, DateOnly periodEnd, DateOnly effective)
    {
        var totalDays = periodEnd.DayNumber - periodStart.DayNumber + 1;
        var remaining = Math.Clamp(periodEnd.DayNumber - effective.DayNumber + 1, 0, totalDays);
        return totalDays <= 0 ? 0 : PricingEngine.Round(deltaPerCycle * remaining / totalDays);
    }

    public static int RemainingDays(DateOnly periodEnd, DateOnly effective) => Math.Max(0, periodEnd.DayNumber - effective.DayNumber + 1);
}

public sealed class Subscription : TenantEntity
{
    public int Number { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public Guid? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid? DealId { get; set; }
    public Guid? QuoteId { get; set; }
    public Guid? ContractId { get; set; }
    public Guid? OwnerId { get; set; }

    public SubscriptionStatus Status { get; set; } = SubscriptionStatus.Active;
    public BillingCycle BillingCycle { get; set; } = BillingCycle.Monthly;
    public string Currency { get; set; } = Currencies.Usd;
    public int PaymentTermsDays { get; set; } = 30;

    public DateOnly StartDate { get; set; }

    /// <summary>Last invoiced period (null until the first invoice).</summary>
    public DateOnly? CurrentPeriodStart { get; set; }
    public DateOnly? CurrentPeriodEnd { get; set; }

    /// <summary>Start of the next period to invoice (billing is in advance).</summary>
    public DateOnly NextBillingDate { get; set; }

    public bool CancelAtPeriodEnd { get; set; }
    public DateTimeOffset? CanceledAt { get; set; }
    public string? CancelReason { get; set; }

    public List<SubscriptionItem> Items { get; set; } = [];

    public string DisplayNumber => $"S-{Number}";

    public decimal RecurringAmountPerCycle => Items.Where(i => i.IsRecurring).Sum(i => i.Amount);

    /// <summary>Monthly recurring revenue (0 once canceled).</summary>
    public decimal Mrr => Status == SubscriptionStatus.Canceled ? 0 : PricingEngine.Round(RecurringAmountPerCycle / (int)BillingCycle);
}

public sealed class SubscriptionItem : TenantOwnedEntity
{
    public Guid SubscriptionId { get; set; }
    public Guid? ProductId { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public string Unit { get; set; } = "unit";
    public int Quantity { get; set; }

    /// <summary>Net price per unit per billing cycle (one-time items: per unit, billed once).</summary>
    public decimal UnitPrice { get; set; }

    public bool IsRecurring { get; set; } = true;

    /// <summary>When a one-time item was invoiced.</summary>
    public DateTimeOffset? BilledAt { get; set; }

    public decimal Amount => PricingEngine.Round(Quantity * UnitPrice);
}

public enum SubscriptionChangeKind
{
    Created = 0,
    QuantityChange = 1,
    CancelScheduled = 2,
    Reactivated = 3,
    Canceled = 4,
}

public sealed class SubscriptionChange : TenantEntity
{
    public Guid SubscriptionId { get; set; }
    public SubscriptionChangeKind Kind { get; set; }
    public required string Description { get; set; }
    public string? ItemName { get; set; }
    public int? OldQuantity { get; set; }
    public int? NewQuantity { get; set; }
    public DateOnly EffectiveDate { get; set; }

    /// <summary>Positive: charged on a proration invoice. Negative: issued as a credit note.</summary>
    public decimal ProrationAmount { get; set; }
    public Guid? InvoiceId { get; set; }
    public Guid? CreditNoteId { get; set; }
    public required string ActorName { get; set; }
}

public sealed class TaxRule : TenantEntity
{
    public required string Name { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country the rule applies to.</summary>
    public required string Country { get; set; }

    /// <summary>Optional region/state; region-specific rules win over country-wide ones.</summary>
    public string? Region { get; set; }

    public decimal RatePercent { get; set; }

    /// <summary>Inclusive: prices already contain tax. Exclusive: tax is added on top.</summary>
    public bool IsInclusive { get; set; }

    public bool IsActive { get; set; } = true;
}

public readonly record struct TaxResult(string? Name, decimal RatePercent, bool Inclusive, decimal Tax, decimal Total);

public static class TaxCalculator
{
    public static TaxRule? Resolve(IEnumerable<TaxRule> rules, string? country, string? region)
    {
        if (string.IsNullOrWhiteSpace(country))
        {
            return null;
        }

        var candidates = rules.Where(r => r.IsActive && string.Equals(r.Country, country, StringComparison.OrdinalIgnoreCase)).ToList();
        return candidates.FirstOrDefault(r => r.Region is not null && string.Equals(r.Region, region, StringComparison.OrdinalIgnoreCase))
               ?? candidates.FirstOrDefault(r => r.Region is null);
    }

    public static TaxResult Apply(decimal subtotal, TaxRule? rule)
    {
        if (rule is null || rule.RatePercent <= 0)
        {
            return new TaxResult(null, 0, false, 0, subtotal);
        }

        if (rule.IsInclusive)
        {
            var tax = PricingEngine.Round(subtotal - subtotal / (1 + rule.RatePercent / 100m));
            return new TaxResult(rule.Name, rule.RatePercent, true, tax, subtotal);
        }

        var exclusiveTax = PricingEngine.Round(subtotal * rule.RatePercent / 100m);
        return new TaxResult(rule.Name, rule.RatePercent, false, exclusiveTax, subtotal + exclusiveTax);
    }
}
