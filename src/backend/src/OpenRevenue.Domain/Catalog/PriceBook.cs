using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Catalog;

public sealed class PriceBook : TenantEntity
{
    public required string Name { get; set; }
    public string Currency { get; set; } = Currencies.Usd;
    public string? Description { get; set; }

    /// <summary>Used for new quotes unless another book is chosen. One default per tenant.</summary>
    public bool IsDefault { get; set; }

    public bool IsActive { get; set; } = true;
    public List<PriceBookEntry> Entries { get; set; } = [];
}

public enum PricingModel
{
    /// <summary>One unit price regardless of quantity.</summary>
    Flat = 0,

    /// <summary>The tier the total quantity falls into sets the price for every unit.</summary>
    Volume = 1,

    /// <summary>Each unit is priced by the tier it falls into (graduated / stair-step).</summary>
    Graduated = 2,
}

/// <summary>A product's price in one price book. Prices are per unit per billing period.</summary>
public sealed class PriceBookEntry : TenantEntity
{
    public Guid PriceBookId { get; set; }
    public PriceBook? PriceBook { get; set; }

    public Guid ProductId { get; set; }
    public Product? Product { get; set; }

    public PricingModel PricingModel { get; set; }

    /// <summary>Price for Flat; fallback for tiered models when no tier matches.</summary>
    public decimal UnitPrice { get; set; }

    public List<PriceTier> Tiers { get; set; } = [];
}

/// <summary>Quantity band for volume/graduated pricing. <see cref="UpTo"/> null = no upper bound.</summary>
public sealed class PriceTier
{
    public int FromQuantity { get; set; }
    public int? UpTo { get; set; }
    public decimal UnitPrice { get; set; }
}
