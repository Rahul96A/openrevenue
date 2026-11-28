using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Billing;

public sealed record ListInvoicesQuery(string? Search, InvoiceStatus? Status, Guid? CompanyId, bool OpenOnly, int? Page, int? PageSize) : IRequest<PagedResult<InvoiceSummaryDto>>;
public sealed record GetBillingSummaryQuery : IRequest<BillingSummaryDto>;
public sealed record GetInvoiceQuery(Guid Id) : IRequest<InvoiceDetailDto>;
public sealed record GetInvoicePdfQuery(Guid Id, Guid? RestrictToCompanyId = null) : IRequest<BillingPdfFile>;
public sealed record RecordPaymentCommand(Guid InvoiceId, RecordPaymentRequest Request) : IRequest<InvoiceDetailDto>;
public sealed record IssueCreditNoteCommand(Guid InvoiceId, CreditNoteRequest Request) : IRequest<InvoiceDetailDto>;
public sealed record VoidInvoiceCommand(Guid InvoiceId, VoidInvoiceRequest Request) : IRequest<InvoiceDetailDto>;
public sealed record CreatePaymentLinkCommand(Guid InvoiceId) : IRequest<PaymentLinkDto>;
public sealed record SendInvoiceCommand(Guid InvoiceId) : IRequest<InvoiceDetailDto>;

/// <summary>Daily job (and "run now" button): invoices due subscription periods, cancels ended ones, flags overdue invoices.</summary>
public sealed record RunBillingCommand : IRequest<BillingRunSummary>;

public sealed class RecordPaymentCommandValidator : AbstractValidator<RecordPaymentCommand>
{
    public RecordPaymentCommandValidator()
    {
        RuleFor(x => x.Request.Amount).GreaterThan(0).LessThan(100_000_000);
        RuleFor(x => x.Request.Method).IsInEnum();
        RuleFor(x => x.Request.Reference).MaximumLength(255);
        RuleFor(x => x.Request.Notes).MaximumLength(1000);
    }
}

