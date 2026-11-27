using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Api.Hosting;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Contracts;
using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Endpoints;

public static class ContractEndpoints
{
    /// <summary>Anonymous endpoints behind the emailed quote link. The unguessable token is the credential.</summary>
    public static IEndpointRouteBuilder MapPublicQuoteEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/public/quotes/{token}")
            .WithTags("Public quote")
            .AllowAnonymous()
            .RequireRateLimiting(ApiServiceCollectionExtensions.PublicRateLimit);

        group.MapGet("/", async Task<Ok<PublicQuoteDto>> (string token, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetPublicQuoteQuery(token), ct)))
            .WithName("GetPublicQuote").WithSummary("The quote as the customer sees it").ProducesProblem(410);

        group.MapGet("/pdf", async Task<FileContentHttpResult> (string token, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new GetPublicQuotePdfQuery(token), ct);
                return TypedResults.File(file.Content, "application/pdf", file.FileName);
            })
            .WithName("GetPublicQuotePdf").WithSummary("Quote PDF (signed copy once accepted)").ProducesProblem(410);

        group.MapPost("/accept", async Task<Ok<PublicQuoteDto>> (string token, SignQuoteRequest request, HttpContext http, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SignQuoteCommand(
                    token, request, http.Connection.RemoteIpAddress?.ToString(), http.Request.Headers.UserAgent.ToString()), ct)))
            .WithName("AcceptPublicQuote").WithSummary("Accept and e-sign the quote (demo e-signature)")
            .ProducesValidationProblem().ProducesProblem(410).ProducesProblem(422);

        group.MapPost("/decline", async Task<Ok<PublicQuoteDto>> (string token, DeclineQuoteRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new DeclineQuoteCommand(token, request), ct)))
            .WithName("DeclinePublicQuote").ProducesValidationProblem().ProducesProblem(410).ProducesProblem(422);

        return app;
    }

    public static IEndpointRouteBuilder MapContractEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/contracts").WithTags("Contracts").RequireAuthorization(Policies.Staff);

        group.MapGet("/", async Task<Ok<PagedResult<ContractSummaryDto>>> (
                    string? search, ContractStatus? status, Guid? companyId, int? endingWithinDays, int? page, int? pageSize, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListContractsQuery(search, status, companyId, endingWithinDays, page, pageSize), ct)))
            .WithName("ListContracts");

        group.MapGet("/renewals", async Task<Ok<IReadOnlyList<ContractSummaryDto>>> (int? days, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListRenewalsQuery(days ?? 365), ct)))
            .WithName("ListRenewals").WithSummary("Active contracts ending within the next N days (renewal calendar)");

        group.MapGet("/{id:guid}", async Task<Ok<ContractDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetContractQuery(id), ct)))
            .WithName("GetContract").ProducesProblem(404);

        group.MapPut("/{id:guid}", async Task<Ok<ContractDetailDto>> (Guid id, UpdateContractRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateContractCommand(id, request), ct)))
            .WithName("UpdateContract").WithSummary("Change renewal type, notice period or notes").ProducesValidationProblem().ProducesProblem(422);

        group.MapPost("/{id:guid}/terminate", async Task<Ok<ContractDetailDto>> (Guid id, TerminateContractRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new TerminateContractCommand(id, request), ct)))
            .RequireAuthorization(Policies.Finance).WithName("TerminateContract").ProducesValidationProblem().ProducesProblem(422);

        group.MapGet("/{id:guid}/signed-pdf", async Task<FileContentHttpResult> (Guid id, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new GetContractSignedPdfQuery(id), ct);
                return TypedResults.File(file.Content, "application/pdf", file.FileName);
            })
            .WithName("GetContractSignedPdf").WithSummary("Signed quote PDF with the signature certificate page").ProducesProblem(422);

        app.MapPost("/api/admin/jobs/contract-renewals/run", async Task<Ok<RenewalRunSummary>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ProcessContractRenewalsCommand(), ct)))
            .RequireAuthorization(Policies.Admin).WithTags("Admin").WithName("RunContractRenewals")
            .WithSummary("Run the daily renewal job now for this workspace (90/60/30-day alerts, auto-renewals, expiries)");

        return app;
    }
}
