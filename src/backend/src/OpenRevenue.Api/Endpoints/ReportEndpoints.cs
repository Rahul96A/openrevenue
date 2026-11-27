using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Reporting;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Endpoints;

public static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/reports").WithTags("Reports").RequireAuthorization(Policies.Staff);

        group.MapGet("/dashboard", async Task<Ok<RevenueDashboardDto>> (
                    DateOnly? from, DateOnly? to, Guid? ownerId, Guid? productId, TimeProvider clock, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetRevenueDashboardQuery(Filter(from, to, ownerId, productId, clock)), ct)))
            .WithName("GetRevenueDashboard")
            .WithSummary("Revenue dashboard: quoted/billed/collected, MRR/ARR, churn, AR aging, DSO, pipeline, win rate, top customers")
            .WithDescription("Dates default to the last 12 months. Revenue excludes tax; receivables include it.")
            .ProducesValidationProblem();

        group.MapGet("/{kind}", async Task<Ok<ReportTable>> (
                    ReportKind kind, DateOnly? from, DateOnly? to, Guid? ownerId, Guid? productId, TimeProvider clock, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetReportTableQuery(kind, Filter(from, to, ownerId, productId, clock)), ct)))
            .WithName("GetReportTable").WithSummary("One report as a table").ProducesValidationProblem();

        group.MapGet("/{kind}/csv", async Task<FileContentHttpResult> (
                    ReportKind kind, DateOnly? from, DateOnly? to, Guid? ownerId, Guid? productId, TimeProvider clock, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new ExportReportCsvQuery(kind, Filter(from, to, ownerId, productId, clock)), ct);
                return TypedResults.File(file.Content, "text/csv; charset=utf-8", file.FileName);
            })
            .WithName("ExportReportCsv").WithSummary("Download one report as CSV").ProducesValidationProblem();

        return app;
    }

    private static ReportFilter Filter(DateOnly? from, DateOnly? to, Guid? ownerId, Guid? productId, TimeProvider clock) =>
        ReportFilter.Resolve(from, to, ownerId, productId, DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime));
}
