using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Billing;

public sealed record ListSubscriptionsQuery(string? Search, SubscriptionStatus? Status, Guid? CompanyId, int? Page, int? PageSize) : IRequest<PagedResult<SubscriptionSummaryDto>>;
public sealed record GetSubscriptionQuery(Guid Id) : IRequest<SubscriptionDetailDto>;
public sealed record PreviewSubscriptionChangeQuery(Guid SubscriptionId, ChangeQuantityRequest Change) : IRequest<ProrationPreviewDto>;
public sealed record ChangeSubscriptionQuantityCommand(Guid SubscriptionId, ChangeQuantityRequest Change) : IRequest<SubscriptionDetailDto>;
public sealed record CancelSubscriptionCommand(Guid SubscriptionId, CancelSubscriptionRequest Request) : IRequest<SubscriptionDetailDto>;
public sealed record ReactivateSubscriptionCommand(Guid SubscriptionId) : IRequest<SubscriptionDetailDto>;

public sealed record ListTaxRulesQuery : IRequest<IReadOnlyList<TaxRuleDto>>;
public sealed record CreateTaxRuleCommand(TaxRuleInput Input) : IRequest<TaxRuleDto>;
public sealed record UpdateTaxRuleCommand(Guid Id, TaxRuleInput Input) : IRequest<TaxRuleDto>;
public sealed record DeleteTaxRuleCommand(Guid Id) : IRequest<bool>;

public sealed class ChangeQuantityValidator : AbstractValidator<ChangeQuantityRequest>
{
    public ChangeQuantityValidator()
    {
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.NewQuantity).InclusiveBetween(1, 1_000_000);
    }
}

public sealed class PreviewSubscriptionChangeQueryValidator : AbstractValidator<PreviewSubscriptionChangeQuery>
{
    public PreviewSubscriptionChangeQueryValidator() => RuleFor(x => x.Change).SetValidator(new ChangeQuantityValidator());
}

public sealed class ChangeSubscriptionQuantityCommandValidator : AbstractValidator<ChangeSubscriptionQuantityCommand>
{
    public ChangeSubscriptionQuantityCommandValidator() => RuleFor(x => x.Change).SetValidator(new ChangeQuantityValidator());
}

public sealed class CancelSubscriptionCommandValidator : AbstractValidator<CancelSubscriptionCommand>
{
    public CancelSubscriptionCommandValidator() => RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
}

public sealed class TaxRuleInputValidator : AbstractValidator<TaxRuleInput>
{
    public TaxRuleInputValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(120);
        RuleFor(x => x.Country).NotEmpty().Length(2).Matches("^[A-Za-z]{2}$");
        RuleFor(x => x.Region).MaximumLength(100);
        RuleFor(x => x.RatePercent).InclusiveBetween(0, 50);
    }
}

public sealed class CreateTaxRuleCommandValidator : AbstractValidator<CreateTaxRuleCommand>
{
    public CreateTaxRuleCommandValidator() => RuleFor(x => x.Input).SetValidator(new TaxRuleInputValidator());
}

public sealed class UpdateTaxRuleCommandValidator : AbstractValidator<UpdateTaxRuleCommand>
{
    public UpdateTaxRuleCommandValidator() => RuleFor(x => x.Input).SetValidator(new TaxRuleInputValidator());
}

