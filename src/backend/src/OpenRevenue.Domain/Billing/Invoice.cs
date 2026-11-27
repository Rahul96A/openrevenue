using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Common;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Domain.Billing;

public enum InvoiceStatus
{
    Draft = 0,
    Open = 1,
    PartiallyPaid = 2,
    Paid = 3,
    Overdue = 4,
    Void = 5,
}

public enum InvoiceLineKind
{
    Recurring = 0,
    OneTime = 1,
    Proration = 2,
    Adjustment = 3,
}

/// <summary>
/// An invoice. Amount due = total − credits applied − payments. Status is derived from balances and the due date
/// (<see cref="RefreshStatus"/>): fully settled → Paid; past due with a balance → Overdue; part-paid → PartiallyPaid.
/// </summary>
public sealed class Invoice : TenantEntity
{
    public int Number { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public Guid? ContactId { get; set; }
    public Contact? Contact { get; set; }
    public Guid? SubscriptionId { get; set; }
    public Subscription? Subscription { get; set; }
    public Guid? ContractId { get; set; }

    public InvoiceStatus Status { get; private set; } = InvoiceStatus.Draft;
    public DateOnly IssueDate { get; set; }
    public DateOnly DueDate { get; set; }
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
    public string Currency { get; set; } = Currencies.Usd;

    public decimal Subtotal { get; private set; }
    public string? TaxName { get; private set; }
    public decimal TaxRatePercent { get; private set; }
    public bool TaxInclusive { get; private set; }
    public decimal TaxTotal { get; private set; }
    public decimal Total { get; private set; }
    public decimal CreditApplied { get; private set; }
    public decimal AmountPaid { get; private set; }
    public decimal AmountDue { get; private set; }

    public DateTimeOffset? PaidAt { get; private set; }
    public DateTimeOffset? VoidedAt { get; private set; }
    public string? VoidReason { get; private set; }
    public DateTimeOffset? SentAt { get; set; }
    public DateTimeOffset? LastReminderAt { get; set; }
    public string? Notes { get; set; }

    public List<InvoiceLine> Lines { get; set; } = [];

    public string DisplayNumber => $"INV-{Number}";

    public bool IsSettled => Status is InvoiceStatus.Paid or InvoiceStatus.Void;

    public int DaysOverdue(DateOnly today) => AmountDue > 0 && !IsSettled ? Math.Max(0, today.DayNumber - DueDate.DayNumber) : 0;

    public void AddLine(InvoiceLineKind kind, string description, int quantity, decimal unitPrice, DateOnly? periodStart = null, DateOnly? periodEnd = null, Guid? productId = null)
    {
        Lines.Add(new InvoiceLine
        {
            Kind = kind,
            Description = description,
            Quantity = quantity,
            UnitPrice = unitPrice,
            Amount = PricingEngine.Round(quantity * unitPrice),
            PeriodStart = periodStart,
            PeriodEnd = periodEnd,
            ProductId = productId,
            SortOrder = Lines.Count,
        });
    }

    /// <summary>Computes subtotal, tax and total from the lines and moves the invoice from Draft to Open.</summary>
    public void Finalize(TaxRule? taxRule, DateOnly today)
    {
        if (Status != InvoiceStatus.Draft)
        {
            throw new InvalidOperationException("Only draft invoices can be finalized.");
        }

        Subtotal = PricingEngine.Round(Lines.Sum(l => l.Amount));
        var tax = TaxCalculator.Apply(Subtotal, taxRule);
        TaxName = tax.Name;
        TaxRatePercent = tax.RatePercent;
        TaxInclusive = tax.Inclusive;
        TaxTotal = tax.Tax;
        Total = tax.Total;
        Status = InvoiceStatus.Open;
        RefreshBalances(today, null);
    }

    /// <summary>Applies up to <paramref name="available"/> credit; returns the amount used.</summary>
    public decimal ApplyCredit(decimal available, DateOnly today, DateTimeOffset now)
    {
        EnsureOpenForMoney();
        var used = Math.Min(Math.Max(available, 0), AmountDue);
        CreditApplied += used;
        RefreshBalances(today, now);
        return used;
    }

    public void ApplyPayment(decimal amount, DateOnly today, DateTimeOffset now)
    {
        EnsureOpenForMoney();
        if (amount <= 0)
        {
            throw new InvalidOperationException("Payment amount must be positive.");
        }

        AmountPaid += amount;
        RefreshBalances(today, now);
    }

    public void Void(string reason, DateTimeOffset now)
    {
        if (AmountPaid > 0)
        {
            throw new InvalidOperationException("Invoices with payments can't be voided; issue a credit note instead.");
        }

        Status = InvoiceStatus.Void;
        VoidedAt = now;
        VoidReason = reason;
        AmountDue = 0;
    }

    /// <summary>Re-derives Overdue/PartiallyPaid/Open from the due date (used by the daily billing run).</summary>
    public void RefreshStatus(DateOnly today)
    {
        if (Status is InvoiceStatus.Draft or InvoiceStatus.Paid or InvoiceStatus.Void)
        {
            return;
        }

        Status = AmountDue <= 0 ? InvoiceStatus.Paid
            : DueDate < today ? InvoiceStatus.Overdue
            : AmountPaid + CreditApplied > 0 ? InvoiceStatus.PartiallyPaid
            : InvoiceStatus.Open;
    }

    private void RefreshBalances(DateOnly today, DateTimeOffset? now)
    {
        AmountDue = Math.Max(0, PricingEngine.Round(Total - CreditApplied - AmountPaid));
        if (AmountDue == 0 && Status != InvoiceStatus.Paid)
        {
            Status = InvoiceStatus.Paid;
            PaidAt = now ?? PaidAt;
            return;
        }

        RefreshStatus(today);
    }

    private void EnsureOpenForMoney()
    {
        if (Status is InvoiceStatus.Draft or InvoiceStatus.Void)
        {
            throw new InvalidOperationException($"A {Status} invoice can't take payments or credits.");
        }
    }
}

public sealed class InvoiceLine : TenantOwnedEntity
{
    public Guid InvoiceId { get; set; }
    public InvoiceLineKind Kind { get; set; }
    public required string Description { get; set; }
    public int Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal Amount { get; set; }
    public DateOnly? PeriodStart { get; set; }
    public DateOnly? PeriodEnd { get; set; }
    public Guid? ProductId { get; set; }
    public int SortOrder { get; set; }
}

public enum CreditNoteStatus
{
    Open = 0,
    Applied = 1,
    Void = 2,
}

/// <summary>Credit owed to a customer: from a downgrade proration (applied to the next invoice) or a goodwill/billing correction.</summary>
public sealed class CreditNote : TenantEntity
{
    public int Number { get; set; }
    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }
    public Guid? InvoiceId { get; set; }
    public Guid? SubscriptionId { get; set; }
    public string Currency { get; set; } = Currencies.Usd;
    public decimal Amount { get; set; }
    public decimal RemainingAmount { get; set; }
    public required string Reason { get; set; }
    public CreditNoteStatus Status { get; set; } = CreditNoteStatus.Open;
    public DateTimeOffset IssuedAt { get; set; }

