using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.UnitTests;

public sealed class PricingEngineTests
{
    private static readonly PriceTier[] ProTiers =
    [
        new() { FromQuantity = 1, UpTo = 24, UnitPrice = 588 },
        new() { FromQuantity = 25, UpTo = 99, UnitPrice = 528 },
        new() { FromQuantity = 100, UpTo = null, UnitPrice = 468 },
    ];

    [Fact]
    public void Flat_price_multiplies_quantity()
    {
        var result = PricingEngine.Calculate(PricingModel.Flat, 29m, [], 12);

        Assert.Equal(29m, result.UnitPrice);
        Assert.Equal(348m, result.Amount);
    }

    [Theory]
    [InlineData(1, 588, 588)]
    [InlineData(24, 588, 14_112)]
    [InlineData(25, 528, 13_200)] // crossing a band reprices every unit
    [InlineData(150, 468, 70_200)]
    public void Volume_pricing_uses_the_band_of_the_total_quantity(int quantity, decimal unit, decimal amount)
    {
        var result = PricingEngine.Calculate(PricingModel.Volume, 588m, ProTiers, quantity);

        Assert.Equal(unit, result.UnitPrice);
        Assert.Equal(amount, result.Amount);
    }

    [Fact]
    public void Graduated_pricing_prices_each_unit_in_its_own_band()
    {
        PriceTier[] storage =
        [
            new() { FromQuantity = 1, UpTo = 5, UnitPrice = 40 },
            new() { FromQuantity = 6, UpTo = 20, UnitPrice = 30 },
            new() { FromQuantity = 21, UpTo = null, UnitPrice = 20 },
        ];

        var result = PricingEngine.Calculate(PricingModel.Graduated, 40m, storage, 25);

        // 5×40 + 15×30 + 5×20 = 750
        Assert.Equal(750m, result.Amount);
        Assert.Equal(30m, result.UnitPrice);
    }

    [Fact]
    public void Volume_pricing_beyond_a_closed_top_band_uses_the_top_band()
    {
        PriceTier[] closed = [new() { FromQuantity = 1, UpTo = 10, UnitPrice = 10 }, new() { FromQuantity = 11, UpTo = 20, UnitPrice = 8 }];

        Assert.Equal(8m, PricingEngine.Calculate(PricingModel.Volume, 10m, closed, 50).UnitPrice);
    }

    [Theory]
    [InlineData(2, 10, null, "The first tier must start at quantity 1.")]
    [InlineData(1, null, 11, "Only the last tier can be open-ended.")]
    [InlineData(1, 10, 12, "Tiers must be contiguous (each tier starts right after the previous one ends).")]
    public void Invalid_tier_bands_are_reported(int firstFrom, int? firstUpTo, int? secondFrom, string expected)
    {
        var tiers = new List<PriceTier> { new() { FromQuantity = firstFrom, UpTo = firstUpTo, UnitPrice = 10 } };
        if (secondFrom is { } from)
        {
            tiers.Add(new PriceTier { FromQuantity = from, UpTo = null, UnitPrice = 9 });
        }

        Assert.Equal(expected, PricingEngine.ValidateTiers(tiers));
    }

    [Fact]
    public void Valid_tiers_pass_validation() => Assert.Null(PricingEngine.ValidateTiers(ProTiers));
}

public sealed class GuardrailTests
{
    private static readonly DiscountRule[] Rules =
    [
        new() { Name = "Over 15% needs Finance", Metric = GuardrailMetric.DiscountPercent, Threshold = 15, Action = GuardrailAction.RequireApproval, ApproverRole = "Finance", Step = 1 },
        new() { Name = "Over 25% needs Admin", Metric = GuardrailMetric.DiscountPercent, Threshold = 25, Action = GuardrailAction.RequireApproval, ApproverRole = "Admin", Step = 2 },
        new() { Name = "Over $150k needs Admin", Metric = GuardrailMetric.QuoteTotal, Threshold = 150_000, Action = GuardrailAction.RequireApproval, ApproverRole = "Admin", Step = 2 },
        new() { Name = "Max 30%", Metric = GuardrailMetric.DiscountPercent, Threshold = 30, Action = GuardrailAction.Block },
        new() { Name = "Inactive rule", Metric = GuardrailMetric.DiscountPercent, Threshold = 1, Action = GuardrailAction.Block, IsActive = false },
    ];

