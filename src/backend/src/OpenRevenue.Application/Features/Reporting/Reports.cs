using System.Globalization;
using System.Text;
using FluentValidation;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Reporting;

public sealed record GetRevenueDashboardQuery(ReportFilter Filter) : IRequest<RevenueDashboardDto>;

/// <summary>One report as a table. Phase 7's Data Q&amp;A agent calls this with a fixed <see cref="ReportKind"/>.</summary>
public sealed record GetReportTableQuery(ReportKind Kind, ReportFilter Filter) : IRequest<ReportTable>;

public sealed record ExportReportCsvQuery(ReportKind Kind, ReportFilter Filter) : IRequest<ReportFile>;

public sealed class ReportFilterValidator : AbstractValidator<ReportFilter>
{
    public ReportFilterValidator()
    {
        RuleFor(f => f.To).GreaterThanOrEqualTo(f => f.From).WithMessage("The end date must be on or after the start date.");
        RuleFor(f => f).Must(f => f.To.DayNumber - f.From.DayNumber <= ReportFilter.MaxDays)
            .WithName("To").WithMessage("Reports cover at most three years.");
    }
}

public sealed class GetRevenueDashboardQueryValidator : AbstractValidator<GetRevenueDashboardQuery>
{
    public GetRevenueDashboardQueryValidator() => RuleFor(q => q.Filter).SetValidator(new ReportFilterValidator());
}

public sealed class GetReportTableQueryValidator : AbstractValidator<GetReportTableQuery>
{
    public GetReportTableQueryValidator()
    {
        RuleFor(q => q.Kind).IsInEnum();
        RuleFor(q => q.Filter).SetValidator(new ReportFilterValidator());
    }
}

public sealed class ExportReportCsvQueryValidator : AbstractValidator<ExportReportCsvQuery>
{
    public ExportReportCsvQueryValidator()
    {
        RuleFor(q => q.Kind).IsInEnum();
        RuleFor(q => q.Filter).SetValidator(new ReportFilterValidator());
    }
}

internal sealed class ReportHandlers(ReportEngine engine) :
    IRequestHandler<GetRevenueDashboardQuery, RevenueDashboardDto>,
    IRequestHandler<GetReportTableQuery, ReportTable>,
    IRequestHandler<ExportReportCsvQuery, ReportFile>
{
    public async Task<RevenueDashboardDto> HandleAsync(GetRevenueDashboardQuery request, CancellationToken cancellationToken)
    {
        var data = await engine.LoadAsync(request.Filter, cancellationToken);
        var productOptions = data.ProductNames.OrderBy(p => p.Value).Select(p => new ReportOptionDto(p.Key, p.Value)).ToList();
        return new RevenueDashboardDto(
            request.Filter, data.Summary(), data.Trend(), data.Aging(), data.Pipeline(), data.WinRates(), data.TopCustomers(), data.Products(),
            data.Reps, productOptions, data.GeneratedAt);
    }

    public async Task<ReportTable> HandleAsync(GetReportTableQuery request, CancellationToken cancellationToken) =>
        ReportTables.Build(request.Kind, await engine.LoadAsync(request.Filter, cancellationToken));

    public async Task<ReportFile> HandleAsync(ExportReportCsvQuery request, CancellationToken cancellationToken)
    {
        var table = ReportTables.Build(request.Kind, await engine.LoadAsync(request.Filter, cancellationToken));
        var name = $"openrevenue-{ReportTables.Slug(request.Kind)}-{request.Filter.From:yyyyMMdd}-{request.Filter.To:yyyyMMdd}.csv";
        return new ReportFile(ReportCsv.Write(table), name);
    }
}

/// <summary>Turns each report into a plain table (same columns for CSV and Data Q&amp;A).</summary>
public static class ReportTables
{
    private static ReportColumn Text(string key, string label) => new(key, label, ReportColumnType.Text);
    private static ReportColumn Money(string key, string label) => new(key, label, ReportColumnType.Money);
    private static ReportColumn Number(string key, string label) => new(key, label, ReportColumnType.Number);
    private static ReportColumn Pct(string key, string label) => new(key, label, ReportColumnType.Percent);

    public static string Slug(ReportKind kind) => kind switch
    {
        ReportKind.ArAging => "ar-aging",
        ReportKind.WinRate => "win-rate",
        ReportKind.TopCustomers => "top-customers",
        _ => kind.ToString().ToLowerInvariant(),
    };

