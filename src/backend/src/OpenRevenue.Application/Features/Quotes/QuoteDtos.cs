using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Application.Features.Quotes;

public sealed record QuoteSummaryDto(
    Guid Id,
    int Number,
    int Version,
    string Title,
    QuoteStatus Status,
    Guid DealId,
    string DealName,
    Guid CompanyId,
    string CompanyName,
    Guid? OwnerId,
    string? OwnerName,
    string Currency,
    decimal Total,
    decimal MaxDiscountPercent,
    DateOnly ValidUntil,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SentAt)
{
    public string DisplayNumber => $"Q-{Number}";
}

public sealed record QuoteLineDto(
    Guid Id,
    Guid ProductId,
    string Sku,
    string Name,
    string? Description,
    ProductType ProductType,
    BillingPeriod? BillingPeriod,
    string Unit,
    PricingModel PricingModel,
    int Quantity,
    decimal ListUnitPrice,
    decimal ListAmount,
    decimal DiscountPercent,
    decimal NetAmount,
    decimal AnnualizedNetAmount);

public sealed record QuoteTotalsDto(
    decimal ListTotal,
    decimal DiscountTotal,
    decimal RecurringAnnualTotal,
    decimal OneTimeTotal,
    decimal Total,
    decimal MaxDiscountPercent);

public sealed record GuardrailViolationDto(string RuleName, string Message);

public sealed record RequiredApprovalDto(int Step, string ApproverRole, IReadOnlyList<string> Reasons);

public sealed record GuardrailEvaluationDto(
    IReadOnlyList<GuardrailViolationDto> Violations,
    IReadOnlyList<RequiredApprovalDto> RequiredApprovals)
{
    public bool IsBlocked => Violations.Count > 0;
    public bool NeedsApproval => RequiredApprovals.Count > 0;
}

public sealed record QuoteApprovalDto(
    Guid Id,
    int Step,
    string ApproverRole,
    string Reason,
    ApprovalStatus Status,
    string? DecidedByName,
    DateTimeOffset? DecidedAt,
    string? Comment,
    bool CanDecide);

public sealed record QuoteVersionDto(Guid Id, int Version, QuoteStatus Status, decimal Total, DateTimeOffset CreatedAt);

/// <summary>What the signed-in user may do with this quote right now.</summary>
public sealed record QuoteActionsDto(bool CanEdit, bool CanSubmit, bool CanSend, bool CanRevise, bool CanDelete, string? SendBlockedReason);

public sealed record QuoteDetailDto(
    QuoteSummaryDto Summary,
    Guid? ContactId,
    string? ContactName,
    string? ContactEmail,
    Guid PriceBookId,
    string PriceBookName,
    Guid? TemplateId,
    string? Terms,
    string? Notes,
    QuoteTotalsDto Totals,
    IReadOnlyList<QuoteLineDto> Lines,
    GuardrailEvaluationDto Guardrails,
    IReadOnlyList<QuoteApprovalDto> Approvals,
    IReadOnlyList<QuoteVersionDto> Versions,
    QuoteActionsDto Actions,
    string? PublicUrl,
    DateTimeOffset? PublicUrlExpiresAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? ApprovedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset? UpdatedAt,
    QuoteAcceptanceDto? Acceptance,
    string? DeclineReason,
    DateTimeOffset? ViewedAt);

/// <summary>Who signed an accepted quote, and the contract it created.</summary>
public sealed record QuoteAcceptanceDto(string SignerName, string SignerEmail, DateTimeOffset SignedAt, Guid? ContractId, int? ContractNumber);

public sealed record CreateQuoteRequest(Guid DealId, Guid? PriceBookId, Guid? TemplateId, string? Title);

public sealed record QuoteLineInput(Guid ProductId, int Quantity, decimal DiscountPercent, string? Description);

/// <summary>Full draft state: header + lines. Lines are priced on the server from the price book.</summary>
public sealed record UpdateQuoteRequest(
    string Title,
    Guid? ContactId,
    DateOnly ValidUntil,
    Guid PriceBookId,
    Guid? TemplateId,
    string? Terms,
    string? Notes,
    IReadOnlyList<QuoteLineInput> Lines);

public sealed record QuotePreviewDto(
    string Currency,
    IReadOnlyList<QuoteLineDto> Lines,
    QuoteTotalsDto Totals,
    GuardrailEvaluationDto Guardrails);

public sealed record ApprovalDecisionRequest(string? Comment);

public enum LineChangeType
{
    Added,
    Removed,
    Changed,
}

public sealed record FieldChangeDto(string Field, string? From, string? To);

public sealed record LineChangeDto(
    LineChangeType Change,
    string Sku,
    string Name,
    int? FromQuantity,
    int? ToQuantity,
    decimal? FromDiscountPercent,
    decimal? ToDiscountPercent,
    decimal? FromAnnualizedAmount,
    decimal? ToAnnualizedAmount);

public sealed record QuoteDiffDto(
    Guid FromId,
    int FromVersion,
    Guid ToId,
    int ToVersion,
    string Currency,
    decimal FromTotal,
    decimal ToTotal,
    IReadOnlyList<FieldChangeDto> HeaderChanges,
    IReadOnlyList<LineChangeDto> LineChanges);

public sealed record PendingApprovalDto(
    Guid ApprovalId,
    Guid QuoteId,
    int Number,
    int Version,
    string Title,
    string CompanyName,
    string DealName,
    decimal Total,
    string Currency,
    decimal MaxDiscountPercent,
    int Step,
    string ApproverRole,
    string Reason,
    string? RequestedBy,
    DateTimeOffset? SubmittedAt)
{
    public string DisplayNumber => $"Q-{Number}";
}

public sealed record QuotePdfFile(byte[] Content, string FileName);
