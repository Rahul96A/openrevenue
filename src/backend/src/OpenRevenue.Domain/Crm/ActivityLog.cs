using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Crm;

public enum ActivityKind
{
    Note = 0,
    Call = 1,
    Email = 2,
    Meeting = 3,
    Task = 4,
    /// <summary>Pipeline stage change, written by the system.</summary>
    StageChange = 5,
    /// <summary>Other system events (quote sent, invoice paid, …).</summary>
    System = 6,
    /// <summary>A tool call made by an AI agent (Phase 7).</summary>
    AiAction = 7,
}

/// <summary>
/// One entry on a record's timeline: notes, logged calls/emails/meetings, tasks, and system/AI events.
/// Entries linked to a deal or contact also carry the company id so company timelines roll everything up.
/// </summary>
public sealed class ActivityLog : TenantEntity
{
    public ActivityKind Kind { get; set; }
    public required string Subject { get; set; }
    public string? Body { get; set; }

    public Guid? CompanyId { get; set; }
    public Guid? ContactId { get; set; }
    public Guid? DealId { get; set; }

    public Guid? ActorId { get; set; }
    public required string ActorName { get; set; }
    public DateTimeOffset OccurredAt { get; set; }

    // Task fields (Kind == Task)
    public Guid? AssigneeId { get; set; }
    public DateTimeOffset? DueAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    public bool IsOpenTask => Kind == ActivityKind.Task && CompletedAt is null;

    public static bool IsUserLoggable(ActivityKind kind) =>
        kind is ActivityKind.Note or ActivityKind.Call or ActivityKind.Email or ActivityKind.Meeting or ActivityKind.Task;
}