    [Fact]
    public void Threshold_is_exclusive_so_exactly_15_percent_needs_no_approval()
    {
        var result = Guardrails.Evaluate(Rules, 15m, 10_000m, "USD");

        Assert.False(result.NeedsApproval);
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void Twenty_percent_needs_finance_only()
    {
        var result = Guardrails.Evaluate(Rules, 20m, 10_000m, "USD");

        var approval = Assert.Single(result.RequiredApprovals);
        Assert.Equal(("Finance", 1), (approval.ApproverRole, approval.Step));
    }

    [Fact]
    public void Rules_sharing_a_step_and_role_merge_into_one_approval()
    {
        var result = Guardrails.Evaluate(Rules, 27m, 200_000m, "USD");

        Assert.Equal(2, result.RequiredApprovals.Count);
        var admin = result.RequiredApprovals.Single(a => a.ApproverRole == "Admin");
        Assert.Equal(2, admin.Reasons.Count);
        Assert.Equal([1, 2], result.RequiredApprovals.Select(a => a.Step));
    }

    [Fact]
    public void Above_the_hard_limit_the_quote_is_blocked()
    {
        var result = Guardrails.Evaluate(Rules, 35m, 10_000m, "USD");

        Assert.True(result.IsBlocked);
        Assert.Contains("Max 30%", Assert.Single(result.Violations).Message);
    }
}

public sealed class QuoteTotalsTests
{
    [Fact]
    public void Totals_are_first_year_values_with_annualized_recurring_lines()
    {
        var monthly = Product("STARTER", ProductType.Recurring, BillingPeriod.Monthly);
        var annual = Product("PRO", ProductType.Recurring, BillingPeriod.Annual);
        var once = Product("ONBOARD", ProductType.OneTime, null);

        var quote = new Quote { Title = "Test" };
        quote.ReplaceLines(
        [
            QuoteLineItem.Create(monthly, Flat(monthly, 29), 10, 0),      // 290/mo → 3,480/yr
            QuoteLineItem.Create(annual, Flat(annual, 600), 10, 20),      // 6,000 list, 4,800 net/yr
            QuoteLineItem.Create(once, Flat(once, 5000), 1, 0),           // 5,000 once
        ]);

        Assert.Equal(3_480m + 6_000m + 5_000m, quote.ListTotal);
        Assert.Equal(3_480m + 4_800m + 5_000m, quote.Total);
        Assert.Equal(1_200m, quote.DiscountTotal);
        Assert.Equal(8_280m, quote.RecurringAnnualTotal);
        Assert.Equal(5_000m, quote.OneTimeTotal);
        Assert.Equal(20m, quote.MaxDiscountPercent);
        Assert.Equal([0, 1, 2], quote.Lines.Select(l => l.SortOrder));
    }

    [Fact]
    public void Revision_copy_keeps_the_priced_snapshot()
    {
        var product = Product("PRO", ProductType.Recurring, BillingPeriod.Annual);
        var line = QuoteLineItem.Create(product, Flat(product, 600), 3, 10);

        var copy = line.CopyForNewVersion();

        Assert.NotEqual(line.Id, copy.Id);
        Assert.Equal((line.Quantity, line.NetAmount, line.DiscountPercent), (copy.Quantity, copy.NetAmount, copy.DiscountPercent));
    }

    [Fact]
    public void Moving_a_deal_to_closed_lost_records_the_reason_and_close()
    {
        var deal = new Deal { Name = "Test" };
        var now = DateTimeOffset.UtcNow;

        var previous = deal.MoveTo(DealStage.ClosedLost, now, "  Chose a competitor ");

        Assert.Equal(DealStage.Qualification, previous);
        Assert.Equal(0, deal.Probability);
        Assert.Equal(now, deal.ClosedAt);
        Assert.Equal("Chose a competitor", deal.LostReason);
        Assert.Null(deal.MoveTo(DealStage.ClosedLost, now, "Chose a competitor"));
    }

    private static Product Product(string sku, ProductType type, BillingPeriod? period) =>
        new() { Sku = sku, Name = sku, Type = type, BillingPeriod = period };

    private static PriceBookEntry Flat(Product product, decimal price) =>
        new() { ProductId = product.Id, PricingModel = PricingModel.Flat, UnitPrice = price };
}
