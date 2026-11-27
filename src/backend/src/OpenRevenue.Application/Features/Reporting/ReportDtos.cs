using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Reporting;

/// <summary>
/// Common report parameters. Dates are inclusive calendar days (UTC). <paramref name="OwnerId"/> filters by rep
/// (deal owner, quote owner, or subscription owner for billing data); <paramref name="ProductId"/> filters revenue
/// figures to one catalog product.
/// </summary>
public sealed record ReportFilter(DateOnly From, DateOnly To, Guid? OwnerId = null, Guid? ProductId = null)
{
    public const int MaxDays = 3 * 366;

    /// <summary>Missing dates default to the last 12 calendar months, including the current one.</summary>
    public static ReportFilter Resolve(DateOnly? from, DateOnly? to, Guid? ownerId, Guid? productId, DateOnly today)
    {
        var end = to ?? today;
        var start = from ?? new DateOnly(end.Year, end.Month, 1).AddMonths(-11);
        return new ReportFilter(start, end, ownerId, productId);
    }
}

/// <summary>Headline numbers. Revenue figures exclude tax; receivables include it (what customers owe).</summary>
public sealed record RevenueSummaryDto(
    string Currency,
    decimal Quoted,
    decimal Billed,
    decimal Collected,
    decimal Mrr,
    decimal Arr,
    decimal MrrAtStart,
    decimal NewMrr,
    decimal ChurnedMrr,
    decimal ChurnRatePercent,
    int ActiveSubscriptions,
    int SubscriptionsChurned,
    decimal OpenReceivables,
    decimal OverdueReceivables,
    decimal DsoDays,
    int DealsWon,
    int DealsLost,
    decimal WinRatePercent,
    decimal OpenPipeline,
    decimal WeightedPipeline);

public sealed record RevenueTrendPointDto(string Month, decimal Quoted, decimal Billed, decimal Collected, decimal Mrr, decimal NewMrr, decimal ChurnedMrr);

public sealed record AgingBucketReportDto(string Label, decimal Amount, int Count);

public sealed record PipelineStageDto(DealStage Stage, int Count, decimal Amount, decimal Weighted);

public sealed record RepWinRateDto(Guid? OwnerId, string OwnerName, int Won, int Lost, decimal WinRatePercent, decimal WonAmount);

public sealed record TopCustomerDto(Guid CompanyId, string CompanyName, decimal Billed, decimal Collected, decimal OpenReceivables, decimal Mrr);

public sealed record ProductRevenueDto(Guid? ProductId, string ProductName, decimal Billed, decimal Collected, decimal Mrr);

public sealed record ReportOptionDto(Guid Id, string Name);

/// <summary>Everything the revenue dashboard shows, computed in one pass over the same filter.</summary>
public sealed record RevenueDashboardDto(
    ReportFilter Filter,
    RevenueSummaryDto Summary,
    IReadOnlyList<RevenueTrendPointDto> Trend,
    IReadOnlyList<AgingBucketReportDto> Aging,
    IReadOnlyList<PipelineStageDto> Pipeline,
    IReadOnlyList<RepWinRateDto> WinRates,
    IReadOnlyList<TopCustomerDto> TopCustomers,
    IReadOnlyList<ProductRevenueDto> Products,
    IReadOnlyList<ReportOptionDto> Reps,
    IReadOnlyList<ReportOptionDto> ProductOptions,
    DateTimeOffset GeneratedAt);

/// <summary>Report keys shared by CSV export and (Phase 7) the Data Q&amp;A agent's fixed set of report functions.</summary>
public enum ReportKind
{
    Summary = 0,
    Trend = 1,
    ArAging = 2,
    Pipeline = 3,
    WinRate = 4,
    TopCustomers = 5,
    Products = 6,
}

public enum ReportColumnType
{
    Text = 0,
    Money = 1,
    Number = 2,
    Percent = 3,
    Month = 4,
}

public sealed record ReportColumn(string Key, string Label, ReportColumnType Type);

/// <summary>A report as a plain table: what CSV export writes and what Data Q&amp;A turns into a chart.</summary>
public sealed record ReportTable(ReportKind Kind, string Title, string Currency, IReadOnlyList<ReportColumn> Columns, IReadOnlyList<IReadOnlyList<object?>> Rows);

public sealed record ReportFile(byte[] Content, string FileName);
