using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Domain.Billing;

namespace OpenRevenue.Application.Features.Billing;

public sealed record InvoiceSummaryDto(
    Guid Id, int Number, Guid CompanyId, string CompanyName, InvoiceStatus Status, DateOnly IssueDate, DateOnly DueDate,
    string Currency, decimal Total, decimal AmountDue, int DaysOverdue, Guid? SubscriptionId);

public sealed record InvoiceLineDto(Guid Id, InvoiceLineKind Kind, string Description, int Quantity, decimal UnitPrice, decimal Amount, DateOnly? PeriodStart, DateOnly? PeriodEnd);

public sealed record PaymentDto(Guid Id, decimal Amount, string Currency, PaymentMethod Method, PaymentProvider Provider, string? Reference, DateTimeOffset ReceivedAt, string RecordedByName);

public sealed record PaymentLinkDto(Guid Id, PaymentProvider Provider, string Url, decimal Amount, string Currency, PaymentLinkStatus Status, DateTimeOffset ExpiresAt, DateTimeOffset CreatedAt);

public sealed record CreditNoteDto(Guid Id, int Number, decimal Amount, decimal RemainingAmount, string Reason, CreditNoteStatus Status, DateTimeOffset IssuedAt, Guid? InvoiceId);

public sealed record InvoiceActionsDto(bool CanRecordPayment, bool CanVoid, bool CanCredit, bool CanCreateLink, bool CanPay);

public sealed record InvoiceDetailDto(
    InvoiceSummaryDto Summary,
    string? ContactName,
    string? ContactEmail,
    DateOnly? PeriodStart,
    DateOnly? PeriodEnd,
    decimal Subtotal,
    string? TaxName,
    decimal TaxRatePercent,
    bool TaxInclusive,
    decimal TaxTotal,
    decimal CreditApplied,
    decimal AmountPaid,
    DateTimeOffset? PaidAt,
    DateTimeOffset? VoidedAt,
    string? VoidReason,
    DateTimeOffset? SentAt,
    int? SubscriptionNumber,
    IReadOnlyList<InvoiceLineDto> Lines,
    IReadOnlyList<PaymentDto> Payments,
    IReadOnlyList<PaymentLinkDto> PaymentLinks,
    IReadOnlyList<CreditNoteDto> CreditNotes,
    InvoiceActionsDto Actions);

public sealed record AgingBucketDto(string Label, decimal Amount, int Count);

public sealed record BillingSummaryDto(
    string Currency,
    decimal OpenReceivables,
    decimal OverdueReceivables,
    int OverdueCount,
    decimal CollectedLast30Days,
    decimal InvoicedThisMonth,
    decimal Mrr,
    int ActiveSubscriptions,
    IReadOnlyList<AgingBucketDto> Aging);

public sealed record BillingRunSummary(int SubscriptionsBilled, int InvoicesCreated, decimal InvoicedAmount, int SubscriptionsCanceled, int InvoicesMarkedOverdue);

public sealed record RecordPaymentRequest(decimal Amount, PaymentMethod Method, DateOnly? ReceivedOn, string? Reference, string? Notes);

public sealed record CreditNoteRequest(decimal Amount, string Reason);

public sealed record VoidInvoiceRequest(string Reason);

public sealed record SubscriptionSummaryDto(
    Guid Id, int Number, Guid CompanyId, string CompanyName, SubscriptionStatus Status, BillingCycle BillingCycle, string Currency,
    decimal AmountPerCycle, decimal Mrr, DateOnly StartDate, DateOnly? CurrentPeriodEnd, DateOnly NextBillingDate, bool CancelAtPeriodEnd, Guid? ContractId);

public sealed record SubscriptionItemDto(Guid Id, string Sku, string Name, string Unit, int Quantity, decimal UnitPrice, decimal Amount, bool IsRecurring, DateTimeOffset? BilledAt);

public sealed record SubscriptionChangeDto(Guid Id, SubscriptionChangeKind Kind, string Description, DateOnly EffectiveDate, decimal ProrationAmount, Guid? InvoiceId, Guid? CreditNoteId, string ActorName, DateTimeOffset CreatedAt);

public sealed record SubscriptionActionsDto(bool CanChange, bool CanCancel, bool CanReactivate);

public sealed record SubscriptionDetailDto(
    SubscriptionSummaryDto Summary,
    string? ContactName,
    string? ContactEmail,
    DateOnly? CurrentPeriodStart,
    DateTimeOffset? CanceledAt,
    string? CancelReason,
    int? ContractNumber,
    IReadOnlyList<SubscriptionItemDto> Items,
    IReadOnlyList<SubscriptionChangeDto> Changes,
    IReadOnlyList<InvoiceSummaryDto> Invoices,
    SubscriptionActionsDto Actions);

public sealed record ChangeQuantityRequest(Guid ItemId, int NewQuantity);

public sealed record ProrationPreviewDto(
    string ItemName, int OldQuantity, int NewQuantity, decimal OldAmountPerCycle, decimal NewAmountPerCycle,
    DateOnly PeriodStart, DateOnly PeriodEnd, int RemainingDays, int TotalDays, decimal ProrationAmount, string Outcome, string Currency);

public sealed record CancelSubscriptionRequest(string Reason);

public sealed record TaxRuleDto(Guid Id, string Name, string Country, string? Region, decimal RatePercent, bool IsInclusive, bool IsActive);

public sealed record TaxRuleInput(string Name, string Country, string? Region, decimal RatePercent, bool IsInclusive, bool IsActive);