internal sealed class SubscriptionHandlers(
    IAppDbContext db, ICurrentUser user, ISequenceGenerator sequences, BillingNotifier notifier, TimeProvider clock) :
    IRequestHandler<ListSubscriptionsQuery, PagedResult<SubscriptionSummaryDto>>,
    IRequestHandler<GetSubscriptionQuery, SubscriptionDetailDto>,
    IRequestHandler<PreviewSubscriptionChangeQuery, ProrationPreviewDto>,
    IRequestHandler<ChangeSubscriptionQuantityCommand, SubscriptionDetailDto>,
    IRequestHandler<CancelSubscriptionCommand, SubscriptionDetailDto>,
    IRequestHandler<ReactivateSubscriptionCommand, SubscriptionDetailDto>
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
    private string Actor => user.DisplayName ?? user.Email ?? "System";

    public async Task<PagedResult<SubscriptionSummaryDto>> HandleAsync(ListSubscriptionsQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Subscriptions.AsNoTracking().Include(s => s.Items).Include(s => s.Company).AsQueryable();
        if (request.Status is { } status) query = query.Where(s => s.Status == status);
        if (request.CompanyId is { } companyId) query = query.Where(s => s.CompanyId == companyId);
        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var number = int.TryParse(digits, out var n) ? n : -1;
            query = query.Where(s => s.Number == number || s.Company!.Name.ToLower().Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);
        var subs = await query.OrderBy(s => s.Status).ThenBy(s => s.NextBillingDate).Skip((page - 1) * pageSize).Take(pageSize).ToListAsync(cancellationToken);
        return new PagedResult<SubscriptionSummaryDto>(subs.Select(ToSummary).ToList(), page, pageSize, total);
    }

    public async Task<SubscriptionDetailDto> HandleAsync(GetSubscriptionQuery request, CancellationToken cancellationToken)
    {
        var s = await db.Subscriptions.AsNoTracking()
                    .Include(x => x.Items).Include(x => x.Company).Include(x => x.Contact)
                    .SingleOrDefaultAsync(x => x.Id == request.Id, cancellationToken)
                ?? throw new NotFoundException("Subscription", request.Id);
        var changes = await db.SubscriptionChanges.AsNoTracking().Where(c => c.SubscriptionId == s.Id).OrderByDescending(c => c.CreatedAt)
            .Select(c => new SubscriptionChangeDto(c.Id, c.Kind, c.Description, c.EffectiveDate, c.ProrationAmount, c.InvoiceId, c.CreditNoteId, c.ActorName, c.CreatedAt))
            .ToListAsync(cancellationToken);
        var today = Today;
        var invoices = (await InvoiceReader.Rows(db.Invoices.AsNoTracking().Where(i => i.SubscriptionId == s.Id).OrderByDescending(i => i.IssueDate))
                .Take(24).ToListAsync(cancellationToken))
            .Select(r => InvoiceReader.ToDto(r, today)).ToList();
        var contractNumber = s.ContractId is { } cid ? await db.Contracts.Where(c => c.Id == cid).Select(c => (int?)c.Number).FirstOrDefaultAsync(cancellationToken) : null;
        var canManage = user.IsInRole(Roles.Admin) || user.IsInRole(Roles.Finance) || user.IsInRole(Roles.SalesRep);

        return new SubscriptionDetailDto(
            ToSummary(s),
            s.Contact is null ? null : $"{s.Contact.FirstName} {s.Contact.LastName}",
            s.Contact?.Email,
            s.CurrentPeriodStart,
            s.CanceledAt,
            s.CancelReason,
            contractNumber,
            s.Items.OrderBy(i => !i.IsRecurring).ThenBy(i => i.Name)
                .Select(i => new SubscriptionItemDto(i.Id, i.Sku, i.Name, i.Unit, i.Quantity, i.UnitPrice, i.Amount, i.IsRecurring, i.BilledAt)).ToList(),
            changes,
            invoices,
            new SubscriptionActionsDto(
                CanChange: canManage && s.Status == SubscriptionStatus.Active && s.CurrentPeriodEnd is not null,
                CanCancel: canManage && s.Status == SubscriptionStatus.Active,
                CanReactivate: canManage && s.Status == SubscriptionStatus.Canceling));
    }

    public async Task<ProrationPreviewDto> HandleAsync(PreviewSubscriptionChangeQuery request, CancellationToken cancellationToken)
    {
        var (subscription, item) = await LoadForChangeAsync(request.SubscriptionId, request.Change.ItemId, cancellationToken);
        return Preview(subscription, item, request.Change.NewQuantity);
    }

    public async Task<SubscriptionDetailDto> HandleAsync(ChangeSubscriptionQuantityCommand request, CancellationToken cancellationToken)
    {
        var (subscription, item) = await LoadForChangeAsync(request.SubscriptionId, request.Change.ItemId, cancellationToken);
        var preview = Preview(subscription, item, request.Change.NewQuantity);
        if (preview.OldQuantity == preview.NewQuantity)
        {
            throw new BusinessRuleException("no_change", "The quantity is unchanged.");
        }

        var now = clock.GetUtcNow();
        var today = Today;
        var change = new SubscriptionChange
        {
            SubscriptionId = subscription.Id,
            Kind = SubscriptionChangeKind.QuantityChange,
            ItemName = item.Name,
            OldQuantity = item.Quantity,
            NewQuantity = request.Change.NewQuantity,
            EffectiveDate = today,
            ProrationAmount = preview.ProrationAmount,
            Description = $"{item.Name}: {item.Quantity} → {request.Change.NewQuantity} {item.Unit}s",
            ActorName = Actor,
        };
        item.Quantity = request.Change.NewQuantity;
        Invoice? prorationInvoice = null;

        if (preview.ProrationAmount > 0)
        {
            // Upgrade: charge the remaining days of the current period now.
            prorationInvoice = new Invoice
            {
                Number = (int)await sequences.NextAsync(Sequences.Invoice, Sequences.DefaultStart, cancellationToken),
                CompanyId = subscription.CompanyId,
                ContactId = subscription.ContactId,
                SubscriptionId = subscription.Id,
                ContractId = subscription.ContractId,
                IssueDate = today,
                DueDate = today.AddDays(subscription.PaymentTermsDays),
                PeriodStart = today,
                PeriodEnd = preview.PeriodEnd,
                Currency = subscription.Currency,
            };
            prorationInvoice.AddLine(InvoiceLineKind.Proration,
                $"Proration: {change.Description} · {today:MMM d} – {preview.PeriodEnd:MMM d, yyyy} ({preview.RemainingDays}/{preview.TotalDays} days)",
                1, preview.ProrationAmount, today, preview.PeriodEnd, item.ProductId);
            var rules = await db.TaxRules.AsNoTracking().ToListAsync(cancellationToken);
            prorationInvoice.Finalize(TaxCalculator.Resolve(rules, subscription.Company!.Country, subscription.Company.Region), today);
            db.Invoices.Add(prorationInvoice);
            change.InvoiceId = prorationInvoice.Id;
        }
        else if (preview.ProrationAmount < 0)
        {
            // Downgrade: credit the unused days; applied automatically to the next invoice.
            var credit = new CreditNote
            {
                Number = (int)await sequences.NextAsync(Sequences.CreditNote, Sequences.DefaultStart, cancellationToken),
                CompanyId = subscription.CompanyId,
                SubscriptionId = subscription.Id,
                Currency = subscription.Currency,
                Amount = -preview.ProrationAmount,
                RemainingAmount = -preview.ProrationAmount,
                Reason = $"Proration credit: {change.Description} ({preview.RemainingDays} unused days)",
                IssuedAt = now,
            };
            db.CreditNotes.Add(credit);
            change.CreditNoteId = credit.Id;
        }

        db.SubscriptionChanges.Add(change);
        Log(subscription, $"Subscription {subscription.DisplayNumber} changed", $"{change.Description}. {preview.Outcome}: {Math.Abs(preview.ProrationAmount):N2} {subscription.Currency}");
        await db.SaveChangesAsync(cancellationToken);
        if (prorationInvoice is not null)
        {
            prorationInvoice.Contact = subscription.Contact;
            await notifier.InvoiceIssuedAsync(prorationInvoice, cancellationToken);
            await db.SaveChangesAsync(cancellationToken);
        }

        return await HandleAsync(new GetSubscriptionQuery(subscription.Id), cancellationToken);
    }

    public async Task<SubscriptionDetailDto> HandleAsync(CancelSubscriptionCommand request, CancellationToken cancellationToken)
    {
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(s => s.Id == request.SubscriptionId, cancellationToken)
                           ?? throw new NotFoundException("Subscription", request.SubscriptionId);
        if (subscription.Status != SubscriptionStatus.Active)
        {
            throw new BusinessRuleException("subscription_not_active", $"A {subscription.Status} subscription can't be canceled.");
        }

        subscription.Status = SubscriptionStatus.Canceling;
        subscription.CancelAtPeriodEnd = true;
        subscription.CancelReason = request.Request.Reason.Trim();
        var endsOn = subscription.CurrentPeriodEnd ?? subscription.NextBillingDate.AddDays(-1);
        db.SubscriptionChanges.Add(new SubscriptionChange
        {
            SubscriptionId = subscription.Id,
            Kind = SubscriptionChangeKind.CancelScheduled,
            Description = $"Cancels at the end of the paid period ({endsOn:MMM d, yyyy}): {subscription.CancelReason}",
            EffectiveDate = endsOn.AddDays(1),
            ActorName = Actor,
        });
        Log(subscription, $"Subscription {subscription.DisplayNumber} set to cancel", $"Ends {endsOn:MMM d, yyyy}. Reason: {subscription.CancelReason}");
        await db.SaveChangesAsync(cancellationToken);
        return await HandleAsync(new GetSubscriptionQuery(subscription.Id), cancellationToken);
    }

    public async Task<SubscriptionDetailDto> HandleAsync(ReactivateSubscriptionCommand request, CancellationToken cancellationToken)
    {
        var subscription = await db.Subscriptions.SingleOrDefaultAsync(s => s.Id == request.SubscriptionId, cancellationToken)
                           ?? throw new NotFoundException("Subscription", request.SubscriptionId);
        if (subscription.Status != SubscriptionStatus.Canceling)
        {
            throw new BusinessRuleException("not_canceling", "Only subscriptions scheduled to cancel can be reactivated.");
        }

        subscription.Status = SubscriptionStatus.Active;
        subscription.CancelAtPeriodEnd = false;
        subscription.CancelReason = null;
        db.SubscriptionChanges.Add(new SubscriptionChange
        {
            SubscriptionId = subscription.Id,
            Kind = SubscriptionChangeKind.Reactivated,
            Description = "Cancellation withdrawn; billing continues",
            EffectiveDate = Today,
            ActorName = Actor,
        });
        Log(subscription, $"Subscription {subscription.DisplayNumber} reactivated", null);
        await db.SaveChangesAsync(cancellationToken);
        return await HandleAsync(new GetSubscriptionQuery(subscription.Id), cancellationToken);
    }

    private async Task<(Subscription Subscription, SubscriptionItem Item)> LoadForChangeAsync(Guid subscriptionId, Guid itemId, CancellationToken ct)
    {
        var subscription = await db.Subscriptions.Include(s => s.Items).Include(s => s.Company).Include(s => s.Contact)
                               .SingleOrDefaultAsync(s => s.Id == subscriptionId, ct)
                           ?? throw new NotFoundException("Subscription", subscriptionId);
        if (subscription.Status != SubscriptionStatus.Active || subscription.CurrentPeriodEnd is null)
        {
            throw new BusinessRuleException("subscription_not_changeable", "Only active subscriptions with a billed period can change mid-term.");
        }

        var item = subscription.Items.SingleOrDefault(i => i.Id == itemId && i.IsRecurring)
                   ?? throw new NotFoundException("Subscription item", itemId);
        return (subscription, item);
    }

    private ProrationPreviewDto Preview(Subscription subscription, SubscriptionItem item, int newQuantity)
    {
        var periodStart = subscription.CurrentPeriodStart!.Value;
        var periodEnd = subscription.CurrentPeriodEnd!.Value;
        var today = Today;
        var oldAmount = item.Amount;
        var newAmount = Domain.Catalog.PricingEngine.Round(newQuantity * item.UnitPrice);
        var proration = BillingMath.Prorate(newAmount - oldAmount, periodStart, periodEnd, today);
        var totalDays = periodEnd.DayNumber - periodStart.DayNumber + 1;
        return new ProrationPreviewDto(
            item.Name, item.Quantity, newQuantity, oldAmount, newAmount, periodStart, periodEnd,
            BillingMath.RemainingDays(periodEnd, today), totalDays, proration,
            proration > 0 ? "Charged now on a proration invoice" : proration < 0 ? "Credited on the next invoice" : "No proration",
            subscription.Currency);
    }

    private void Log(Subscription subscription, string subject, string? body) => db.Activities.Add(new ActivityLog
    {
        Kind = ActivityKind.System,
        Subject = subject,
        Body = body,
        CompanyId = subscription.CompanyId,
        DealId = subscription.DealId,
        ActorId = user.UserId,
        ActorName = Actor,
        OccurredAt = clock.GetUtcNow(),
    });

    internal static SubscriptionSummaryDto ToSummary(Subscription s) => new(
        s.Id, s.Number, s.CompanyId, s.Company?.Name ?? "", s.Status, s.BillingCycle, s.Currency, s.RecurringAmountPerCycle, s.Mrr,
        s.StartDate, s.CurrentPeriodEnd, s.NextBillingDate, s.CancelAtPeriodEnd, s.ContractId);
}

