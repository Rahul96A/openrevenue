using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Application.Features.Quotes;

/// <summary>Business rules about what can happen to a quote next. Shared by the read model and the send command.</summary>
internal static class QuoteRules
{
    public static string? SendBlockedReason(Quote quote, GuardrailResult guardrails, bool isSales, DateOnly today)
    {
        if (!isSales) return "Only sales users can send quotes.";
        if (quote.Lines.Count == 0) return "Add at least one line item.";
        if (guardrails.IsBlocked) return "Resolve the guardrail violations first.";
        if (quote.ValidUntil < today) return "Set a valid-until date in the future.";
        if (string.IsNullOrWhiteSpace(quote.Contact?.Email)) return "Choose a recipient contact with an email address.";

        return quote.Status switch
        {
            QuoteStatus.Approved or QuoteStatus.Sent => null,
            QuoteStatus.Draft or QuoteStatus.Rejected when !guardrails.NeedsApproval => null,
            QuoteStatus.Draft or QuoteStatus.Rejected => "Submit for approval first — this quote exceeds a discount guardrail.",
            QuoteStatus.PendingApproval => "Waiting for approval.",
            _ => $"A quote that is {quote.Status} can't be sent.",
        };
    }
}

/// <summary>Builds the full quote read model, including the actions the current user may take.</summary>
public sealed class QuoteReader(IAppDbContext db, ICurrentUser user, IUserDirectory users, IAppUrls urls, TimeProvider clock)
{
    public async Task<QuoteDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var quote = await db.Quotes.AsNoTracking()
                        .Include(q => q.Lines.OrderBy(l => l.SortOrder))
                        .Include(q => q.Approvals.OrderBy(a => a.Step))
                        .Include(q => q.Deal)
                        .Include(q => q.Company)
                        .Include(q => q.Contact)
                        .Include(q => q.PriceBook)
                        .SingleOrDefaultAsync(q => q.Id == id, ct)
                    ?? throw new NotFoundException("Quote", id);

        var rules = await db.DiscountRules.AsNoTracking().ToListAsync(ct);
        var guardrails = quote.EvaluateGuardrails(rules);

        var versions = await db.Quotes.AsNoTracking()
            .Where(q => q.Number == quote.Number)
            .OrderBy(q => q.Version)
            .Select(q => new QuoteVersionDto(q.Id, q.Version, q.Status, q.Total, q.CreatedAt))
            .ToListAsync(ct);
        var isLatest = versions.Count == 0 || versions[^1].Id == quote.Id;

        var owners = await users.GetManyAsync([quote.OwnerId], ct);
        var isSales = user.IsSales();
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        var canEdit = isSales && quote.IsEditable;
        var sendBlocked = QuoteRules.SendBlockedReason(quote, guardrails, isSales, today);

        var actions = new QuoteActionsDto(
            CanEdit: canEdit,
            CanSubmit: canEdit && quote.Lines.Count > 0 && !guardrails.IsBlocked,
            CanSend: sendBlocked is null,
            CanRevise: isSales && isLatest && quote.IsRevisable,
            CanDelete: isSales && quote.Status == QuoteStatus.Draft && quote.Version == 1,
            SendBlockedReason: sendBlocked);

        var acceptance = quote.Status == QuoteStatus.Accepted
            ? await (
                    from s in db.Signatures.AsNoTracking()
                    where s.QuoteId == quote.Id
                    join c in db.Contracts on s.Id equals c.SignatureId into contracts
                    from c in contracts.DefaultIfEmpty()
                    select new QuoteAcceptanceDto(s.SignerName, s.SignerEmail, s.SignedAt, c == null ? null : c.Id, c == null ? null : c.Number))
                .FirstOrDefaultAsync(ct)
            : null;

        var summary = new QuoteSummaryDto(
            quote.Id, quote.Number, quote.Version, quote.Title, quote.Status, quote.DealId, quote.Deal!.Name,
            quote.CompanyId, quote.Company!.Name, quote.OwnerId,
            quote.OwnerId is { } oid && owners.TryGetValue(oid, out var owner) ? owner.DisplayName : null,
            quote.Currency, quote.Total, quote.MaxDiscountPercent, quote.ValidUntil, quote.CreatedAt, quote.SentAt);

        return new QuoteDetailDto(
            summary,
            quote.ContactId,
            quote.Contact is null ? null : $"{quote.Contact.FirstName} {quote.Contact.LastName}",
            quote.Contact?.Email,
            quote.PriceBookId,
            quote.PriceBook!.Name,
            quote.TemplateId,
            quote.Terms,
            quote.Notes,
            quote.Totals(),
            quote.Lines.Select(l => l.ToDto()).ToList(),
            guardrails.ToDto(),
            quote.Approvals.Select(a => new QuoteApprovalDto(
                a.Id, a.Step, a.ApproverRole, a.Reason, a.Status, a.DecidedByName, a.DecidedAt, a.Comment, user.CanDecide(a))).ToList(),
            versions,
            actions,
            quote.PublicToken is { } token ? urls.PublicQuote(token) : null,
            quote.PublicTokenExpiresAt,
            quote.SubmittedAt,
            quote.ApprovedAt,
            quote.AcceptedAt,
            quote.UpdatedAt,
            acceptance,
            quote.DeclineReason,
            quote.ViewedAt);
    }
}
