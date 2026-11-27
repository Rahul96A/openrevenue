using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Domain.Cpq;

public enum QuoteStatus
{
    Draft = 0,
    PendingApproval = 1,
    Approved = 2,
    Rejected = 3,
    Sent = 4,
    Accepted = 5,
    Declined = 6,
    Expired = 7,

    /// <summary>Replaced by a newer version of the same quote number.</summary>
    Superseded = 8,
}

/// <summary>
/// One version of a quote. Versions share <see cref="Number"/>; revising creates a new row with
/// <see cref="Version"/> + 1 and marks the previous one <see cref="QuoteStatus.Superseded"/>.
/// Totals are first-year values: recurring lines are annualized, one-time lines counted once.
/// </summary>
public sealed class Quote : TenantEntity
{
    public int Number { get; set; }
    public int Version { get; set; } = 1;
    public required string Title { get; set; }

    public Guid DealId { get; set; }
    public Deal? Deal { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public Guid? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid? OwnerId { get; set; }

    public Guid PriceBookId { get; set; }
    public PriceBook? PriceBook { get; set; }
    public Guid? TemplateId { get; set; }
    public QuoteTemplate? Template { get; set; }

    public string Currency { get; set; } = Currencies.Usd;
    public QuoteStatus Status { get; set; } = QuoteStatus.Draft;
    public DateOnly ValidUntil { get; set; }
    public string? Terms { get; set; }
    public string? Notes { get; set; }

    public decimal ListTotal { get; private set; }
    public decimal DiscountTotal { get; private set; }
    public decimal Total { get; private set; }
    public decimal RecurringAnnualTotal { get; private set; }
    public decimal OneTimeTotal { get; private set; }
    public decimal MaxDiscountPercent { get; private set; }

    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? ApprovedAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset? DeclinedAt { get; set; }
    public string? DeclineReason { get; set; }

    /// <summary>First time the customer opened the public link.</summary>
    public DateTimeOffset? ViewedAt { get; set; }

    /// <summary>Unguessable token for the public quote link (set when sent, cleared when superseded).</summary>
    public string? PublicToken { get; set; }
    public DateTimeOffset? PublicTokenExpiresAt { get; set; }

    public List<QuoteLineItem> Lines { get; set; } = [];
    public List<QuoteApproval> Approvals { get; set; } = [];

    public string DisplayNumber => $"Q-{Number}";

    public bool IsEditable => Status is QuoteStatus.Draft or QuoteStatus.Rejected;

    public bool IsRevisable => Status is QuoteStatus.PendingApproval or QuoteStatus.Approved or QuoteStatus.Rejected
        or QuoteStatus.Sent or QuoteStatus.Declined or QuoteStatus.Expired;

    public void ReplaceLines(IEnumerable<QuoteLineItem> lines)
    {
        Lines.Clear();
        var order = 0;
        foreach (var line in lines)
        {
            line.SortOrder = order++;
            Lines.Add(line);
        }

        Recalculate();
    }

    public void Recalculate()
    {
        ListTotal = PricingEngine.Round(Lines.Sum(l => l.AnnualizedListAmount));
        Total = PricingEngine.Round(Lines.Sum(l => l.AnnualizedNetAmount));
        DiscountTotal = ListTotal - Total;
        RecurringAnnualTotal = PricingEngine.Round(Lines.Where(l => l.ProductType == ProductType.Recurring).Sum(l => l.AnnualizedNetAmount));
        OneTimeTotal = PricingEngine.Round(Lines.Where(l => l.ProductType == ProductType.OneTime).Sum(l => l.AnnualizedNetAmount));
        MaxDiscountPercent = Lines.Count == 0 ? 0 : Lines.Max(l => l.DiscountPercent);
    }

    public GuardrailResult EvaluateGuardrails(IEnumerable<DiscountRule> rules) =>
        Guardrails.Evaluate(rules, MaxDiscountPercent, Total, Currency);
}

/// <summary>A priced line. Product details are snapshotted so later catalog edits don't change sent quotes.</summary>
public sealed class QuoteLineItem : TenantOwnedEntity
{
    public Guid QuoteId { get; set; }
    public Guid ProductId { get; set; }
    public required string Sku { get; set; }
    public required string Name { get; set; }
    public string? Description { get; set; }
    public ProductType ProductType { get; set; }
    public BillingPeriod? BillingPeriod { get; set; }
    public string Unit { get; set; } = "unit";
    public PricingModel PricingModel { get; set; }

