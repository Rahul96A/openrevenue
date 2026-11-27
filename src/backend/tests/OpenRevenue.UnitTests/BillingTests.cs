using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;

namespace OpenRevenue.UnitTests;

public sealed class BillingTests
{
    private static readonly DateOnly Jan1 = new(2026, 1, 1);

    [Theory]
    [InlineData(BillingCycle.Monthly, "2026-01-31")]
    [InlineData(BillingCycle.Quarterly, "2026-03-31")]
    [InlineData(BillingCycle.Annual, "2026-12-31")]
    public void Periods_end_the_day_before_the_next_cycle_starts(BillingCycle cycle, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), BillingMath.PeriodEnd(Jan1, cycle));

    [Fact]
    public void Month_end_starts_clamp_to_shorter_months()
    {
        Assert.Equal(new DateOnly(2026, 2, 27), BillingMath.PeriodEnd(new DateOnly(2026, 1, 28), BillingCycle.Monthly));
        Assert.Equal(new DateOnly(2026, 2, 27), BillingMath.PeriodEnd(new DateOnly(2026, 1, 31), BillingCycle.Monthly));
    }

    [Theory]
    [InlineData(1200, BillingPeriod.Annual, BillingCycle.Monthly, 100)]
    [InlineData(1200, BillingPeriod.Annual, BillingCycle.Quarterly, 300)]
    [InlineData(100, BillingPeriod.Monthly, BillingCycle.Annual, 1200)]
    [InlineData(300, BillingPeriod.Quarterly, BillingCycle.Monthly, 100)]
    public void Prices_convert_between_periods_and_cycles(decimal amount, BillingPeriod period, BillingCycle cycle, decimal expected) =>
        Assert.Equal(expected, BillingMath.ToCycle(amount, period, cycle));

    [Fact]
    public void Proration_charges_the_remaining_days_including_the_effective_day()
    {
        var end = BillingMath.PeriodEnd(Jan1, BillingCycle.Monthly); // 31 days
        Assert.Equal(100m, BillingMath.Prorate(100m, Jan1, end, Jan1));
        Assert.Equal(51.61m, BillingMath.Prorate(100m, Jan1, end, new DateOnly(2026, 1, 16))); // 16/31
        Assert.Equal(3.23m, BillingMath.Prorate(100m, Jan1, end, end));                        // 1/31
        Assert.Equal(-51.61m, BillingMath.Prorate(-100m, Jan1, end, new DateOnly(2026, 1, 16)));
        Assert.Equal(0m, BillingMath.Prorate(100m, Jan1, end, end.AddDays(1)));
        Assert.Equal(16, BillingMath.RemainingDays(end, new DateOnly(2026, 1, 16)));
    }

    [Fact]
    public void Tax_rules_resolve_region_first_then_country_and_skip_inactive()
    {
        var rules = new[]
        {
            new TaxRule { Name = "US", Country = "US", RatePercent = 5m },
            new TaxRule { Name = "US-TX", Country = "US", Region = "TX", RatePercent = 8.25m },
            new TaxRule { Name = "GB old", Country = "GB", RatePercent = 17.5m, IsActive = false },
        };

        Assert.Equal("US-TX", TaxCalculator.Resolve(rules, "us", "tx")!.Name);
        Assert.Equal("US", TaxCalculator.Resolve(rules, "US", "WA")!.Name);
        Assert.Null(TaxCalculator.Resolve(rules, "GB", null));
        Assert.Null(TaxCalculator.Resolve(rules, null, null));
    }

    [Fact]
    public void Exclusive_tax_is_added_and_inclusive_tax_is_carved_out()
    {
        var exclusive = TaxCalculator.Apply(1000m, new TaxRule { Name = "VAT", Country = "GB", RatePercent = 20m });
        Assert.Equal((200m, 1200m, false), (exclusive.Tax, exclusive.Total, exclusive.Inclusive));

        var inclusive = TaxCalculator.Apply(1200m, new TaxRule { Name = "VAT", Country = "GB", RatePercent = 20m, IsInclusive = true });
        Assert.Equal((200m, 1200m, true), (inclusive.Tax, inclusive.Total, inclusive.Inclusive));

        Assert.Equal(1000m, TaxCalculator.Apply(1000m, null).Total);
    }

    [Fact]
    public void Invoice_moves_through_open_partially_paid_and_paid()
    {
        var invoice = NewInvoice(due: Jan1.AddDays(30));
        invoice.AddLine(InvoiceLineKind.Recurring, "Pro seats", 10, 49m);
        invoice.Finalize(new TaxRule { Name = "US", Country = "US", RatePercent = 10m }, Jan1);

        Assert.Equal((InvoiceStatus.Open, 490m, 49m, 539m, 539m), (invoice.Status, invoice.Subtotal, invoice.TaxTotal, invoice.Total, invoice.AmountDue));

        invoice.ApplyPayment(200m, Jan1.AddDays(5), DateTimeOffset.UtcNow);
        Assert.Equal((InvoiceStatus.PartiallyPaid, 339m), (invoice.Status, invoice.AmountDue));

        invoice.RefreshStatus(Jan1.AddDays(31));
        Assert.Equal(InvoiceStatus.Overdue, invoice.Status);
        Assert.Equal(1, invoice.DaysOverdue(Jan1.AddDays(31)));

        var used = invoice.ApplyCredit(1000m, Jan1.AddDays(32), DateTimeOffset.UtcNow);
        Assert.Equal(339m, used);
        Assert.Equal((InvoiceStatus.Paid, 0m), (invoice.Status, invoice.AmountDue));
        Assert.NotNull(invoice.PaidAt);
        Assert.Equal(0, invoice.DaysOverdue(Jan1.AddDays(60)));
    }

    [Fact]
    public void Invoices_with_payments_cannot_be_voided_and_void_invoices_take_no_money()
    {
        var paid = NewInvoice(due: Jan1);
        paid.AddLine(InvoiceLineKind.OneTime, "Onboarding", 1, 500m);
        paid.Finalize(null, Jan1);
        paid.ApplyPayment(100m, Jan1, DateTimeOffset.UtcNow);
        Assert.Throws<InvalidOperationException>(() => paid.Void("mistake", DateTimeOffset.UtcNow));

        var other = NewInvoice(due: Jan1);
        other.AddLine(InvoiceLineKind.OneTime, "Onboarding", 1, 500m);
        other.Finalize(null, Jan1);
        other.Void("Duplicate", DateTimeOffset.UtcNow);
        Assert.Equal((InvoiceStatus.Void, 0m), (other.Status, other.AmountDue));
        Assert.Throws<InvalidOperationException>(() => other.ApplyPayment(10m, Jan1, DateTimeOffset.UtcNow));
    }

    [Fact]
    public void Credit_notes_are_consumed_until_applied()
    {
        var credit = new CreditNote { Reason = "Proration", Amount = 100m, RemainingAmount = 100m };
        credit.Use(60m);
        Assert.Equal((40m, CreditNoteStatus.Open), (credit.RemainingAmount, credit.Status));
        credit.Use(40m);
        Assert.Equal((0m, CreditNoteStatus.Applied), (credit.RemainingAmount, credit.Status));
    }

    [Fact]
    public void Mrr_normalises_every_cycle_to_a_month_and_ignores_one_time_items()
    {
        var subscription = new Subscription { BillingCycle = BillingCycle.Annual };
        subscription.Items.Add(new SubscriptionItem { Sku = "PRO", Name = "Pro", Quantity = 10, UnitPrice = 588m });
        subscription.Items.Add(new SubscriptionItem { Sku = "ONB", Name = "Onboarding", Quantity = 1, UnitPrice = 2000m, IsRecurring = false });

        Assert.Equal(5880m, subscription.RecurringAmountPerCycle);
        Assert.Equal(490m, subscription.Mrr);
        subscription.Status = SubscriptionStatus.Canceled;
        Assert.Equal(0m, subscription.Mrr);
    }

    private static Invoice NewInvoice(DateOnly due) => new() { IssueDate = Jan1, DueDate = due, Currency = "USD" };
}
