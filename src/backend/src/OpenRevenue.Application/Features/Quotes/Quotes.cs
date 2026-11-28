using System.Buffers.Text;
using System.Security.Cryptography;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Quotes;

public sealed record ListQuotesQuery(string? Search, QuoteStatus? Status, Guid? OwnerId, Guid? DealId, bool IncludeSuperseded, int? Page, int? PageSize)
    : IRequest<PagedResult<QuoteSummaryDto>>;
public sealed record GetQuoteQuery(Guid Id) : IRequest<QuoteDetailDto>;
public sealed record CreateQuoteCommand(CreateQuoteRequest Request) : IRequest<QuoteDetailDto>;
public sealed record UpdateQuoteCommand(Guid Id, UpdateQuoteRequest Request) : IRequest<QuoteDetailDto>;
public sealed record PreviewQuoteQuery(Guid Id, UpdateQuoteRequest Request) : IRequest<QuotePreviewDto>;
public sealed record SubmitQuoteCommand(Guid Id) : IRequest<QuoteDetailDto>;
public sealed record DecideApprovalCommand(Guid QuoteId, Guid ApprovalId, bool Approve, string? Comment) : IRequest<QuoteDetailDto>;
/// <param name="CoverNote">Optional personal note shown above the quote details (e.g. a reviewed Quote Copilot draft).</param>
public sealed record SendQuoteCommand(Guid Id, string? CoverNote = null) : IRequest<QuoteDetailDto>;

public sealed record SendQuoteRequest(string? CoverNote);
public sealed record ReviseQuoteCommand(Guid Id) : IRequest<QuoteDetailDto>;
public sealed record DeleteQuoteCommand(Guid Id) : IRequest<bool>;
public sealed record GetQuoteDiffQuery(Guid Id, Guid? AgainstId) : IRequest<QuoteDiffDto>;
public sealed record GetQuotePdfQuery(Guid Id) : IRequest<QuotePdfFile>;
public sealed record ListPendingApprovalsQuery : IRequest<IReadOnlyList<PendingApprovalDto>>;

public sealed class UpdateQuoteRequestValidator : AbstractValidator<UpdateQuoteRequest>
{
    public const int MaxLines = 50;

    public UpdateQuoteRequestValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.PriceBookId).NotEmpty();
        RuleFor(x => x.Terms).MaximumLength(8000);
        RuleFor(x => x.Notes).MaximumLength(4000);
        RuleFor(x => x.Lines).NotNull().Must(l => l.Count <= MaxLines).WithMessage($"A quote can have at most {MaxLines} lines.");
        RuleForEach(x => x.Lines).ChildRules(line =>
        {
            line.RuleFor(l => l.ProductId).NotEmpty();
            line.RuleFor(l => l.Quantity).InclusiveBetween(1, 1_000_000);
            line.RuleFor(l => l.DiscountPercent).InclusiveBetween(0, 100);
            line.RuleFor(l => l.Description).MaximumLength(1000);
        });
    }
}

public sealed class UpdateQuoteCommandValidator : AbstractValidator<UpdateQuoteCommand>
{
    public UpdateQuoteCommandValidator(TimeProvider clock)
    {
        RuleFor(x => x.Request).SetValidator(new UpdateQuoteRequestValidator());
        RuleFor(x => x.Request.ValidUntil)
            .GreaterThanOrEqualTo(_ => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime))
            .WithMessage("Valid until can't be in the past.")
            .LessThanOrEqualTo(_ => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddYears(1))
            .WithMessage("Quotes can be valid for at most a year.");
    }
}

public sealed class PreviewQuoteQueryValidator : AbstractValidator<PreviewQuoteQuery>
{
    public PreviewQuoteQueryValidator() => RuleFor(x => x.Request).SetValidator(new UpdateQuoteRequestValidator());
}

public sealed class DecideApprovalCommandValidator : AbstractValidator<DecideApprovalCommand>
{
    public DecideApprovalCommandValidator()
    {
        RuleFor(x => x.Comment).MaximumLength(2000);
        RuleFor(x => x.Comment).NotEmpty().When(x => !x.Approve).WithMessage("Add a comment so the rep knows what to change.");
    }
}