internal sealed class TaxRuleHandlers(IAppDbContext db) :
    IRequestHandler<ListTaxRulesQuery, IReadOnlyList<TaxRuleDto>>,
    IRequestHandler<CreateTaxRuleCommand, TaxRuleDto>,
    IRequestHandler<UpdateTaxRuleCommand, TaxRuleDto>,
    IRequestHandler<DeleteTaxRuleCommand, bool>
{
    public async Task<IReadOnlyList<TaxRuleDto>> HandleAsync(ListTaxRulesQuery request, CancellationToken cancellationToken) =>
        await db.TaxRules.AsNoTracking().OrderBy(r => r.Country).ThenBy(r => r.Region)
            .Select(r => new TaxRuleDto(r.Id, r.Name, r.Country, r.Region, r.RatePercent, r.IsInclusive, r.IsActive))
            .ToListAsync(cancellationToken);

    public async Task<TaxRuleDto> HandleAsync(CreateTaxRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = new TaxRule { Name = request.Input.Name.Trim(), Country = request.Input.Country.ToUpperInvariant() };
        Apply(rule, request.Input);
        db.TaxRules.Add(rule);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(rule);
    }

    public async Task<TaxRuleDto> HandleAsync(UpdateTaxRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await db.TaxRules.SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Tax rule", request.Id);
        Apply(rule, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(rule);
    }

    public async Task<bool> HandleAsync(DeleteTaxRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await db.TaxRules.SingleOrDefaultAsync(r => r.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Tax rule", request.Id);
        db.TaxRules.Remove(rule);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private static void Apply(TaxRule rule, TaxRuleInput input)
    {
        rule.Name = input.Name.Trim();
        rule.Country = input.Country.ToUpperInvariant();
        rule.Region = string.IsNullOrWhiteSpace(input.Region) ? null : input.Region.Trim();
        rule.RatePercent = decimal.Round(input.RatePercent, 3);
        rule.IsInclusive = input.IsInclusive;
        rule.IsActive = input.IsActive;
    }

    private static TaxRuleDto ToDto(TaxRule r) => new(r.Id, r.Name, r.Country, r.Region, r.RatePercent, r.IsInclusive, r.IsActive);
}
