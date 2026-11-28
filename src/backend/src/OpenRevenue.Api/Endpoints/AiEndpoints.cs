using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;
using OpenRevenue.Api.Hosting;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Ai;
using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Endpoints;

public static class AiEndpoints
{
    public static IEndpointRouteBuilder MapAiEndpoints(this IEndpointRouteBuilder app)
    {
        var ai = app.MapGroup("/api/ai").WithTags("AI").RequireAuthorization(Policies.Staff);

        ai.MapGet("/budget", async Task<Ok<AiBudgetStatus>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new GetAiBudgetQuery(), ct)))
            .WithName("GetAiBudget").WithSummary("AI spend today and in total against the hard caps");

        // Streaming chat for the internal agents (Quote Copilot, Data Q&A). Server-sent events.
        ai.MapPost("/chat/{agent}", async (string agent, ChatRequest request, HttpContext http, ICurrentUser user, ITenantContext tenant,
                IValidator<ChatRequest> validator, AgentRunner runner, CancellationToken ct) =>
            {
                var kind = agent switch
                {
                    "quote-copilot" => AgentKind.QuoteCopilot,
                    "data-qa" => AgentKind.DataQa,
                    _ => throw new NotFoundException("Agent", agent),
                };
                await validator.ValidateAndThrowAsync(request, ct);
                var context = new AgentContext(kind, tenant.TenantId!.Value, user.UserId, user.DisplayName ?? "User", [.. user.Roles],
                    DealId: kind == AgentKind.QuoteCopilot ? request.DealId : null);
                await AgentSse.WriteAsync(http, runner.StreamAsync(new AgentRequest(context, request.ConversationId, request.Message.Trim()), ct), ct);
            })
            .WithName("ChatWithAgent").WithSummary("Chat with Quote Copilot (quote-copilot) or Data Q&A (data-qa); streams server-sent events")
            .Produces(200, contentType: "text/event-stream").ProducesValidationProblem();

        ai.MapGet("/conversations/latest", async Task<Results<Ok<AiConversationDto>, NoContent>> (AgentKind agent, ISender s, CancellationToken ct) =>
                await s.SendAsync(new GetLatestConversationQuery(agent), ct) is { } c ? TypedResults.Ok(c) : TypedResults.NoContent())
            .WithName("GetLatestConversation");

        ai.MapPost("/quote-proposals", async Task<Ok<QuoteDetailDto>> (CreateDraftFromProposalRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new CreateQuoteFromProposalCommand(request), ct)))
            .RequireAuthorization(Policies.Sales).WithName("CreateQuoteFromProposal")
            .WithSummary("Save a reviewed Quote Copilot proposal as a draft quote").ProducesValidationProblem().ProducesProblem(422);

        var collections = app.MapGroup("/api/collections").WithTags("Collections").RequireAuthorization(Policies.Finance);
        collections.MapGet("/", async Task<Ok<IReadOnlyList<CollectionDraftDto>>> (CollectionDraftStatus? status, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListCollectionDraftsQuery(status), ct)))
            .WithName("ListCollectionDrafts").WithSummary("Collections inbox: AI-drafted dunning emails awaiting approval");
        collections.MapPost("/run", async Task<Ok<CollectionsRunSummary>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new RunCollectionsCommand(), ct)))
            .WithName("RunCollections").WithSummary("Rank overdue invoices and draft reminders now (the daily job does this too)").ProducesProblem(429);
        collections.MapPost("/{id:guid}/send", async Task<Ok<CollectionDraftDto>> (Guid id, CollectionDraftInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SendCollectionDraftCommand(id, input), ct)))
            .WithName("SendCollectionDraft").WithSummary("Approve (optionally edited) and send a reminder").ProducesValidationProblem().ProducesProblem(422);
        collections.MapPost("/{id:guid}/dismiss", async Task<Ok<CollectionDraftDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new DismissCollectionDraftCommand(id), ct)))
            .WithName("DismissCollectionDraft").ProducesProblem(422);

        var signals = app.MapGroup("/api/signals").WithTags("Account signals").RequireAuthorization(Policies.Staff);
        signals.MapGet("/", async Task<Ok<IReadOnlyList<AccountSignalDto>>> (Guid? companyId, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListAccountSignalsQuery(companyId), ct)))
            .WithName("ListAccountSignals").WithSummary("Renewal & expansion signals with AI briefs");
        signals.MapPost("/run", async Task<Ok<SignalsRunSummary>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new RunRenewalSignalsCommand(), ct)))
            .RequireAuthorization(Policies.Admin).WithName("RunRenewalSignals").ProducesProblem(429);
        signals.MapPost("/{id:guid}/dismiss", async Task<NoContent> (Guid id, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(new DismissAccountSignalCommand(id), ct);
                return TypedResults.NoContent();
            })
            .WithName("DismissAccountSignal");

        app.MapGet("/api/search/semantic", async Task<Ok<IReadOnlyList<SemanticNoteDto>>> (string q, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SemanticNoteSearchQuery(q), ct)))
            .RequireAuthorization(Policies.Staff).WithTags("Search").WithName("SemanticNoteSearch")
            .WithSummary("Meaning-based search over timeline notes and emails (pgvector)").ProducesValidationProblem().ProducesProblem(429);

        var knowledge = app.MapGroup("/api/knowledge").WithTags("Knowledge base").RequireAuthorization(Policies.Staff);
        knowledge.MapGet("/", async Task<Ok<IReadOnlyList<KnowledgeArticleDto>>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new ListKnowledgeArticlesQuery(), ct)))
            .WithName("ListKnowledgeArticles").WithSummary("FAQ and terms the Closing Agent may cite");
        knowledge.MapPost("/", async Task<Ok<KnowledgeArticleDto>> (KnowledgeArticleInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SaveKnowledgeArticleCommand(null, input), ct)))
            .RequireAuthorization(Policies.Admin).WithName("CreateKnowledgeArticle").ProducesValidationProblem();
        knowledge.MapPut("/{id:guid}", async Task<Ok<KnowledgeArticleDto>> (Guid id, KnowledgeArticleInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SaveKnowledgeArticleCommand(id, input), ct)))
            .RequireAuthorization(Policies.Admin).WithName("UpdateKnowledgeArticle").ProducesValidationProblem().ProducesProblem(404);
        knowledge.MapPost("/reindex", async Task<Ok<int>> (ISender s, CancellationToken ct) => TypedResults.Ok(await s.SendAsync(new IndexKnowledgeCommand(), ct)))
            .RequireAuthorization(Policies.Admin).WithName("ReindexKnowledge").WithSummary("Embed new or changed articles and notes").ProducesProblem(429);

        // Customer portal: Billing Agent chat and the confirmed "email it to me" action.
        var portal = app.MapGroup("/api/portal").WithTags("Portal").RequireAuthorization(Policies.Customer);
        portal.MapPost("/chat", async (ChatRequest request, HttpContext http, ICurrentUser user, ITenantContext tenant,
                IValidator<ChatRequest> validator, AgentRunner runner, CancellationToken ct) =>
            {
                await validator.ValidateAndThrowAsync(request, ct);
                var companyId = user.CompanyId ?? throw new ForbiddenException("Your account isn't linked to a customer company.");
                var context = new AgentContext(AgentKind.BillingAgent, tenant.TenantId!.Value, user.UserId, user.DisplayName ?? "Customer", [.. user.Roles], CompanyId: companyId);
                await AgentSse.WriteAsync(http, runner.StreamAsync(new AgentRequest(context, request.ConversationId, request.Message.Trim()), ct), ct);
            })
            .WithName("ChatWithBillingAgent").WithSummary("Billing Agent chat (streams server-sent events)")
            .Produces(200, contentType: "text/event-stream").ProducesValidationProblem();
        portal.MapGet("/chat/latest", async Task<Results<Ok<AiConversationDto>, NoContent>> (ISender s, CancellationToken ct) =>
                await s.SendAsync(new GetLatestConversationQuery(AgentKind.BillingAgent), ct) is { } c ? TypedResults.Ok(c) : TypedResults.NoContent())
            .WithName("GetPortalChat");
        portal.MapPost("/invoices/{id:guid}/email", async Task<Ok<bool>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new EmailPortalInvoiceCommand(id), ct)))
            .WithName("EmailPortalInvoice").WithSummary("Email an invoice link to the signed-in customer").ProducesProblem(404);

        // Public quote page: Closing Agent chat. The quote link is the credential; rate-limited per IP.
        app.MapPost("/api/public/quotes/{token}/chat", async (string token, ChatRequest request, HttpContext http, PublicQuoteAccess access,
                IValidator<ChatRequest> validator, AgentRunner runner, CancellationToken ct) =>
            {
                await validator.ValidateAndThrowAsync(request, ct);
                var (quote, scope) = await access.ResolveAsync(token, ct);
                using (scope)
                {
                    var context = new AgentContext(AgentKind.ClosingAgent, quote.TenantId, null, $"Customer ({quote.Company?.Name})", [],
                        DealId: quote.DealId, QuoteId: quote.Id, CompanyId: quote.CompanyId, SubjectKey: $"quote:{quote.Id}");
                    await AgentSse.WriteAsync(http, runner.StreamAsync(new AgentRequest(context, request.ConversationId, request.Message.Trim()), ct), ct);
                }
            })
            .AllowAnonymous().RequireRateLimiting(ApiServiceCollectionExtensions.PublicRateLimit).WithTags("Public quote")
            .WithName("ChatWithClosingAgent").WithSummary("Ask the Closing Agent about this quote (streams server-sent events)")
            .Produces(200, contentType: "text/event-stream").ProducesValidationProblem().ProducesProblem(410);

        return app;
    }
}

/// <summary>Writes agent events as server-sent events (`event: name` + `data: json`), flushing each one.</summary>
internal static class AgentSse
{
    public static async Task WriteAsync(HttpContext http, IAsyncEnumerable<AgentEvent> events, CancellationToken ct)
    {
        var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;
        http.Response.StatusCode = StatusCodes.Status200OK;
        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no"; // nginx: don't buffer the stream
        await http.Response.StartAsync(ct);

        await foreach (var e in events.WithCancellation(ct))
        {
            await http.Response.WriteAsync($"event: {e.Type}\ndata: {JsonSerializer.Serialize(e.Data, json)}\n\n", ct);
            await http.Response.Body.FlushAsync(ct);
        }
    }
}