    public string DisplayNumber => $"CN-{Number}";

    public decimal Use(decimal amount)
    {
        var used = Math.Min(amount, RemainingAmount);
        RemainingAmount -= used;
        if (RemainingAmount <= 0)
        {
            Status = CreditNoteStatus.Applied;
        }

        return used;
    }
}

public enum PaymentMethod
{
    Card = 0,
    BankTransfer = 1,
    Ach = 2,
    Check = 3,
    Other = 4,
}

public enum PaymentProvider
{
    Manual = 0,
    Stripe = 1,

    /// <summary>Local test checkout used when no Stripe test keys are configured.</summary>
    Simulated = 2,
}

public sealed class Payment : TenantEntity
{
    public Guid InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public Guid CompanyId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Currencies.Usd;
    public PaymentMethod Method { get; set; }
    public PaymentProvider Provider { get; set; }

    /// <summary>Provider id (Stripe checkout session / payment intent) — unique, so webhooks are idempotent.</summary>
    public string? ProviderReference { get; set; }

    public string? Reference { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public required string RecordedByName { get; set; }
    public string? Notes { get; set; }
}

public enum PaymentLinkStatus
{
    Active = 0,
    Completed = 1,
    Expired = 2,
}

/// <summary>A hosted checkout for an invoice's balance (Stripe Checkout, or the simulated test checkout).</summary>
public sealed class PaymentLink : TenantEntity
{
    public Guid InvoiceId { get; set; }
    public Invoice? Invoice { get; set; }
    public PaymentProvider Provider { get; set; }

    /// <summary>Unguessable token used by the public checkout/status endpoints.</summary>
    public required string Token { get; set; }

    public required string Url { get; set; }
    public string? ProviderSessionId { get; set; }
    public decimal Amount { get; set; }
    public string Currency { get; set; } = Currencies.Usd;
    public PaymentLinkStatus Status { get; set; } = PaymentLinkStatus.Active;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public required string CreatedByName { get; set; }
}