internal sealed class QuoteQueryHandlers(IAppDbContext db, IUserDirectory users, QuoteReader reader, ICurrentUser user) :
    IRequestHandler<ListQuotesQuery, PagedResult<QuoteSummaryDto>>,
    IRequestHandler<GetQuoteQuery, QuoteDetailDto>,
    IRequestHandler<ListPendingApprovalsQuery, IReadOnlyList<PendingApprovalDto>>
{
    public async Task<PagedResult<QuoteSummaryDto>> HandleAsync(ListQuotesQuery request, CancellationToken cancellationToken)
    {
        var (page, pageSize) = Paging.Normalize(request.Page, request.PageSize);
        var query = db.Quotes.AsNoTracking();

        if (!request.IncludeSuperseded)
        {
            query = query.Where(q => q.Status != QuoteStatus.Superseded);
        }

        if (request.Status is { } status)
        {
            query = query.Where(q => q.Status == status);
        }

        if (request.OwnerId is { } ownerId)
        {
            query = query.Where(q => q.OwnerId == ownerId);
        }

        if (request.DealId is { } dealId)
        {
            query = query.Where(q => q.DealId == dealId);
        }

        if (Paging.NormalizeSearch(request.Search) is { } term)
        {
            var digits = new string(term.Where(char.IsDigit).ToArray());
            var number = int.TryParse(digits, out var n) ? n : -1;
            query = query.Where(q => q.Number == number || q.Title.ToLower().Contains(term) || q.Company!.Name.ToLower().Contains(term));
        }

        var result = await query
            .OrderByDescending(q => q.CreatedAt)
            .Select(q => new QuoteSummaryDto(
                q.Id, q.Number, q.Version, q.Title, q.Status, q.DealId, q.Deal!.Name, q.CompanyId, q.Company!.Name,
                q.OwnerId, null, q.Currency, q.Total, q.MaxDiscountPercent, q.ValidUntil, q.CreatedAt, q.SentAt))
            .ToPagedResultAsync(page, pageSize, cancellationToken);

        var owners = await users.GetManyAsync(result.Items.Select(i => i.OwnerId), cancellationToken);
        return result with { Items = result.Items.Select(i => i with { OwnerName = owners.NameOf(i.OwnerId) }).ToList() };
    }

    public Task<QuoteDetailDto> HandleAsync(GetQuoteQuery request, CancellationToken cancellationToken) =>
        reader.GetAsync(request.Id, cancellationToken);

    public async Task<IReadOnlyList<PendingApprovalDto>> HandleAsync(ListPendingApprovalsQuery request, CancellationToken cancellationToken)
    {
        var isAdmin = user.IsInRole(Roles.Admin);
        var roles = user.Roles.ToList();

        var rows = await (
                from approval in db.QuoteApprovals.AsNoTracking()
                where approval.Status == ApprovalStatus.Pending && (isAdmin || roles.Contains(approval.ApproverRole))
                join quote in db.Quotes on approval.QuoteId equals quote.Id
                orderby quote.SubmittedAt
                select new
                {
                    Dto = new PendingApprovalDto(
                        approval.Id, quote.Id, quote.Number, quote.Version, quote.Title, quote.Company!.Name, quote.Deal!.Name,
                        quote.Total, quote.Currency, quote.MaxDiscountPercent, approval.Step, approval.ApproverRole, approval.Reason,
                        null, quote.SubmittedAt),
                    quote.OwnerId,
                })
            .ToListAsync(cancellationToken);

        var owners = await users.GetManyAsync(rows.Select(r => r.OwnerId), cancellationToken);
        return rows.Select(r => r.Dto with { RequestedBy = owners.NameOf(r.OwnerId) }).ToList();
    }
}

