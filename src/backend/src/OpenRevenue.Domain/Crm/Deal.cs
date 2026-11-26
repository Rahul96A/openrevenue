using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Crm;

public enum DealStage
{
    Qualification = 0,
    Discovery = 1,
    Proposal = 2,
    Negotiation = 3,
    ClosedWon = 4,
    ClosedLost = 5,
}

public static class DealStages
{
    public static readonly IReadOnlyList<DealStage> Ordered = Enum.GetValues<DealStage>();

    public static bool IsClosed(this DealStage stage) => stage is DealStage.ClosedWon or DealStage.ClosedLost;

    /// <summary>Default win probability used for weighted pipeline forecasts.</summary>
    public static int DefaultProbability(this DealStage stage) => stage switch
    {
        DealStage.Qualification => 10,
        DealStage.Discovery => 25,
        DealStage.Proposal => 50,
        DealStage.Negotiation => 75,
        DealStage.ClosedWon => 100,
        _ => 0,
    };

    public static string Label(this DealStage stage) => stage switch
    {
        DealStage.ClosedWon => "Closed won",
        DealStage.ClosedLost => "Closed lost",
        _ => stage.ToString(),
    };
}

public sealed class Deal : TenantEntity
{
    public required string Name { get; set; }

    public Guid CompanyId { get; set; }
    public Company? Company { get; set; }

    public Guid? PrimaryContactId { get; set; }
    public Contact? PrimaryContact { get; set; }

    public Guid? OwnerId { get; set; }

    public DealStage Stage { get; private set; } = DealStage.Qualification;
    public int Probability { get; private set; } = DealStage.Qualification.DefaultProbability();
    public DateTimeOffset StageChangedAt { get; private set; }
    public DateTimeOffset? ClosedAt { get; private set; }
    public string? LostReason { get; private set; }

    public decimal Amount { get; set; }
    public string Currency { get; set; } = Currencies.Usd;
    public DateOnly? CloseDate { get; set; }
    public string? Description { get; set; }

    /// <summary>
    /// Moves the deal through the pipeline, keeping probability and close bookkeeping consistent.
    /// Returns the previous stage, or null when the stage did not change.
    /// </summary>
    public DealStage? MoveTo(DealStage stage, DateTimeOffset now, string? lostReason = null)
    {
        if (stage == Stage && (stage != DealStage.ClosedLost || lostReason == LostReason))
        {
            return null;
        }

        var previous = Stage;
        Stage = stage;
        Probability = stage.DefaultProbability();
        StageChangedAt = now;
        ClosedAt = stage.IsClosed() ? now : null;
        LostReason = stage == DealStage.ClosedLost ? lostReason?.Trim() : null;
        if (stage.IsClosed() && CloseDate is null)
        {
            CloseDate = DateOnly.FromDateTime(now.UtcDateTime);
        }

        return previous;
    }

    /// <summary>Seeds historical stage data (demo seed / imports) without stage-change side effects.</summary>
    public void SetStageHistory(DealStage stage, DateTimeOffset stageChangedAt, string? lostReason = null)
    {
        Stage = stage;
        Probability = stage.DefaultProbability();
        StageChangedAt = stageChangedAt;
        ClosedAt = stage.IsClosed() ? stageChangedAt : null;
        LostReason = stage == DealStage.ClosedLost ? lostReason : null;
    }
}
