using System.Net;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Ai;

// ---- DTOs ------------------------------------------------------------------------------------------------------

public sealed record AiMessageDto(Guid Id, string Role, string Content, IReadOnlyList<ToolCallRecord> Tools, IReadOnlyList<AgentAttachment> Attachments, DateTimeOffset CreatedAt);

public sealed record AiConversationDto(Guid Id, AgentKind Agent, string Title, IReadOnlyList<AiMessageDto> Messages);

public sealed record ChatRequest(string Message, Guid? ConversationId, Guid? DealId);

public sealed record CollectionDraftDto(
    Guid Id, Guid InvoiceId, int InvoiceNumber, Guid CompanyId, string CompanyName, string ToEmail, string? ToName,
    string Subject, string Body, DunningTone Tone, int DaysOverdue, decimal AmountDue, string Currency, decimal RiskFactor,
    decimal PriorityScore, string Reasoning, CollectionDraftStatus Status, bool EditedByReviewer, string? ReviewedByName,
    DateTimeOffset? ReviewedAt, DateTimeOffset CreatedAt);

public sealed record CollectionDraftInput(string Subject, string Body);

public sealed record AccountSignalDto(
    Guid Id, Guid CompanyId, string CompanyName, Guid? ContractId, string? OwnerName, IReadOnlyList<string> Kinds,
    string Brief, string NextAction, int Score, DateTimeOffset GeneratedAt);

public sealed record SemanticNoteDto(Guid ActivityId, string Title, string Snippet, double Similarity, Guid? CompanyId, string? CompanyName, Guid? DealId, string? DealName);

public sealed record KnowledgeArticleDto(Guid Id, string Title, string Body, string Category, bool IsPublished);

public sealed record KnowledgeArticleInput(string Title, string Body, string Category, bool IsPublished);

// ---- Requests --------------------------------------------------------------------------------------------------

public sealed record GetAiBudgetQuery : IRequest<AiBudgetStatus>;
public sealed record GetLatestConversationQuery(AgentKind Agent, string? SubjectKey = null) : IRequest<AiConversationDto?>;
public sealed record CreateQuoteFromProposalCommand(CreateDraftFromProposalRequest Request) : IRequest<QuoteDetailDto>;
public sealed record ListCollectionDraftsQuery(CollectionDraftStatus? Status) : IRequest<IReadOnlyList<CollectionDraftDto>>;
public sealed record SendCollectionDraftCommand(Guid Id, CollectionDraftInput Input) : IRequest<CollectionDraftDto>;
public sealed record DismissCollectionDraftCommand(Guid Id) : IRequest<CollectionDraftDto>;
public sealed record RunCollectionsCommand(int MaxDrafts = 8) : IRequest<CollectionsRunSummary>;
public sealed record ListAccountSignalsQuery(Guid? CompanyId) : IRequest<IReadOnlyList<AccountSignalDto>>;
public sealed record DismissAccountSignalCommand(Guid Id) : IRequest<bool>;
public sealed record RunRenewalSignalsCommand(int MaxBriefs = 12) : IRequest<SignalsRunSummary>;
public sealed record SemanticNoteSearchQuery(string Query) : IRequest<IReadOnlyList<SemanticNoteDto>>;
public sealed record IndexKnowledgeCommand : IRequest<int>;
public sealed record ListKnowledgeArticlesQuery : IRequest<IReadOnlyList<KnowledgeArticleDto>>;
public sealed record SaveKnowledgeArticleCommand(Guid? Id, KnowledgeArticleInput Input) : IRequest<KnowledgeArticleDto>;
public sealed record EmailPortalInvoiceCommand(Guid InvoiceId) : IRequest<bool>;

public sealed class ChatRequestValidator : AbstractValidator<ChatRequest>
{
    public ChatRequestValidator() => RuleFor(x => x.Message).NotEmpty().MaximumLength(2000);
}