    public static ReportTable Build(ReportKind kind, ReportDataset data) => kind switch
    {
        ReportKind.Summary => SummaryTable(data),
        ReportKind.Trend => new ReportTable(kind, "Quoted, billed, collected and MRR by month", data.Currency,
            [new("month", "Month", ReportColumnType.Month), Money("quoted", "Quoted"), Money("billed", "Billed"), Money("collected", "Collected"), Money("mrr", "MRR"), Money("newMrr", "New MRR"), Money("churnedMrr", "Churned MRR")],
            data.Trend().Select(p => Row(p.Month, p.Quoted, p.Billed, p.Collected, p.Mrr, p.NewMrr, p.ChurnedMrr)).ToList()),
        ReportKind.ArAging => new ReportTable(kind, "Receivables aging (days past due, incl. tax)", data.Currency,
            [Text("bucket", "Days past due"), Money("amount", "Amount"), Number("invoices", "Invoices")],
            data.Aging().Select(b => Row(b.Label, b.Amount, b.Count)).ToList()),
        ReportKind.Pipeline => new ReportTable(kind, "Open pipeline by stage", data.Currency,
            [Text("stage", "Stage"), Number("deals", "Deals"), Money("amount", "Amount"), Money("weighted", "Weighted")],
            data.Pipeline().Select(s => Row(s.Stage.Label(), s.Count, s.Amount, s.Weighted)).ToList()),
        ReportKind.WinRate => new ReportTable(kind, "Win rate by rep", data.Currency,
            [Text("rep", "Rep"), Number("won", "Won"), Number("lost", "Lost"), Pct("winRate", "Win rate %"), Money("wonAmount", "Won amount")],
            data.WinRates().Select(r => Row(r.OwnerName, r.Won, r.Lost, r.WinRatePercent, r.WonAmount)).ToList()),
        ReportKind.TopCustomers => new ReportTable(kind, "Top customers by billed revenue", data.Currency,
            [Text("customer", "Customer"), Money("billed", "Billed"), Money("collected", "Collected"), Money("openReceivables", "Open receivables"), Money("mrr", "MRR")],
            data.TopCustomers().Select(c => Row(c.CompanyName, c.Billed, c.Collected, c.OpenReceivables, c.Mrr)).ToList()),
        ReportKind.Products => new ReportTable(kind, "Revenue by product", data.Currency,
            [Text("product", "Product"), Money("billed", "Billed"), Money("collected", "Collected"), Money("mrr", "MRR")],
            data.Products().Select(p => Row(p.ProductName, p.Billed, p.Collected, p.Mrr)).ToList()),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private static ReportTable SummaryTable(ReportDataset data)
    {
        var s = data.Summary();
        IReadOnlyList<object?>[] rows =
        [
            Row("Quoted (first-year value)", s.Quoted),
            Row("Billed (excl. tax)", s.Billed),
            Row("Collected (excl. tax)", s.Collected),
            Row($"MRR on {data.MrrDate:yyyy-MM-dd}", s.Mrr),
            Row("ARR", s.Arr),
            Row("New MRR", s.NewMrr),
            Row("Churned MRR", s.ChurnedMrr),
            Row("MRR churn rate %", s.ChurnRatePercent),
            Row("Active subscriptions", s.ActiveSubscriptions),
            Row("Subscriptions churned", s.SubscriptionsChurned),
            Row("Open receivables (incl. tax)", s.OpenReceivables),
            Row("Overdue receivables (incl. tax)", s.OverdueReceivables),
            Row($"DSO (days, trailing {ReportDataset.DsoWindowDays} days)", s.DsoDays),
            Row("Deals won", s.DealsWon),
            Row("Deals lost", s.DealsLost),
            Row("Win rate %", s.WinRatePercent),
            Row("Open pipeline", s.OpenPipeline),
            Row("Weighted pipeline", s.WeightedPipeline),
        ];
        return new ReportTable(ReportKind.Summary, "Revenue summary", data.Currency, [Text("metric", "Metric"), Number("value", "Value")], rows);
    }

    private static IReadOnlyList<object?> Row(params object?[] values) => values;
}

/// <summary>RFC 4180 CSV with a UTF-8 BOM (opens correctly in Excel) and protection against formula injection.</summary>
public static class ReportCsv
{
    public static byte[] Write(ReportTable table)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', table.Columns.Select(c => Escape(c.Type == ReportColumnType.Money ? $"{c.Label} ({table.Currency})" : c.Label))));
        foreach (var row in table.Rows)
        {
            sb.AppendLine(string.Join(',', row.Select(Format)));
        }

        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        decimal d => d.ToString("0.##", CultureInfo.InvariantCulture),
        int i => i.ToString(CultureInfo.InvariantCulture),
        _ => Escape(Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty),
    };

    public static string Escape(string value)
    {
        // Text starting with = + - @ (or tab/CR) is run as a formula by spreadsheet apps; prefix it so it stays text.
        if (value.Length > 0 && "=+-@\t\r".Contains(value[0]))
        {
            value = "'" + value;
        }

        return value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}
