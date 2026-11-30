using System.ComponentModel;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Domain.Identity;
using OpenRevenue.Infrastructure.Outbound;

namespace OpenRevenue.Api.Endpoints;

public static class IntegrationEndpoints
{
    public static IEndpointRouteBuilder MapIntegrationEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/integrations").WithTags("Integrations").RequireAuthorization(Policies.Staff);

        group.MapGet("/", async Task<Ok<IntegrationsStatusDto>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new GetIntegrationsStatusQuery(), ct)))
            .WithName("GetIntegrationsStatus");

        group.MapGet("/accounting/{provider}/export", async Task<FileContentHttpResult> (string provider, DateOnly from, DateOnly to, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new ExportAccountingQuery(provider, from, to), ct);
                return TypedResults.File(file.Content, file.ContentType, file.FileName);
            })
            .RequireAuthorization(Policies.Finance).WithName("ExportAccounting")
            .WithSummary("Accounting journal for a period (invoices, payments, credit notes) via an IAccountingSync provider")
            .ProducesValidationProblem().ProducesProblem(422);

        var webhooks = group.MapGroup("/webhooks").RequireAuthorization(Policies.Admin);
        webhooks.MapGet("/", async Task<Ok<IReadOnlyList<WebhookEndpointDto>>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new ListWebhookEndpointsQuery(), ct)))
            .WithName("ListWebhookEndpoints");
        webhooks.MapPost("/", async Task<Ok<WebhookEndpointCreated>> (WebhookEndpointInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new CreateWebhookEndpointCommand(input), ct)))
            .WithName("CreateWebhookEndpoint").WithSummary("Add an endpoint; the signing secret is returned once").ProducesValidationProblem();
        webhooks.MapPut("/{id:guid}", async Task<Ok<WebhookEndpointDto>> (Guid id, WebhookEndpointInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateWebhookEndpointCommand(id, input), ct)))
            .WithName("UpdateWebhookEndpoint").ProducesValidationProblem().ProducesProblem(404);
        webhooks.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(new DeleteWebhookEndpointCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DeleteWebhookEndpoint").ProducesProblem(404);
        webhooks.MapPost("/{id:guid}/test", async Task<Ok<WebhookDeliveryDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SendTestWebhookCommand(id), ct)))
            .WithName("SendTestWebhook").WithSummary("Send a signed ping event now");
        webhooks.MapGet("/deliveries", async Task<Ok<IReadOnlyList<WebhookDeliveryDto>>> (Guid? endpointId, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListWebhookDeliveriesQuery(endpointId), ct)))
            .WithName("ListWebhookDeliveries");

        // Captured emails (Email:Delivery=Outbox, the hosted demo). Staff can open the links in them, including portal
        // sign-in links, so the outbox is a demo convenience � use SMTP delivery for anything real.
        var outbox = app.MapGroup("/api/outbox").WithTags("Outbox").RequireAuthorization(Policies.Staff);
        outbox.MapGet("/", async Task<Ok<OutboxListDto>> (ISender s, IOptions<EmailOptions> email, CancellationToken ct) =>
                TypedResults.Ok(new OutboxListDto(email.Value.Delivery == EmailDelivery.Outbox, await s.SendAsync(new ListOutboxEmailsQuery(), ct))))
            .WithName("ListOutboxEmails").WithSummary("Latest captured emails of this tenant (empty unless Email:Delivery=Outbox)");
        outbox.MapGet("/{id:guid}", async Task<Ok<OutboxEmailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetOutboxEmailQuery(id), ct)))
            .WithName("GetOutboxEmail").ProducesProblem(404);

        app.MapPost("/api/admin/jobs/webhooks/run", async Task<Ok<WebhookRunSummary>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new DeliverWebhooksCommand(), ct)))
            .RequireAuthorization(Policies.Admin).WithTags("Admin").WithName("DeliverWebhooks").WithSummary("Deliver due webhook events now (the job runs every minute)");

        return app;
    }
}

/// <summary>
/// Read-only MCP tools for external AI clients (POST /mcp with a staff bearer token). Each call goes through the same
/// Application queries as the API (tenant and role checks apply) and is recorded in the activity log.
/// </summary>
[McpServerToolType]
public sealed class OpenRevenueMcpTools
{
    [McpServerTool(Name = "search_deals", ReadOnly = true), Description("Search open and recently closed deals by name or company.")]
    public static async Task<object> SearchDeals(ISender sender, IAppDbContext db, ICurrentUser user, TimeProvider clock,
        [Description("Words to search for")] string query, CancellationToken ct)
    {
        var board = await sender.SendAsync(new GetDealBoardQuery(null, query), ct);
        var deals = board.Columns.SelectMany(c => c.Deals).Take(10)
            .Select(d => new { d.Id, d.Name, company = d.CompanyName, stage = d.Stage.ToString(), d.Amount, d.Currency, owner = d.OwnerName, d.CloseDate })
            .ToList();
        await LogAsync(db, user, clock, "search_deals", $"query: {query} → {deals.Count} deals", ct);
        return deals;
    }

    [McpServerTool(Name = "get_invoice_status", ReadOnly = true), Description("Status, balance and due date of an invoice, e.g. INV-1042.")]
    public static async Task<object> GetInvoiceStatus(ISender sender, IAppDbContext db, ICurrentUser user, TimeProvider clock,
        [Description("Invoice number, e.g. INV-1042")] string invoiceNumber, CancellationToken ct)
    {
        var digits = new string(invoiceNumber.Where(char.IsDigit).ToArray());
        var match = (await sender.SendAsync(new ListInvoicesQuery(digits, null, null, false, 1, 5), ct)).Items.FirstOrDefault(i => i.Number.ToString() == digits);
        await LogAsync(db, user, clock, "get_invoice_status", $"invoice: {invoiceNumber} → {(match is null ? "not found" : match.Status.ToString())}", ct);
        if (match is null) return new { found = false, invoiceNumber };
        return new
        {
            found = true, number = $"INV-{match.Number}", company = match.CompanyName, status = match.Status.ToString(), match.Total, match.AmountDue,
            match.Currency, issueDate = match.IssueDate, dueDate = match.DueDate, match.DaysOverdue,
        };
    }

    [McpServerTool(Name = "ar_summary", ReadOnly = true), Description("Accounts receivable summary: open and overdue balances, aging buckets, MRR.")]
    public static async Task<object> ArSummary(ISender sender, IAppDbContext db, ICurrentUser user, TimeProvider clock, CancellationToken ct)
    {
        var s = await sender.SendAsync(new GetBillingSummaryQuery(), ct);
        await LogAsync(db, user, clock, "ar_summary", $"open {s.OpenReceivables:N2} {s.Currency}", ct);
        return new { s.Currency, s.OpenReceivables, s.OverdueReceivables, s.OverdueCount, s.CollectedLast30Days, s.Mrr, s.ActiveSubscriptions, aging = s.Aging };
    }

    private static async Task LogAsync(IAppDbContext db, ICurrentUser user, TimeProvider clock, string tool, string body, CancellationToken ct)
    {
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.AiAction,
            Subject = $"External AI client (MCP) used {tool}",
            Body = body.Length > 500 ? body[..500] : body,
            ActorId = user.UserId,
            ActorName = $"{user.DisplayName ?? "User"} via MCP",
            OccurredAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
    }
}

/// <param name="Enabled">True when emails are captured here instead of being sent (Email:Delivery=Outbox).</param>
public sealed record OutboxListDto(bool Enabled, IReadOnlyList<OutboxEmailSummaryDto> Emails);