public sealed class IssueCreditNoteCommandValidator : AbstractValidator<IssueCreditNoteCommand>
{
    public IssueCreditNoteCommandValidator()
    {
        RuleFor(x => x.Request.Amount).GreaterThan(0);
        RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class VoidInvoiceCommandValidator : AbstractValidator<VoidInvoiceCommand>
{
    public VoidInvoiceCommandValidator() => RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
}

internal sealed class InvoiceHandlers(
    IAppDbContext db,
    InvoiceReader reader,
    ICurrentUser user,
    ISequenceGenerator sequences,
    IInvoicePdfRenderer pdf,
    PaymentLinkService links,
    BillingNotifier notifier,
    TimeProvider clock) :
    IRequestHandler<ListInvoicesQuery, PagedResult<InvoiceSummaryDto>>,
    IRequestHandler<GetBillingSummaryQuery, BillingSummaryDto>,
    IRequestHandler<GetInvoiceQuery, InvoiceDetailDto>,
    IRequestHandler<GetInvoicePdfQuery, BillingPdfFile>,
    IRequestHandler<RecordPaymentCommand, InvoiceDetailDto>,
    IRequestHandler<IssueCreditNoteCommand, InvoiceDetailDto>,
    IRequestHandler<VoidInvoiceCommand, InvoiceDetailDto>,
    IRequestHandler<CreatePaymentLinkCommand, PaymentLinkDto>,
    IRequestHandler<SendInvoiceCommand, InvoiceDetailDto>
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    private string Actor => user.DisplayName ?? user.Email ?? "System";

    public async Task<PagedResult<InvoiceSummaryDto>> HandleAsync(ListInvoicesQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Invoices.AsNoTracking();
        if (request.Status is { } status) query = query.Where(i => i.Status == status);
        if (request.CompanyId is { } companyId) query = query.Where(i => i.CompanyId == companyId);
        if (request.OpenOnly) query = query.Where(i => i.AmountDue > 0 && i.Status != InvoiceStatus.Void && i.Status != InvoiceStatus.Draft);
        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var number = int.TryParse(digits, out var n) ? n : -1;
            query = query.Where(i => i.Number == number || i.Company!.Name.ToLower().Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);
        var rows = await InvoiceReader.Rows(query.OrderByDescending(i => i.IssueDate).ThenByDescending(i => i.Number))
            .Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        var today = Today;
        return new PagedResult<InvoiceSummaryDto>(rows.Select(r => InvoiceReader.ToDto(r, today)).ToList(), page, pageSize, total);
    }

    public async Task<BillingSummaryDto> HandleAsync(GetBillingSummaryQuery request, CancellationToken cancellationToken)
    {
        var today = Today;
        var open = await db.Invoices.AsNoTracking()
            .Where(i => i.AmountDue > 0 && i.Status != InvoiceStatus.Void && i.Status != InvoiceStatus.Draft)
            .Select(i => new { i.AmountDue, i.DueDate })
            .ToListAsync(cancellationToken);
        var since = clock.GetUtcNow().AddDays(-30);
        var collected = await db.Payments.Where(p => p.ReceivedAt >= since).SumAsync(p => (decimal?)p.Amount, cancellationToken) ?? 0;
        var monthStart = new DateOnly(today.Year, today.Month, 1);
        var invoiced = await db.Invoices.Where(i => i.IssueDate >= monthStart && i.Status != InvoiceStatus.Void).SumAsync(i => (decimal?)i.Total, cancellationToken) ?? 0;
        var subs = await db.Subscriptions.AsNoTracking().Include(s => s.Items)
            .Where(s => s.Status != SubscriptionStatus.Canceled).ToListAsync(cancellationToken);
        var currency = await db.Tenants.Select(t => t.DefaultCurrency).FirstAsync(cancellationToken);

        int Days(DateOnly due) => today.DayNumber - due.DayNumber;
        var buckets = new (string Label, Func<int, bool> Match)[]
        {
            ("Current", d => d <= 0),
            ("1–30", d => d is >= 1 and <= 30),
            ("31–60", d => d is >= 31 and <= 60),
            ("61–90", d => d is >= 61 and <= 90),
            ("90+", d => d > 90),
        };
        var aging = buckets.Select(b =>
        {
            var inBucket = open.Where(o => b.Match(Days(o.DueDate))).ToList();
            return new AgingBucketDto(b.Label, inBucket.Sum(o => o.AmountDue), inBucket.Count);
        }).ToList();
        var overdue = open.Where(o => Days(o.DueDate) > 0).ToList();

        return new BillingSummaryDto(currency, open.Sum(o => o.AmountDue), overdue.Sum(o => o.AmountDue), overdue.Count,
            collected, invoiced, subs.Sum(s => s.Mrr), subs.Count, aging);
    }

    public Task<InvoiceDetailDto> HandleAsync(GetInvoiceQuery request, CancellationToken cancellationToken) =>
        reader.GetAsync(request.Id, null, cancellationToken);

    public async Task<BillingPdfFile> HandleAsync(GetInvoicePdfQuery request, CancellationToken cancellationToken)
    {
        var invoice = await db.Invoices.AsNoTracking()
                          .Include(i => i.Lines).Include(i => i.Company).Include(i => i.Contact).Include(i => i.Subscription)
                          .SingleOrDefaultAsync(i => i.Id == request.Id && (request.RestrictToCompanyId == null || i.CompanyId == request.RestrictToCompanyId), cancellationToken)
                      ?? throw new NotFoundException("Invoice", request.Id);
        var model = await InvoicePdfModelFactory.BuildAsync(db, invoice, null, cancellationToken);
        return new BillingPdfFile(pdf.Render(model), $"{invoice.DisplayNumber}.pdf");
    }

    public async Task<InvoiceDetailDto> HandleAsync(RecordPaymentCommand request, CancellationToken cancellationToken)
    {
        var invoice = await LoadOpenAsync(request.InvoiceId, cancellationToken);
        var input = request.Request;
        if (input.Amount > invoice.AmountDue)
        {
            throw new BusinessRuleException("overpayment", $"The balance is {invoice.AmountDue:N2} {invoice.Currency}; record at most that amount.");
        }

        var now = clock.GetUtcNow();
        var receivedOn = input.ReceivedOn ?? Today;
        if (receivedOn > Today)
        {
            throw new BusinessRuleException("future_payment", "The payment date can't be in the future.");
        }

        var payment = new Payment
        {
            InvoiceId = invoice.Id,
            CompanyId = invoice.CompanyId,
            Amount = decimal.Round(input.Amount, 2),
            Currency = invoice.Currency,
            Method = input.Method,
            Provider = PaymentProvider.Manual,
            Reference = Clean(input.Reference),
            Notes = Clean(input.Notes),
            ReceivedAt = receivedOn == Today ? now : new DateTimeOffset(receivedOn.ToDateTime(new TimeOnly(12, 0)), TimeSpan.Zero),
            RecordedByName = Actor,
        };
        db.Payments.Add(payment);
        invoice.ApplyPayment(payment.Amount, Today, now);
        Log(invoice, $"Payment recorded on {invoice.DisplayNumber}", $"{payment.Amount:N2} {payment.Currency} by {payment.Method}{(payment.Reference is null ? "" : $" (ref {payment.Reference})")}");
        await db.SaveChangesAsync(cancellationToken);
        await notifier.PaymentReceivedAsync(invoice, payment, cancellationToken);
        return await reader.GetAsync(invoice.Id, null, cancellationToken);
    }

    public async Task<InvoiceDetailDto> HandleAsync(IssueCreditNoteCommand request, CancellationToken cancellationToken)
    {
        var invoice = await LoadOpenAsync(request.InvoiceId, cancellationToken);
        if (request.Request.Amount > invoice.AmountDue)
        {
            throw new BusinessRuleException("credit_exceeds_balance", $"A credit note can be at most the balance of {invoice.AmountDue:N2} {invoice.Currency}.");
        }

        var now = clock.GetUtcNow();
        var credit = new CreditNote
        {
            Number = (int)await sequences.NextAsync(Sequences.CreditNote, Sequences.DefaultStart, cancellationToken),
            CompanyId = invoice.CompanyId,
            InvoiceId = invoice.Id,
            SubscriptionId = invoice.SubscriptionId,
            Currency = invoice.Currency,
            Amount = decimal.Round(request.Request.Amount, 2),
            RemainingAmount = decimal.Round(request.Request.Amount, 2),
            Reason = request.Request.Reason.Trim(),
            IssuedAt = now,
        };
        credit.Use(invoice.ApplyCredit(credit.Amount, Today, now));
        db.CreditNotes.Add(credit);
        Log(invoice, $"Credit note {credit.DisplayNumber} applied to {invoice.DisplayNumber}", $"{credit.Amount:N2} {credit.Currency}: {credit.Reason}");
        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(invoice.Id, null, cancellationToken);
    }

    public async Task<InvoiceDetailDto> HandleAsync(VoidInvoiceCommand request, CancellationToken cancellationToken)
    {
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == request.InvoiceId, cancellationToken)
                      ?? throw new NotFoundException("Invoice", request.InvoiceId);
        if (invoice.Status is InvoiceStatus.Void or InvoiceStatus.Paid)
        {
            throw new BusinessRuleException("invoice_closed", $"A {invoice.Status} invoice can't be voided.");
        }

        if (invoice.AmountPaid > 0)
        {
            throw new BusinessRuleException("invoice_has_payments", "Invoices with payments can't be voided; issue a credit note instead.");
        }

        invoice.Void(request.Request.Reason.Trim(), clock.GetUtcNow());
        Log(invoice, $"{invoice.DisplayNumber} voided", request.Request.Reason.Trim());
        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(invoice.Id, null, cancellationToken);
    }

