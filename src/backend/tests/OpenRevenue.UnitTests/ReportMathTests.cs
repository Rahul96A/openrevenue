using System.Text;
using OpenRevenue.Application.Features.Reporting;
using OpenRevenue.Domain.Billing;
using static OpenRevenue.Application.Features.Reporting.ReportMath;

namespace OpenRevenue.UnitTests;

public sealed class ReportMathTests
{
    private static readonly DateOnly Start = new(2026, 1, 1);

    private static SubscriptionSnapshot Seats(BillingCycle cycle, decimal unitPricePerCycle, int quantity, DateOnly? canceled = null, params QuantityChangeSnapshot[] changes) =>
        new(Guid.NewGuid(), Guid.NewGuid(), null, cycle, Start, canceled,
            [new ItemSnapshot("Pro seat", null, quantity, unitPricePerCycle, true), new ItemSnapshot("Onboarding", null, 1, 5000m, false)],
            changes);

    [Fact]
    public void Mrr_normalises_cycles_and_ignores_one_time_items()
    {
        Assert.Equal(490m, MrrOn(Seats(BillingCycle.Monthly, 49m, 10), Start));
        Assert.Equal(490m, MrrOn(Seats(BillingCycle.Annual, 588m, 10), Start));
        Assert.Equal(490m, MrrOn(Seats(BillingCycle.Quarterly, 147m, 10), Start));
    }

    [Fact]
    public void Mrr_is_zero_before_start_and_from_the_cancellation_day()
    {
        var s = Seats(BillingCycle.Monthly, 49m, 10, canceled: new DateOnly(2026, 6, 1));
        Assert.Equal(0m, MrrOn(s, Start.AddDays(-1)));
        Assert.Equal(490m, MrrOn(s, new DateOnly(2026, 5, 31)));
        Assert.Equal(0m, MrrOn(s, new DateOnly(2026, 6, 1)));
    }

    [Fact]
    public void Mrr_on_past_dates_undoes_later_quantity_changes()
    {
        // 10 → 15 on Mar 1, then 15 → 12 on Jun 1; current quantity is 12.
        var s = Seats(BillingCycle.Monthly, 10m, 12, null,
            new QuantityChangeSnapshot("Pro seat", 10, 15, new DateOnly(2026, 3, 1)),
            new QuantityChangeSnapshot("Pro seat", 15, 12, new DateOnly(2026, 6, 1)));

        Assert.Equal(100m, MrrOn(s, new DateOnly(2026, 2, 28)));
        Assert.Equal(150m, MrrOn(s, new DateOnly(2026, 3, 1)));
        Assert.Equal(150m, MrrOn(s, new DateOnly(2026, 5, 31)));
        Assert.Equal(120m, MrrOn(s, new DateOnly(2026, 6, 1)));
    }

    [Fact]
    public void Product_filter_limits_mrr_to_matching_items()
    {
        var product = Guid.NewGuid();
        var s = new SubscriptionSnapshot(Guid.NewGuid(), Guid.NewGuid(), null, BillingCycle.Monthly, Start, null,
            [new ItemSnapshot("Pro seat", product, 10, 49m, true), new ItemSnapshot("Analytics", Guid.NewGuid(), 1, 200m, true)], []);
        Assert.Equal(690m, MrrOn(s, Start));
        Assert.Equal(490m, MrrOn(s, Start, product));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(30, 0)]
    [InlineData(31, 1)]
    [InlineData(60, 1)]
    [InlineData(61, 2)]
    [InlineData(90, 2)]
    [InlineData(91, 3)]
    [InlineData(400, 3)]
    public void Aging_uses_the_spec_buckets(int daysPastDue, int bucket) => Assert.Equal(bucket, AgingBucket(daysPastDue));

    [Fact]
    public void Dso_shares_and_percentages_handle_zero_denominators()
    {
        Assert.Equal(45m, Dso(50_000m, 100_000m, 90));
        Assert.Equal(0m, Dso(50_000m, 0m, 90));
        Assert.Equal(25m, Percent(1, 4));
        Assert.Equal(0m, Percent(1, 0));
        Assert.Equal(1m, NetShare(100m, 0m));
        Assert.Equal(1000m / 1072.5m, NetShare(1072.5m, 72.5m));
        Assert.Equal(0m, NetShare(0m, 0m));
    }

    [Fact]
    public void Months_cover_partial_first_and_last_months()
    {
        var months = Months(new DateOnly(2026, 1, 15), new DateOnly(2026, 4, 2)).ToList();
        Assert.Equal([new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), new DateOnly(2026, 3, 1), new DateOnly(2026, 4, 1)], months);
    }

    [Fact]
    public void Default_filter_is_the_last_twelve_calendar_months()
    {
        var f = ReportFilter.Resolve(null, null, null, null, new DateOnly(2026, 11, 27));
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2026, 11, 27)), (f.From, f.To));
    }

    [Theory]
    [InlineData("Acme", "Acme")]
    [InlineData("Acme, Inc.", "\"Acme, Inc.\"")]
    [InlineData("Say \"hi\"", "\"Say \"\"hi\"\"\"")]
    [InlineData("=HYPERLINK(\"x\")", "\"'=HYPERLINK(\"\"x\"\")\"")]
    [InlineData("+1 555", "'+1 555")]
    [InlineData("@SUM(A1)", "'@SUM(A1)")]
    public void Csv_escapes_quotes_and_neutralises_formulas(string raw, string expected) => Assert.Equal(expected, ReportCsv.Escape(raw));

    [Fact]
    public void Csv_has_a_bom_currency_in_money_headers_and_invariant_numbers()
    {
        var table = new ReportTable(ReportKind.Products, "Revenue by product", "USD",
            [new("product", "Product", ReportColumnType.Text), new("billed", "Billed", ReportColumnType.Money), new("n", "Count", ReportColumnType.Number)],
            [new object?[] { "Pro seat", 1234.5m, 3 }, new object?[] { null, 0m, 0 }]);
        var bytes = ReportCsv.Write(table);
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).TrimEnd().Split(Environment.NewLine);
        Assert.Equal(["Product,Billed (USD),Count", "Pro seat,1234.5,3", ",0,0"], lines);
    }
}