public sealed class SendCollectionDraftCommandValidator : AbstractValidator<SendCollectionDraftCommand>
{
    public SendCollectionDraftCommandValidator()
    {
        RuleFor(x => x.Input.Subject).NotEmpty().MaximumLength(300);
        RuleFor(x => x.Input.Body).NotEmpty().MaximumLength(8000);
    }
}

public sealed class SemanticNoteSearchQueryValidator : AbstractValidator<SemanticNoteSearchQuery>
{
    public SemanticNoteSearchQueryValidator() => RuleFor(x => x.Query).NotEmpty().MinimumLength(3).MaximumLength(300);
}

public sealed class SaveKnowledgeArticleCommandValidator : AbstractValidator<SaveKnowledgeArticleCommand>
{
    public SaveKnowledgeArticleCommandValidator()
    {
        RuleFor(x => x.Input.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Input.Body).NotEmpty().MaximumLength(8000);
        RuleFor(x => x.Input.Category).NotEmpty().MaximumLength(60);
    }
}

public sealed class CreateQuoteFromProposalCommandValidator : AbstractValidator<CreateQuoteFromProposalCommand>
{
    public CreateQuoteFromProposalCommandValidator()
    {
        RuleFor(x => x.Request.Lines).NotEmpty().Must(l => l.Count <= 50);
        RuleForEach(x => x.Request.Lines).ChildRules(l =>
        {
            l.RuleFor(x => x.Quantity).InclusiveBetween(1, 100_000);
            l.RuleFor(x => x.DiscountPercent).InclusiveBetween(0, 100);
        });
    }
}

// ---- Handlers --------------------------------------------------------------------------------------------------