public sealed record PublicPaymentDto(
    string TenantName, string AccentColor, string InvoiceNumber, string CompanyName, decimal Amount, string Currency,
    PaymentLinkStatus Status, PaymentProvider Provider, InvoiceStatus InvoiceStatus, DateTimeOffset? PaidAt, string? RedirectUrl);

public sealed record SimulatePaymentRequest(string CardNumber, string? NameOnCard);

public sealed record BillingPdfFile(byte[] Content, string FileName);

/// <summary>Shared projections and the invoice read model (staff and portal).</summary>
public sealed class InvoiceReader(IAppDbContext db, ICurrentUser user, TimeProvider clock)
{
    public static IQueryable<InvoiceSummaryRow> Rows(IQueryable<Invoice> query) => query.Select(i => new InvoiceSummaryRow(
        i.Id, i.Number, i.CompanyId, i.Company!.Name, i.Status, i.IssueDate, i.DueDate, i.Currency, i.Total, i.AmountDue, i.SubscriptionId));

    public static InvoiceSummaryDto ToDto(InvoiceSummaryRow r, DateOnly today) => new(
        r.Id, r.Number, r.CompanyId, r.CompanyName, r.Status, r.IssueDate, r.DueDate, r.Currency, r.Total, r.AmountDue,
        r.AmountDue > 0 && r.Status is not (InvoiceStatus.Paid or InvoiceStatus.Void) ? Math.Max(0, today.DayNumber - r.DueDate.DayNumber) : 0,
        r.SubscriptionId);

    public sealed record InvoiceSummaryRow(Guid Id, int Number, Guid CompanyId, string CompanyName, InvoiceStatus Status, DateOnly IssueDate, DateOnly DueDate, string Currency, decimal Total, decimal AmountDue, Guid? SubscriptionId);

    public async Task<InvoiceDetailDto> GetAsync(Guid id, Guid? restrictToCompanyId, CancellationToken ct)
    {
        var invoice = await db.Invoices.AsNoTracking()
                          .Include(i => i.Lines.OrderBy(l => l.SortOrder))
                          .Include(i => i.Company)
                          .Include(i => i.Contact)
                          .Include(i => i.Subscription)
                          .SingleOrDefaultAsync(i => i.Id == id && (restrictToCompanyId == null || i.CompanyId == restrictToCompanyId), ct)
                      ?? throw new NotFoundException("Invoice", id);

        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var payments = await db.Payments.AsNoTracking().Where(p => p.InvoiceId == id).OrderBy(p => p.ReceivedAt)
            .Select(p => new PaymentDto(p.Id, p.Amount, p.Currency, p.Method, p.Provider, p.Reference, p.ReceivedAt, p.RecordedByName))
            .ToListAsync(ct);
        var isCustomer = restrictToCompanyId is not null;
        var links = isCustomer
            ? []
            : await db.PaymentLinks.AsNoTracking().Where(l => l.InvoiceId == id).OrderByDescending(l => l.CreatedAt)
                .Select(l => new PaymentLinkDto(l.Id, l.Provider, l.Url, l.Amount, l.Currency, l.Status, l.ExpiresAt, l.CreatedAt))
                .ToListAsync(ct);
        var credits = await db.CreditNotes.AsNoTracking().Where(c => c.InvoiceId == id).OrderBy(c => c.IssuedAt)
            .Select(c => new CreditNoteDto(c.Id, c.Number, c.Amount, c.RemainingAmount, c.Reason, c.Status, c.IssuedAt, c.InvoiceId))
            .ToListAsync(ct);

        var open = invoice.AmountDue > 0 && invoice.Status is not (InvoiceStatus.Void or InvoiceStatus.Draft);
        var finance = !isCustomer && (user.IsInRole(Domain.Identity.Roles.Admin) || user.IsInRole(Domain.Identity.Roles.Finance));
        var staff = !isCustomer;

        return new InvoiceDetailDto(
            ToDto(new InvoiceSummaryRow(invoice.Id, invoice.Number, invoice.CompanyId, invoice.Company!.Name, invoice.Status, invoice.IssueDate,
                invoice.DueDate, invoice.Currency, invoice.Total, invoice.AmountDue, invoice.SubscriptionId), today),
            invoice.Contact is null ? null : $"{invoice.Contact.FirstName} {invoice.Contact.LastName}",
            invoice.Contact?.Email,
            invoice.PeriodStart,
            invoice.PeriodEnd,
            invoice.Subtotal,
            invoice.TaxName,
            invoice.TaxRatePercent,
            invoice.TaxInclusive,
            invoice.TaxTotal,
            invoice.CreditApplied,
            invoice.AmountPaid,
            invoice.PaidAt,
            invoice.VoidedAt,
            invoice.VoidReason,
            invoice.SentAt,
            invoice.Subscription?.Number,
            invoice.Lines.Select(l => new InvoiceLineDto(l.Id, l.Kind, l.Description, l.Quantity, l.UnitPrice, l.Amount, l.PeriodStart, l.PeriodEnd)).ToList(),
            payments,
            links,
            credits,
            new InvoiceActionsDto(
                CanRecordPayment: finance && open,
                CanVoid: finance && invoice.AmountPaid == 0 && invoice.Status is not (InvoiceStatus.Void or InvoiceStatus.Paid),
                CanCredit: finance && open,
                CanCreateLink: staff && open,
                CanPay: open));
    }
}