    public async Task<PaymentLinkDto> HandleAsync(CreatePaymentLinkCommand request, CancellationToken cancellationToken)
    {
        var link = await links.GetOrCreateAsync(request.InvoiceId, Actor, $"/portal/invoices/{request.InvoiceId}", cancellationToken);
        return new PaymentLinkDto(link.Id, link.Provider, link.Url, link.Amount, link.Currency, link.Status, link.ExpiresAt, link.CreatedAt);
    }

    public async Task<InvoiceDetailDto> HandleAsync(SendInvoiceCommand request, CancellationToken cancellationToken)
    {
        var invoice = await LoadOpenAsync(request.InvoiceId, cancellationToken);
        invoice.Contact = invoice.ContactId is { } contactId
            ? await db.Contacts.SingleOrDefaultAsync(c => c.Id == contactId, cancellationToken)
            : null;
        if (string.IsNullOrWhiteSpace(invoice.Contact?.Email))
        {
            throw new BusinessRuleException("no_billing_contact", "This invoice has no billing contact with an email address.");
        }

        await notifier.InvoiceIssuedAsync(invoice, cancellationToken, announce: false);
        Log(invoice, $"{invoice.DisplayNumber} emailed to {invoice.Contact.Email}", null);
        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(invoice.Id, null, cancellationToken);
    }

