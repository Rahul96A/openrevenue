using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

public sealed record CompanySummaryDto(
    Guid Id,
    string Name,
    string? Domain,
    string? Industry,
    string? City,
    string? Country,
    Guid? OwnerId,
    string? OwnerName,
    int ContactCount,
    int OpenDealCount,
    decimal OpenPipelineAmount,
    DateTimeOffset CreatedAt);

public sealed record CompanyDetailDto(
    Guid Id,
    string Name,
    string? Domain,
    string? Industry,
    int? EmployeeCount,
    decimal? AnnualRevenue,
    string? Phone,
    string? Website,
    string? City,
    string? Region,
    string? Country,
    string? Description,
    Guid? OwnerId,
    string? OwnerName,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<ContactSummaryDto> Contacts,
    IReadOnlyList<DealSummaryDto> Deals);

public sealed record CompanyInput(
    string Name,
    string? Domain,
    string? Industry,
    int? EmployeeCount,
    decimal? AnnualRevenue,
    string? Phone,
    string? Website,
    string? City,
    string? Region,
    string? Country,
    string? Description,
    Guid? OwnerId);

public sealed record ContactSummaryDto(
    Guid Id,
    string FirstName,
    string LastName,
    string FullName,
    string? Email,
    string? Phone,
    string? JobTitle,
    Guid? CompanyId,
    string? CompanyName,
    Guid? OwnerId,
    string? OwnerName,
    DateTimeOffset CreatedAt);

public sealed record ContactDetailDto(ContactSummaryDto Contact, IReadOnlyList<DealSummaryDto> Deals, DateTimeOffset? UpdatedAt);

public sealed record ContactInput(
    string FirstName,
    string LastName,
    string? Email,
    string? Phone,
    string? JobTitle,
    Guid? CompanyId,
    Guid? OwnerId);

public sealed record DealSummaryDto(
    Guid Id,
    string Name,
    Guid CompanyId,
    string CompanyName,
    Guid? PrimaryContactId,
    string? PrimaryContactName,
    Guid? OwnerId,
    string? OwnerName,
    DealStage Stage,
    decimal Amount,
    string Currency,
    int Probability,
    DateOnly? CloseDate,
    DateTimeOffset StageChangedAt,
    bool IsOverdue);

public sealed record DealDetailDto(
    DealSummaryDto Deal,
    string? Description,
    string? LostReason,
    DateTimeOffset? ClosedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

public sealed record DealInput(
    string Name,
    Guid CompanyId,
    Guid? PrimaryContactId,
    Guid? OwnerId,
    decimal Amount,
    string? Currency,
    DateOnly? CloseDate,
    string? Description,
    /// <summary>Only used on create; existing deals change stage through the move endpoint.</summary>
    DealStage? Stage);

public sealed record MoveDealRequest(DealStage Stage, string? LostReason);

public sealed record DealBoardColumnDto(
    DealStage Stage,
    string Label,
    int Probability,
    int Count,
    decimal TotalAmount,
    decimal WeightedAmount,
    IReadOnlyList<DealSummaryDto> Deals);

public sealed record DealBoardDto(string Currency, IReadOnlyList<DealBoardColumnDto> Columns);

public sealed record ActivityDto(
    Guid Id,
    ActivityKind Kind,
    string Subject,
    string? Body,
    Guid? CompanyId,
    string? CompanyName,
    Guid? ContactId,
    string? ContactName,
    Guid? DealId,
    string? DealName,
    string ActorName,
    DateTimeOffset OccurredAt,
    Guid? AssigneeId,
    string? AssigneeName,
    DateTimeOffset? DueAt,
    DateTimeOffset? CompletedAt,
    bool IsOverdue);

public sealed record ActivityInput(
    ActivityKind Kind,
    string Subject,
    string? Body,
    Guid? CompanyId,
    Guid? ContactId,
    Guid? DealId,
    DateTimeOffset? OccurredAt,
    Guid? AssigneeId,
    DateTimeOffset? DueAt);

public sealed record CrmSummaryDto(
    string Currency,
    int OpenDealCount,
    decimal OpenPipelineAmount,
    decimal WeightedPipelineAmount,
    int WonThisQuarterCount,
    decimal WonThisQuarterAmount,
    decimal WinRateLast90Days,
    int MyOpenTaskCount,
    int MyOverdueTaskCount);