internal sealed class QuoteCommandHandlers(
    IAppDbContext db,
    ICurrentUser user,
    QuoteReader reader,
    QuotePricer pricer,
    QuoteNotifier notifier,
    ISequenceGenerator sequences,
    IAppUrls urls,
    Integrations.IWebhookPublisher webhooks,
    TimeProvider clock) :
    IRequestHandler<CreateQuoteCommand, QuoteDetailDto>,
    IRequestHandler<UpdateQuoteCommand, QuoteDetailDto>,
    IRequestHandler<PreviewQuoteQuery, QuotePreviewDto>,
    IRequestHandler<SubmitQuoteCommand, QuoteDetailDto>,
    IRequestHandler<DecideApprovalCommand, QuoteDetailDto>,
    IRequestHandler<SendQuoteCommand, QuoteDetailDto>,
    IRequestHandler<ReviseQuoteCommand, QuoteDetailDto>,
    IRequestHandler<DeleteQuoteCommand, bool>
{
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<QuoteDetailDto> HandleAsync(CreateQuoteCommand request, CancellationToken cancellationToken)
    {
        var input = request.Request;
        var deal = await db.Deals.SingleOrDefaultAsync(d => d.Id == input.DealId, cancellationToken)
                   ?? throw new NotFoundException("Deal", input.DealId);
        if (deal.Stage.IsClosed())
        {
            throw new BusinessRuleException("deal_closed", "This deal is closed. Reopen it before creating a new quote.");
        }

        var book = input.PriceBookId is { } bookId
            ? await db.PriceBooks.SingleOrDefaultAsync(p => p.Id == bookId && p.IsActive, cancellationToken) ?? throw new NotFoundException("Price book", bookId)
            : await db.PriceBooks.Where(p => p.IsActive).OrderByDescending(p => p.IsDefault).ThenBy(p => p.Name).FirstOrDefaultAsync(cancellationToken)
              ?? throw new BusinessRuleException("no_price_book", "Create a price book before quoting.");

        var template = input.TemplateId is { } templateId
            ? await db.QuoteTemplates.SingleOrDefaultAsync(t => t.Id == templateId, cancellationToken) ?? throw new NotFoundException("Quote template", templateId)
            : await db.QuoteTemplates.OrderByDescending(t => t.IsDefault).FirstOrDefaultAsync(cancellationToken);

        var number = await sequences.NextAsync(Sequences.Quote, Sequences.QuoteStart, cancellationToken);
        var quote = new Quote
        {
            Number = (int)number,
            Version = 1,
            Title = string.IsNullOrWhiteSpace(input.Title) ? deal.Name : input.Title.Trim(),
            DealId = deal.Id,
            CompanyId = deal.CompanyId,
            ContactId = deal.PrimaryContactId,
            OwnerId = deal.OwnerId ?? user.UserId,
            PriceBookId = book.Id,
            TemplateId = template?.Id,
            Currency = book.Currency,
            ValidUntil = Today.AddDays(30),
            Terms = template?.DefaultTerms,
        };
        db.Quotes.Add(quote);
        db.Activities.Add(ActivityFactory.System(user, clock.GetUtcNow(), ActivityKind.System,
            $"Quote {quote.DisplayNumber} created", deal.CompanyId, dealId: deal.Id));
        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(quote.Id, cancellationToken);
    }

    public async Task<QuoteDetailDto> HandleAsync(UpdateQuoteCommand request, CancellationToken cancellationToken)
    {
        var quote = await LoadForUpdateAsync(request.Id, cancellationToken);
        if (!quote.IsEditable)
        {
            throw new BusinessRuleException("quote_locked", "Only draft or rejected quotes can be edited. Revise the quote to make changes.");
        }

        var input = request.Request;
        await EnsureContactAsync(input.ContactId, quote.CompanyId, cancellationToken);
        if (input.TemplateId is { } templateId && !await db.QuoteTemplates.AnyAsync(t => t.Id == templateId, cancellationToken))
        {
            throw new NotFoundException("Quote template", templateId);
        }

        var (book, lines) = await pricer.PriceAsync(input.PriceBookId, input.Lines, cancellationToken);
        quote.Title = input.Title.Trim();
        quote.ContactId = input.ContactId;
        quote.ValidUntil = input.ValidUntil;
        quote.PriceBookId = book.Id;
        quote.Currency = book.Currency;
        quote.TemplateId = input.TemplateId;
        quote.Terms = Clean(input.Terms);
        quote.Notes = Clean(input.Notes);
        quote.ReplaceLines(lines);

        if (quote.Status == QuoteStatus.Rejected)
        {
            // Editing after a rejection starts a fresh draft; the rejection stays on the deal timeline.
            quote.Status = QuoteStatus.Draft;
            quote.Approvals.Clear();
        }

        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(quote.Id, cancellationToken);
    }

    public async Task<QuotePreviewDto> HandleAsync(PreviewQuoteQuery request, CancellationToken cancellationToken)
    {
        if (!await db.Quotes.AnyAsync(q => q.Id == request.Id, cancellationToken))
        {
            throw new NotFoundException("Quote", request.Id);
        }

        var (book, lines) = await pricer.PriceAsync(request.Request.PriceBookId, request.Request.Lines, cancellationToken);
        var draft = new Quote { Title = request.Request.Title, Currency = book.Currency };
        draft.ReplaceLines(lines);
        var rules = await db.DiscountRules.AsNoTracking().ToListAsync(cancellationToken);
        return new QuotePreviewDto(book.Currency, draft.Lines.Select(l => l.ToDto()).ToList(), draft.Totals(), draft.EvaluateGuardrails(rules).ToDto());
    }

    public async Task<QuoteDetailDto> HandleAsync(SubmitQuoteCommand request, CancellationToken cancellationToken)
    {
        var quote = await LoadForUpdateAsync(request.Id, cancellationToken);
        if (!quote.IsEditable)
        {
            throw new BusinessRuleException("quote_locked", $"A quote that is {quote.Status} can't be submitted.");
        }

        if (quote.Lines.Count == 0)
        {
            throw new BusinessRuleException("quote_empty", "Add at least one line item before submitting.");
        }

        var guardrails = quote.EvaluateGuardrails(await db.DiscountRules.AsNoTracking().ToListAsync(cancellationToken));
        if (guardrails.IsBlocked)
        {
            throw new BusinessRuleException("quote_blocked", string.Join(" ", guardrails.Violations.Select(v => v.Message)));
        }

        var now = clock.GetUtcNow();
        quote.Approvals.Clear();
        quote.SubmittedAt = now;

        if (!guardrails.NeedsApproval)
        {
            quote.Status = QuoteStatus.Approved;
            quote.ApprovedAt = now;
            LogOnDeal(quote, $"{quote.DisplayNumber} v{quote.Version} approved automatically (within discount guardrails)");
            await db.SaveChangesAsync(cancellationToken);
            return await reader.GetAsync(quote.Id, cancellationToken);
        }

        var firstStep = guardrails.RequiredApprovals.Min(a => a.Step);
        foreach (var required in guardrails.RequiredApprovals)
        {
            quote.Approvals.Add(new QuoteApproval
            {
                Step = required.Step,
                ApproverRole = required.ApproverRole,
                Reason = string.Join("; ", required.Reasons),
                Status = required.Step == firstStep ? ApprovalStatus.Pending : ApprovalStatus.Waiting,
            });
        }

        quote.Status = QuoteStatus.PendingApproval;
        LogOnDeal(quote, $"{quote.DisplayNumber} v{quote.Version} submitted for approval",
            string.Join("\n", guardrails.RequiredApprovals.Select(a => $"Step {a.Step}: {a.ApproverRole} — {string.Join("; ", a.Reasons)}")));
        await db.SaveChangesAsync(cancellationToken);

        foreach (var approval in quote.Approvals.Where(a => a.Status == ApprovalStatus.Pending))
        {
            await notifier.ApprovalRequestedAsync(quote, approval, user.DisplayName ?? "A sales rep", cancellationToken);
        }

        return await reader.GetAsync(quote.Id, cancellationToken);
    }

    public async Task<QuoteDetailDto> HandleAsync(DecideApprovalCommand request, CancellationToken cancellationToken)
    {
        var quote = await LoadForUpdateAsync(request.QuoteId, cancellationToken);
        if (quote.Status != QuoteStatus.PendingApproval)
        {
            throw new BusinessRuleException("not_pending", "This quote isn't waiting for approval.");
        }

        var approval = quote.Approvals.SingleOrDefault(a => a.Id == request.ApprovalId)
                       ?? throw new NotFoundException("Approval", request.ApprovalId);
        if (approval.Status != ApprovalStatus.Pending)
        {
            throw new BusinessRuleException("approval_not_active", "This approval step isn't active.");
        }

        if (!user.CanDecide(approval))
        {
            throw new ForbiddenException($"This step needs {approval.ApproverRole} approval.");
        }

        var now = clock.GetUtcNow();
        approval.Status = request.Approve ? ApprovalStatus.Approved : ApprovalStatus.Rejected;
        approval.DecidedById = user.UserId;
        approval.DecidedByName = user.DisplayName ?? user.Email;
        approval.DecidedAt = now;
        approval.Comment = Clean(request.Comment);

        var nextStepApprovals = new List<QuoteApproval>();
        var fullyApproved = false;
        if (!request.Approve)
        {
            quote.Status = QuoteStatus.Rejected;
            foreach (var other in quote.Approvals.Where(a => a.Status is ApprovalStatus.Pending or ApprovalStatus.Waiting))
            {
                other.Status = ApprovalStatus.Cancelled;
            }
        }
        else if (quote.Approvals.Where(a => a.Step == approval.Step).All(a => a.Status == ApprovalStatus.Approved))
        {
            var waiting = quote.Approvals.Where(a => a.Status == ApprovalStatus.Waiting).ToList();
            if (waiting.Count == 0)
            {
                quote.Status = QuoteStatus.Approved;
                quote.ApprovedAt = now;
                fullyApproved = true;
            }
            else
            {
                var nextStep = waiting.Min(a => a.Step);
                nextStepApprovals = waiting.Where(a => a.Step == nextStep).ToList();
                nextStepApprovals.ForEach(a => a.Status = ApprovalStatus.Pending);
            }
        }

        LogOnDeal(quote,
            $"{approval.ApproverRole} {(request.Approve ? "approved" : "rejected")} {quote.DisplayNumber} v{quote.Version}",
            approval.Comment);
        await db.SaveChangesAsync(cancellationToken);

        await notifier.DecisionAsync(quote, approval, request.Approve, fullyApproved, cancellationToken);
        foreach (var next in nextStepApprovals)
        {
            await notifier.ApprovalRequestedAsync(quote, next, user.DisplayName ?? "An approver", cancellationToken);
        }

        return await reader.GetAsync(quote.Id, cancellationToken);
    }

    public async Task<QuoteDetailDto> HandleAsync(SendQuoteCommand request, CancellationToken cancellationToken)
    {
        var quote = await db.Quotes
                        .Include(q => q.Lines)
                        .Include(q => q.Contact)
                        .Include(q => q.Deal)
                        .SingleOrDefaultAsync(q => q.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Quote", request.Id);

        var guardrails = quote.EvaluateGuardrails(await db.DiscountRules.AsNoTracking().ToListAsync(cancellationToken));
        if (QuoteRules.SendBlockedReason(quote, guardrails, user.IsSales(), Today) is { } reason)
        {
            throw new BusinessRuleException("quote_not_sendable", reason);
        }

        var now = clock.GetUtcNow();
        if (quote.Status is QuoteStatus.Draft or QuoteStatus.Rejected)
        {
            // Within guardrails: no approval needed, so sending approves it implicitly.
            quote.SubmittedAt ??= now;
            quote.ApprovedAt = now;
        }

        var resend = quote.Status == QuoteStatus.Sent;
        quote.PublicToken ??= Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        quote.PublicTokenExpiresAt = new DateTimeOffset(quote.ValidUntil.ToDateTime(new TimeOnly(23, 59, 59)), TimeSpan.Zero);
        quote.Status = QuoteStatus.Sent;
        quote.SentAt = now;

        var contact = quote.Contact!;
        LogOnDeal(quote, $"{quote.DisplayNumber} v{quote.Version} {(resend ? "re-sent" : "sent")} to {contact.FirstName} {contact.LastName}",
            $"Email: {contact.Email}");

        // Sending a quote moves early-stage deals to Proposal.
        if (quote.Deal!.Stage is DealStage.Qualification or DealStage.Discovery)
        {
            var previous = quote.Deal.MoveTo(DealStage.Proposal, now);
            db.Activities.Add(ActivityFactory.System(user, now, ActivityKind.StageChange,
                $"Stage changed: {previous!.Value.Label()} → {DealStage.Proposal.Label()}", quote.CompanyId, dealId: quote.DealId,
                body: $"Quote {quote.DisplayNumber} sent"));
        }

        await db.SaveChangesAsync(cancellationToken);

        var delivered = await notifier.QuoteSentAsync(quote, contact.Email!, $"{contact.FirstName} {contact.LastName}",
            user.DisplayName ?? "Your account team", urls.PublicQuote(quote.PublicToken), cancellationToken, request.CoverNote);
        await webhooks.PublishAsync(Domain.Integrations.WebhookEvents.QuoteSent, new
        {
            quoteId = quote.Id, number = quote.DisplayNumber, quote.Version, quote.DealId, quote.CompanyId, quote.Total, quote.Currency,
            validUntil = quote.ValidUntil, sentAt = quote.SentAt,
        }, cancellationToken);
        if (!delivered)
        {
            LogOnDeal(quote, $"Email for {quote.DisplayNumber} could not be delivered", "Share the quote link manually or try sending again.");
            await db.SaveChangesAsync(cancellationToken);
        }

        return await reader.GetAsync(quote.Id, cancellationToken);
    }

    public async Task<QuoteDetailDto> HandleAsync(ReviseQuoteCommand request, CancellationToken cancellationToken)
    {
        var source = await LoadForUpdateAsync(request.Id, cancellationToken);
        if (await db.Quotes.AnyAsync(q => q.Number == source.Number && q.Version > source.Version, cancellationToken))
        {
            throw new BusinessRuleException("not_latest", "Only the latest version can be revised.");
        }

        if (!source.IsRevisable)
        {
            throw new BusinessRuleException("not_revisable", source.Status switch
            {
                QuoteStatus.Draft => "Drafts can be edited directly.",
                QuoteStatus.Accepted => "Accepted quotes can't be revised; create a new quote for changes.",
                _ => $"A quote that is {source.Status} can't be revised.",
            });
        }

        foreach (var approval in source.Approvals.Where(a => a.Status is ApprovalStatus.Pending or ApprovalStatus.Waiting))
        {
            approval.Status = ApprovalStatus.Cancelled;
        }

        source.Status = QuoteStatus.Superseded;
        source.PublicToken = null;
        source.PublicTokenExpiresAt = null;

        var next = new Quote
        {
            Number = source.Number,
            Version = source.Version + 1,
            Title = source.Title,
            DealId = source.DealId,
            CompanyId = source.CompanyId,
            ContactId = source.ContactId,
            OwnerId = source.OwnerId,
            PriceBookId = source.PriceBookId,
            TemplateId = source.TemplateId,
            Currency = source.Currency,
            ValidUntil = source.ValidUntil >= Today ? source.ValidUntil : Today.AddDays(30),
            Terms = source.Terms,
            Notes = source.Notes,
        };
        next.ReplaceLines(source.Lines.OrderBy(l => l.SortOrder).Select(l => l.CopyForNewVersion()));
        db.Quotes.Add(next);
        LogOnDeal(source, $"{source.DisplayNumber} revised: v{source.Version} → v{next.Version}",
            "The previous version's public link no longer works.");
        await db.SaveChangesAsync(cancellationToken);
        return await reader.GetAsync(next.Id, cancellationToken);
    }

    public async Task<bool> HandleAsync(DeleteQuoteCommand request, CancellationToken cancellationToken)
    {
        var quote = await db.Quotes.SingleOrDefaultAsync(q => q.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Quote", request.Id);
        if (quote.Status != QuoteStatus.Draft || quote.Version != 1)
        {
            throw new BusinessRuleException("quote_not_deletable", "Only first-version drafts can be deleted. Revise or leave other quotes for the audit trail.");
        }

        db.Quotes.Remove(quote);
        LogOnDeal(quote, $"Draft {quote.DisplayNumber} deleted");
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<Quote> LoadForUpdateAsync(Guid id, CancellationToken ct) =>
        await db.Quotes
            .Include(q => q.Lines)
            .Include(q => q.Approvals)
            .SingleOrDefaultAsync(q => q.Id == id, ct)
        ?? throw new NotFoundException("Quote", id);

    private async Task EnsureContactAsync(Guid? contactId, Guid companyId, CancellationToken ct)
    {
        if (contactId is { } id && !await db.Contacts.AnyAsync(c => c.Id == id && c.CompanyId == companyId, ct))
        {
            throw new BusinessRuleException("contact_company_mismatch", "The recipient must be a contact at the quote's company.");
        }
    }

    private void LogOnDeal(Quote quote, string subject, string? body = null) =>
        db.Activities.Add(ActivityFactory.System(user, clock.GetUtcNow(), ActivityKind.System, subject, quote.CompanyId, dealId: quote.DealId, body: body));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