internal sealed class AiHandlers(
    IAppDbContext db, ICurrentUser user, IAiBudget budget, QuoteCopilotAgent copilot, CollectionsAgent collections,
    RenewalSignalsAgent signals, KnowledgeService knowledge, PaymentLinkService links, IEmailSender email, IAppUrls urls,
    IUserDirectory users, TimeProvider clock) :
    IRequestHandler<GetAiBudgetQuery, AiBudgetStatus>,
    IRequestHandler<GetLatestConversationQuery, AiConversationDto?>,
    IRequestHandler<CreateQuoteFromProposalCommand, QuoteDetailDto>,
    IRequestHandler<ListCollectionDraftsQuery, IReadOnlyList<CollectionDraftDto>>,
    IRequestHandler<SendCollectionDraftCommand, CollectionDraftDto>,
    IRequestHandler<DismissCollectionDraftCommand, CollectionDraftDto>,
    IRequestHandler<RunCollectionsCommand, CollectionsRunSummary>,
    IRequestHandler<ListAccountSignalsQuery, IReadOnlyList<AccountSignalDto>>,
    IRequestHandler<DismissAccountSignalCommand, bool>,
    IRequestHandler<RunRenewalSignalsCommand, SignalsRunSummary>,
    IRequestHandler<SemanticNoteSearchQuery, IReadOnlyList<SemanticNoteDto>>,
    IRequestHandler<IndexKnowledgeCommand, int>,
    IRequestHandler<ListKnowledgeArticlesQuery, IReadOnlyList<KnowledgeArticleDto>>,
    IRequestHandler<SaveKnowledgeArticleCommand, KnowledgeArticleDto>,
    IRequestHandler<EmailPortalInvoiceCommand, bool>
{
    private string Actor => user.DisplayName ?? user.Email ?? "Someone";

    public Task<AiBudgetStatus> HandleAsync(GetAiBudgetQuery request, CancellationToken cancellationToken) => budget.GetStatusAsync(cancellationToken);

    public async Task<AiConversationDto?> HandleAsync(GetLatestConversationQuery request, CancellationToken cancellationToken)
    {
        var userId = user.UserId;
        var conversation = await db.AiConversations.AsNoTracking()
            .Where(c => c.Agent == request.Agent && c.UserId == userId && c.SubjectKey == request.SubjectKey)
            .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (conversation is null) return null;

        var messages = await db.AiMessages.AsNoTracking().Where(m => m.ConversationId == conversation.Id)
            .OrderByDescending(m => m.CreatedAt).Take(30).ToListAsync(cancellationToken);
        return new AiConversationDto(conversation.Id, conversation.Agent, conversation.Title, messages.OrderBy(m => m.CreatedAt).Select(ToDto).ToList());
    }

    public static AiMessageDto ToDto(AiMessage m) => new(
        m.Id, m.Role, m.Content,
        m.ToolCallsJson is null ? [] : JsonSerializer.Deserialize<List<ToolCallRecord>>(m.ToolCallsJson, AgentLabels.Json) ?? [],
        m.AttachmentJson is null ? [] : JsonSerializer.Deserialize<List<AgentAttachment>>(m.AttachmentJson, AgentLabels.Json) ?? [],
        m.CreatedAt);

    public Task<QuoteDetailDto> HandleAsync(CreateQuoteFromProposalCommand request, CancellationToken cancellationToken) =>
        copilot.CreateDraftAsync(request.Request, cancellationToken);

    public async Task<IReadOnlyList<CollectionDraftDto>> HandleAsync(ListCollectionDraftsQuery request, CancellationToken cancellationToken)
    {
        var query = db.CollectionDrafts.AsNoTracking().AsQueryable();
        query = request.Status is { } status ? query.Where(d => d.Status == status) : query;
        var drafts = await query.OrderBy(d => d.Status).ThenByDescending(d => d.PriorityScore).ThenByDescending(d => d.ReviewedAt).Take(100).ToListAsync(cancellationToken);
        return await MapAsync(drafts, cancellationToken);
    }

    public async Task<CollectionDraftDto> HandleAsync(SendCollectionDraftCommand request, CancellationToken cancellationToken)
    {
        var draft = await PendingDraftAsync(request.Id, cancellationToken);
        var invoice = await db.Invoices.Include(i => i.Company).SingleAsync(i => i.Id == draft.InvoiceId, cancellationToken);
        var now = clock.GetUtcNow();
        var subject = request.Input.Subject.Trim();
        var body = request.Input.Body.Trim();
        draft.EditedByReviewer = subject != draft.Subject || body != draft.Body;
        draft.Subject = subject;
        draft.Body = body;

        // A fresh payment link for the current balance replaces the placeholder (if the invoice is still unpaid).
        var link = invoice.AmountDue > 0 ? (await links.GetOrCreateAsync(invoice.Id, Actor, $"/portal/invoices/{invoice.Id}", cancellationToken)).Url : urls.App($"/portal/invoices/{invoice.Id}");
        var text = body.Replace(CollectionsRules.PaymentLinkPlaceholder, link);
        var html = string.Join("", WebUtility.HtmlEncode(text).Split('\n').Select(line => $"<p style=\"margin:0 0 10px\">{line}</p>"))
            .Replace(WebUtility.HtmlEncode(link), $"<a href=\"{WebUtility.HtmlEncode(link)}\">{WebUtility.HtmlEncode(link)}</a>");
        var delivered = await email.SendAsync(new EmailMessage(draft.ToEmail, draft.ToName, subject, html, text), cancellationToken);
        if (!delivered)
        {
            throw new BusinessRuleException("email_failed", "The email could not be sent. Check the mail server and try again.");
        }

        draft.Status = CollectionDraftStatus.Sent;
        draft.ReviewedById = user.UserId;
        draft.ReviewedByName = Actor;
        draft.ReviewedAt = now;
        invoice.LastReminderAt = now;
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.Email,
            Subject = $"Payment reminder ({draft.Tone.ToString().ToLowerInvariant()}) sent for {invoice.DisplayNumber}",
            Body = $"To {draft.ToEmail}. AI-drafted by the Collections Agent, {(draft.EditedByReviewer ? "edited and " : "")}approved by {Actor}.",
            CompanyId = invoice.CompanyId,
            ActorId = user.UserId,
            ActorName = Actor,
            OccurredAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        return (await MapAsync([draft], cancellationToken))[0];
    }

    public async Task<CollectionDraftDto> HandleAsync(DismissCollectionDraftCommand request, CancellationToken cancellationToken)
    {
        var draft = await PendingDraftAsync(request.Id, cancellationToken);
        draft.Status = CollectionDraftStatus.Dismissed;
        draft.ReviewedById = user.UserId;
        draft.ReviewedByName = Actor;
        draft.ReviewedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return (await MapAsync([draft], cancellationToken))[0];
    }

    public Task<CollectionsRunSummary> HandleAsync(RunCollectionsCommand request, CancellationToken cancellationToken) =>
        collections.RunAsync(request.MaxDrafts, cancellationToken);

    public async Task<IReadOnlyList<AccountSignalDto>> HandleAsync(ListAccountSignalsQuery request, CancellationToken cancellationToken)
    {
        var query = db.AccountSignals.AsNoTracking().Where(s => s.Status == AccountSignalStatus.Open);
        if (request.CompanyId is { } companyId) query = query.Where(s => s.CompanyId == companyId);
        var rows = await query.OrderByDescending(s => s.Score).Take(30)
            .Join(db.Companies, s => s.CompanyId, c => c.Id, (s, c) => new { s, c.Name })
            .ToListAsync(cancellationToken);
        var owners = await users.GetManyAsync(rows.Select(r => r.s.OwnerId), cancellationToken);
        return rows.Select(r => new AccountSignalDto(
            r.s.Id, r.s.CompanyId, r.Name, r.s.ContractId, r.s.OwnerId is { } o && owners.TryGetValue(o, out var u) ? u.DisplayName : null,
            Enum.GetValues<AccountSignalKind>().Where(k => k != AccountSignalKind.None && r.s.Kinds.HasFlag(k)).Select(k => k.ToString()).ToList(),
            r.s.Brief, r.s.NextAction, r.s.Score, r.s.GeneratedAt)).ToList();
    }

    public async Task<bool> HandleAsync(DismissAccountSignalCommand request, CancellationToken cancellationToken)
    {
        var signal = await db.AccountSignals.SingleOrDefaultAsync(s => s.Id == request.Id, cancellationToken) ?? throw new NotFoundException("Signal", request.Id);
        signal.Status = AccountSignalStatus.Dismissed;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public Task<SignalsRunSummary> HandleAsync(RunRenewalSignalsCommand request, CancellationToken cancellationToken) =>
        signals.RunAsync(request.MaxBriefs, cancellationToken);

    public async Task<IReadOnlyList<SemanticNoteDto>> HandleAsync(SemanticNoteSearchQuery request, CancellationToken cancellationToken)
    {
        var matches = await knowledge.SearchAsync(KnowledgeSource.Note, request.Query.Trim(), 8, AgentKind.Embeddings, cancellationToken);
        var companyIds = matches.Where(m => m.CompanyId != null).Select(m => m.CompanyId!.Value).Distinct().ToList();
        var dealIds = matches.Where(m => m.DealId != null).Select(m => m.DealId!.Value).Distinct().ToList();
        var companies = await db.Companies.AsNoTracking().Where(c => companyIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);
        var deals = await db.Deals.AsNoTracking().Where(d => dealIds.Contains(d.Id)).ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);
        return matches.Where(m => m.Similarity > 0.2).Select(m => new SemanticNoteDto(
            m.SourceId, m.Title, m.Content.Length > 220 ? m.Content[..217] + "…" : m.Content, Math.Round(m.Similarity, 3),
            m.CompanyId, m.CompanyId is { } c ? companies.GetValueOrDefault(c) : null, m.DealId, m.DealId is { } d ? deals.GetValueOrDefault(d) : null)).ToList();
    }

    public async Task<int> HandleAsync(IndexKnowledgeCommand request, CancellationToken cancellationToken) =>
        await knowledge.IndexArticlesAsync(cancellationToken) + await knowledge.IndexNotesAsync(500, cancellationToken);

    public async Task<IReadOnlyList<KnowledgeArticleDto>> HandleAsync(ListKnowledgeArticlesQuery request, CancellationToken cancellationToken) =>
        await db.KnowledgeArticles.AsNoTracking().OrderBy(a => a.Category).ThenBy(a => a.Title)
            .Select(a => new KnowledgeArticleDto(a.Id, a.Title, a.Body, a.Category, a.IsPublished)).ToListAsync(cancellationToken);

    public async Task<KnowledgeArticleDto> HandleAsync(SaveKnowledgeArticleCommand request, CancellationToken cancellationToken)
    {
        var article = request.Id is { } id
            ? await db.KnowledgeArticles.SingleOrDefaultAsync(a => a.Id == id, cancellationToken) ?? throw new NotFoundException("Article", id)
            : null;
        if (article is null)
        {
            article = new KnowledgeArticle { Title = "", Body = "" };
            db.KnowledgeArticles.Add(article);
        }

        article.Title = request.Input.Title.Trim();
        article.Body = request.Input.Body.Trim();
        article.Category = request.Input.Category.Trim();
        article.IsPublished = request.Input.IsPublished;
        await db.SaveChangesAsync(cancellationToken);
        await knowledge.IndexArticlesAsync(cancellationToken);
        return new KnowledgeArticleDto(article.Id, article.Title, article.Body, article.Category, article.IsPublished);
    }

    public async Task<bool> HandleAsync(EmailPortalInvoiceCommand request, CancellationToken cancellationToken)
    {
        var companyId = user.CompanyId ?? throw new ForbiddenException("Your account isn't linked to a customer company.");
        var to = user.Email ?? throw new ForbiddenException("Your account has no email address.");
        var invoice = await db.Invoices.AsNoTracking().SingleOrDefaultAsync(i => i.Id == request.InvoiceId && i.CompanyId == companyId && i.Status != InvoiceStatus.Draft, cancellationToken)
                      ?? throw new NotFoundException("Invoice", request.InvoiceId);
        var tenant = await db.Tenants.AsNoTracking().Select(t => t.Name).FirstAsync(cancellationToken);
        var link = urls.App($"/portal/invoices/{invoice.Id}");
        return await email.SendAsync(new EmailMessage(to, user.DisplayName,
            $"Invoice {invoice.DisplayNumber} from {tenant}",
            $"<p>Here is invoice <strong>{invoice.DisplayNumber}</strong> ({invoice.Total:N2} {invoice.Currency}, issued {invoice.IssueDate:MMM d, yyyy}).</p><p><a href=\"{link}\">View or download it in your portal</a></p>",
            $"Invoice {invoice.DisplayNumber}: {invoice.Total:N2} {invoice.Currency}, issued {invoice.IssueDate:yyyy-MM-dd}.\n{link}"), cancellationToken);
    }

    private async Task<CollectionDraft> PendingDraftAsync(Guid id, CancellationToken ct)
    {
        var draft = await db.CollectionDrafts.SingleOrDefaultAsync(d => d.Id == id, ct) ?? throw new NotFoundException("Draft", id);
        return draft.Status == CollectionDraftStatus.Pending ? draft : throw new BusinessRuleException("draft_closed", $"This draft was already {draft.Status.ToString().ToLowerInvariant()}.");
    }

    private async Task<List<CollectionDraftDto>> MapAsync(IReadOnlyList<CollectionDraft> drafts, CancellationToken ct)
    {
        var invoiceIds = drafts.Select(d => d.InvoiceId).ToList();
        var invoices = await db.Invoices.AsNoTracking().Where(i => invoiceIds.Contains(i.Id))
            .Select(i => new { i.Id, i.Number, i.Currency, Company = i.Company!.Name }).ToDictionaryAsync(i => i.Id, ct);
        return drafts.Select(d =>
        {
            var i = invoices[d.InvoiceId];
            return new CollectionDraftDto(d.Id, d.InvoiceId, i.Number, d.CompanyId, i.Company, d.ToEmail, d.ToName, d.Subject, d.Body, d.Tone, d.DaysOverdue,
                d.AmountDue, i.Currency, d.RiskFactor, d.PriorityScore, d.Reasoning, d.Status, d.EditedByReviewer, d.ReviewedByName, d.ReviewedAt, d.CreatedAt);
        }).ToList();
    }
}