    private async Task<Invoice> LoadOpenAsync(Guid id, CancellationToken ct)
    {
        var invoice = await db.Invoices.SingleOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException("Invoice", id);
        return invoice.AmountDue > 0 && invoice.Status is not (InvoiceStatus.Void or InvoiceStatus.Draft)
            ? invoice
            : throw new BusinessRuleException("invoice_closed", $"{invoice.DisplayNumber} has no open balance.");
    }

    private void Log(Invoice invoice, string subject, string? body) => db.Activities.Add(new ActivityLog
    {
        Kind = ActivityKind.System,
        Subject = subject,
        Body = body,
        CompanyId = invoice.CompanyId,
        ActorId = user.UserId,
        ActorName = Actor,
        OccurredAt = clock.GetUtcNow(),
    });

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}

internal sealed class RunBillingHandler(IAppDbContext db, BillingEngine engine, BillingNotifier notifier, TimeProvider clock)
    : IRequestHandler<RunBillingCommand, BillingRunSummary>
{
    public async Task<BillingRunSummary> HandleAsync(RunBillingCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var due = await db.Subscriptions
            .Include(s => s.Items).Include(s => s.Company).Include(s => s.Contact)
            .Where(s => s.Status != SubscriptionStatus.Canceled && s.NextBillingDate <= today)
            .ToListAsync(cancellationToken);
        var rules = await db.TaxRules.AsNoTracking().ToListAsync(cancellationToken);
        var companyIds = due.Select(s => s.CompanyId).Distinct().ToList();
        var credits = await db.CreditNotes.Where(c => c.Status == CreditNoteStatus.Open && companyIds.Contains(c.CompanyId))
            .OrderBy(c => c.IssuedAt).ToListAsync(cancellationToken);

        var created = new List<Invoice>();
        var canceled = 0;
        foreach (var subscription in due)
        {
            var result = await engine.BillAsync(subscription, today, rules, credits, now, cancellationToken);
            created.AddRange(result.Invoices);
            canceled += result.Canceled ? 1 : 0;
            foreach (var invoice in result.Invoices)
            {
                invoice.Contact = subscription.Contact;
                db.Activities.Add(new ActivityLog
                {
                    Kind = ActivityKind.System,
                    Subject = $"Invoice {invoice.DisplayNumber} issued",
                    Body = $"{invoice.Total:N2} {invoice.Currency} for {subscription.DisplayNumber}, due {invoice.DueDate:MMM d, yyyy}",
                    CompanyId = invoice.CompanyId,
                    DealId = subscription.DealId,
                    ActorName = "Billing run",
                    OccurredAt = now,
                });
            }
        }

        // Flag invoices that just passed their due date.
        var stale = await db.Invoices
            .Where(i => (i.Status == InvoiceStatus.Open || i.Status == InvoiceStatus.PartiallyPaid) && i.DueDate < today)
            .ToListAsync(cancellationToken);
        stale.ForEach(i => i.RefreshStatus(today));

        await db.SaveChangesAsync(cancellationToken);

        foreach (var invoice in created)
        {
            await notifier.InvoiceIssuedAsync(invoice, cancellationToken);
        }

        if (created.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken); // SentAt stamps
        }

        return new BillingRunSummary(due.Count, created.Count, created.Sum(i => i.Total), canceled, stale.Count);
    }
}
