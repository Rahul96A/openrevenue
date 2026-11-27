using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Catalog;

public enum ProductType
{
    Recurring = 0,
    OneTime = 1,
}

/// <summary>Billing cadence of a recurring product; the value is the number of months per period.</summary>
public enum BillingPeriod
{
    Monthly = 1,
    Quarterly = 3,
    Annual = 12,
}

public static class BillingPeriods
{
    public static int PeriodsPerYear(this BillingPeriod period) => 12 / (int)period;

    public static string Per(this BillingPeriod period) => period switch
    {
        BillingPeriod.Monthly => "month",
        BillingPeriod.Quarterly => "quarter",
        _ => "year",
    };
}

public sealed class Product : TenantEntity
{
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public ProductType Type { get; set; }

    /// <summary>Required for recurring products, null for one-time products.</summary>
    public BillingPeriod? BillingPeriod { get; set; }

    /// <summary>What one unit is: seat, organization, session, day…</summary>
    public string Unit { get; set; } = "unit";

    public string? Category { get; set; }
    public bool IsActive { get; set; } = true;
}