    public int Quantity { get; set; }
    public decimal ListUnitPrice { get; set; }

    /// <summary>List amount per billing period (one-time: total).</summary>
    public decimal ListAmount { get; set; }

    public decimal DiscountPercent { get; set; }

    /// <summary>Net amount per billing period after discount (one-time: total).</summary>
    public decimal NetAmount { get; set; }

    public decimal AnnualizedListAmount { get; set; }
    public decimal AnnualizedNetAmount { get; set; }
    public int SortOrder { get; set; }

    /// <summary>Copy for a new quote version; keeps the priced snapshot as-is.</summary>
    public QuoteLineItem CopyForNewVersion() => new()
    {
        ProductId = ProductId,
        Sku = Sku,
        Name = Name,
        Description = Description,
        ProductType = ProductType,
        BillingPeriod = BillingPeriod,
        Unit = Unit,
        PricingModel = PricingModel,
        Quantity = Quantity,
        ListUnitPrice = ListUnitPrice,
        ListAmount = ListAmount,
        DiscountPercent = DiscountPercent,
        NetAmount = NetAmount,
        AnnualizedListAmount = AnnualizedListAmount,
        AnnualizedNetAmount = AnnualizedNetAmount,
    };

    /// <summary>Prices a product from its price book entry.</summary>
    public static QuoteLineItem Create(Product product, PriceBookEntry entry, int quantity, decimal discountPercent, string? description = null)
    {
        var price = PricingEngine.Calculate(entry.PricingModel, entry.UnitPrice, entry.Tiers, quantity);
        var discount = decimal.Round(Math.Clamp(discountPercent, 0, 100), 2);
        var net = PricingEngine.Round(price.Amount * (1 - discount / 100m));
        var periods = product.Type == ProductType.Recurring ? (product.BillingPeriod ?? Catalog.BillingPeriod.Annual).PeriodsPerYear() : 1;

        return new QuoteLineItem
        {
            ProductId = product.Id,
            Sku = product.Sku,
            Name = product.Name,
            Description = string.IsNullOrWhiteSpace(description) ? product.Description : description.Trim(),
            ProductType = product.Type,
            BillingPeriod = product.Type == ProductType.Recurring ? product.BillingPeriod : null,
            Unit = product.Unit,
            PricingModel = entry.PricingModel,
            Quantity = quantity,
            ListUnitPrice = price.UnitPrice,
            ListAmount = price.Amount,
            DiscountPercent = discount,
            NetAmount = net,
            AnnualizedListAmount = price.Amount * periods,
            AnnualizedNetAmount = net * periods,
        };
    }
}

public enum ApprovalStatus
{
    /// <summary>A later step, not yet active.</summary>
    Waiting = 0,
    Pending = 1,
    Approved = 2,
    Rejected = 3,

    /// <summary>The quote was revised before this step was decided.</summary>
    Cancelled = 4,
}

public sealed class QuoteApproval : TenantOwnedEntity
{
    public Guid QuoteId { get; set; }
    public int Step { get; set; }
    public required string ApproverRole { get; set; }
    public required string Reason { get; set; }
    public ApprovalStatus Status { get; set; }
    public Guid? DecidedById { get; set; }
    public string? DecidedByName { get; set; }
    public DateTimeOffset? DecidedAt { get; set; }
    public string? Comment { get; set; }
}

/// <summary>Branding and boilerplate for quote PDFs and the public quote page.</summary>
public sealed class QuoteTemplate : TenantEntity
{
    public required string Name { get; set; }

    /// <summary>Hex color; falls back to the tenant brand color.</summary>
    public string? AccentColor { get; set; }

    public string? LogoUrl { get; set; }
    public string? HeaderText { get; set; }
    public string? FooterText { get; set; }
    public string? DefaultTerms { get; set; }
    public bool IsDefault { get; set; }
}
