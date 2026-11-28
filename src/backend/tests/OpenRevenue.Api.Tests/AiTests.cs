using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.Ai;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Catalog;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Infrastructure.Ai;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class AiTests(ApiFactory factory)
{
    private const string Rep = "sam.rivera@northwind.test";
    private const string Finance = "finance@northwind.test";

    private sealed record SseEvent(string Type, JsonElement Data);

    private static async Task<List<SseEvent>> ChatAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostJsonAsync(url, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        var text = await response.Content.ReadAsStringAsync();
        return text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(block => block.Split('\n'))
            .Select(lines => new SseEvent(lines[0]["event: ".Length..], JsonDocument.Parse(lines[1]["data: ".Length..]).RootElement.Clone()))
            .ToList();
    }

    private static string Reply(List<SseEvent> events) => string.Concat(events.Where(e => e.Type == "delta").Select(e => e.Data.GetProperty("text").GetString()));
    private static IEnumerable<string> ToolsUsed(List<SseEvent> events) => events.Where(e => e.Type == "tool" && e.Data.GetProperty("status").GetString() == "done").Select(e => e.Data.GetProperty("name").GetString()!);
    private static JsonElement Attachment(List<SseEvent> events, string kind) => events.Single(e => e.Type == "attachment" && e.Data.GetProperty("kind").GetString() == kind).Data.GetProperty("payload");

    [Fact]
    public async Task Quote_copilot_proposes_a_priced_draft_that_a_person_saves()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var events = await ChatAsync(rep, "/api/ai/chat/quote-copilot",
            new ChatRequest("Create a quote for Acme: 25 Pro seats annual, 20% discount, add onboarding", null, null));

        Assert.Equal("conversation", events[0].Type);
        Assert.Equal(["find_deals", "propose_quote"], ToolsUsed(events));
        Assert.Equal("done", events[^1].Type);
        var proposal = Attachment(events, "quoteProposal").Deserialize<QuoteProposal>(Json.Options)!;
        Assert.Equal("Acme Corporation", proposal.CompanyName);
        Assert.Equal(["OR-PRO", "OR-ONBOARD"], proposal.Lines.Select(l => l.Sku));
        Assert.Equal(20m, proposal.Lines[0].DiscountPercent);
        Assert.True(proposal.NeedsApproval); // 20% is above the Finance approval guardrail
        Assert.Contains("Finance", string.Join(" ", proposal.ApprovalReasons));
        Assert.Contains("approval", Reply(events));

        // Nothing was saved until the rep confirms.
        var quote = await (await rep.PostJsonAsync("/api/ai/quote-proposals", new CreateDraftFromProposalRequest(
            proposal.DealId, proposal.PriceBookId, proposal.Title, proposal.Lines.Select(l => new CreateDraftLine(l.ProductId, l.Quantity, l.DiscountPercent)).ToList())))
            .ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Draft, quote.Summary.Status);
        Assert.Equal(proposal.Total, quote.Totals.Total);
        Assert.Contains("Quote Copilot", quote.Notes);

        // Every tool call is in the activity log.
        var timeline = await rep.GetJsonAsync<List<ActivityDto>>($"/api/activities?dealId={proposal.DealId}");
        Assert.Contains(timeline!, a => a.Kind == ActivityKind.AiAction && a.Subject.Contains("quote proposal"));

        // The conversation is kept for the panel.
        var latest = await rep.GetJsonAsync<AiConversationDto>("/api/ai/conversations/latest?agent=QuoteCopilot");
        Assert.Contains(latest!.Messages, m => m.Role == "assistant" && m.Attachments.Any(a => a.Kind == "quoteProposal"));
    }

    [Fact]
    public async Task Data_qa_answers_with_a_report_table_and_chart_spec()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var events = await ChatAsync(finance, "/api/ai/chat/data-qa", new ChatRequest("MRR trend last 6 months", null, null));

        Assert.True(ToolsUsed(events).SequenceEqual(["run_report"]), string.Join(" | ", events.Where(e => e.Type is "tool" or "error").Select(e => e.Data.ToString())));
        var answer = Attachment(events, "report");
        Assert.Equal("line", answer.GetProperty("chart").GetProperty("type").GetString());
        Assert.Equal(6, answer.GetProperty("table").GetProperty("rows").GetArrayLength());
        Assert.Contains("MRR went from", Reply(events));

        var byProduct = await ChatAsync(finance, "/api/ai/chat/data-qa", new ChatRequest("What was collected in Q3 by product?", null, null));
        var table = Attachment(byProduct, "report").GetProperty("table");
        Assert.Equal("Products", table.GetProperty("kind").GetString());
        Assert.Equal("collected", Attachment(byProduct, "report").GetProperty("chart").GetProperty("series")[0].GetProperty("key").GetString());
    }

    [Fact]
    public async Task Agents_are_role_scoped()
    {
        var customer = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.PostJsonAsync("/api/ai/chat/data-qa", new ChatRequest("MRR", null, null))).StatusCode);
        var staff = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.PostJsonAsync("/api/portal/chat", new ChatRequest("What do I owe?", null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/collections")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await staff.PostJsonAsync("/api/ai/chat/collections", new ChatRequest("hi", null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await staff.PostJsonAsync("/api/ai/chat/data-qa", new ChatRequest("", null, null))).StatusCode);
    }

    [Fact]
    public async Task Billing_agent_reads_the_customers_account_and_only_proposes_payment()
    {
        var acme = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        var owe = await ChatAsync(acme, "/api/portal/chat", new ChatRequest("What do I owe?", null, null));
        Assert.Equal(["get_account_summary"], ToolsUsed(owe));
        Assert.Contains("(mock)", Reply(owe));

        var unpaid = (await acme.GetJsonAsync<List<InvoiceSummaryDto>>("/api/portal/invoices"))!.FirstOrDefault(i => i.AmountDue > 0);
        if (unpaid is null) return; // another test may have paid Acme's open invoice
        var conversation = owe[0].Data.GetProperty("id").GetGuid();
        var pay = await ChatAsync(acme, "/api/portal/chat", new ChatRequest($"Pay INV-{unpaid.Number}", conversation, null));
        var proposal = Attachment(pay, "paymentProposal").Deserialize<PaymentProposal>(Json.Options)!;
        Assert.Equal((unpaid.Id, unpaid.AmountDue), (proposal.InvoiceId, proposal.Amount));
        // Proposing is not paying: no payment link exists yet.
        var invoice = await acme.GetJsonAsync<InvoiceDetailDto>($"/api/portal/invoices/{unpaid.Id}");
        Assert.Empty(invoice!.Payments);

        Assert.True(await (await acme.PostAsync($"/api/portal/invoices/{unpaid.Id}/email", null)).ReadJsonAsync<bool>());
        Assert.Contains(factory.Emails.To("buyer@acme.test"), m => m.Subject.StartsWith($"Invoice INV-{unpaid.Number}"));
    }

    [Fact]
    public async Task Closing_agent_answers_from_the_knowledge_base_and_escalates_negotiation()
    {
        var token = await SendQuoteAsync();
        var anonymous = factory.CreateClient();

        var security = await ChatAsync(anonymous, $"/api/public/quotes/{token}/chat", new ChatRequest("Is our data encrypted at rest?", null, null));
        Assert.Contains("search_knowledge_base", ToolsUsed(security));
        Assert.Contains("encrypted", Reply(security), StringComparison.OrdinalIgnoreCase);

        var before = factory.Emails.Sent.Count;
        var conversation = security[0].Data.GetProperty("id").GetGuid();
        var discount = await ChatAsync(anonymous, $"/api/public/quotes/{token}/chat", new ChatRequest("Can you give us a better discount?", conversation, null));
        Assert.Contains("escalate_to_rep", ToolsUsed(discount));
        Assert.Contains("Sam Rivera", Attachment(discount, "escalation").GetProperty("repName").GetString());
        Assert.Contains(factory.Emails.Sent.Skip(before), m => m.ToEmail == Rep && m.Subject.StartsWith("Customer question on"));

        Assert.Equal(HttpStatusCode.Gone, (await anonymous.PostJsonAsync($"/api/public/quotes/{new string('x', 43)}/chat", new ChatRequest("hi", null, null))).StatusCode);
    }

    [Fact]
    public async Task Collections_drafts_wait_for_approval_and_send_with_a_payment_link()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var run = await (await finance.PostAsync("/api/collections/run", null)).ReadJsonAsync<CollectionsRunSummary>();
        Assert.True(run.Drafted > 0);
        Assert.False(run.BudgetReached);

        var pending = (await finance.GetJsonAsync<List<CollectionDraftDto>>("/api/collections?status=Pending"))!;
        Assert.Equal(pending.OrderByDescending(d => d.PriorityScore).Select(d => d.Id), pending.Select(d => d.Id));
        Assert.All(pending, d => Assert.Contains(CollectionsRules.PaymentLinkPlaceholder, d.Body));

        var draft = pending[0];
        var before = factory.Emails.Sent.Count;
        var sent = await (await finance.PostJsonAsync($"/api/collections/{draft.Id}/send", new CollectionDraftInput(draft.Subject + " (edited)", draft.Body)))
            .ReadJsonAsync<CollectionDraftDto>();
        Assert.Equal((CollectionDraftStatus.Sent, true, "Morgan Patel"), (sent.Status, sent.EditedByReviewer, sent.ReviewedByName));
        var email = Assert.Single(factory.Emails.Sent.Skip(before));
        Assert.Equal(draft.ToEmail, email.ToEmail);
        Assert.DoesNotContain(CollectionsRules.PaymentLinkPlaceholder, email.TextBody);
        Assert.Contains("http://app.test/pay/", email.TextBody);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await finance.PostJsonAsync($"/api/collections/{draft.Id}/send", new CollectionDraftInput("x", "y"))).StatusCode);
        if (pending.Count > 1)
        {
            var dismissed = await (await finance.PostAsync($"/api/collections/{pending[1].Id}/dismiss", null)).ReadJsonAsync<CollectionDraftDto>();
            Assert.Equal(CollectionDraftStatus.Dismissed, dismissed.Status);
        }

        // The same invoice isn't drafted again while it was just reminded.
        await (await finance.PostAsync("/api/collections/run", null)).ReadJsonAsync<CollectionsRunSummary>();
        Assert.DoesNotContain((await finance.GetJsonAsync<List<CollectionDraftDto>>("/api/collections?status=Pending"))!, d => d.InvoiceId == draft.InvoiceId);
    }

    [Fact]
    public async Task Renewal_signals_brief_flagged_accounts()
    {
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        var run = await (await admin.PostAsync("/api/signals/run", null)).ReadJsonAsync<SignalsRunSummary>();
        Assert.True(run.Briefed > 0);
        var signals = (await admin.GetJsonAsync<List<AccountSignalDto>>("/api/signals"))!;
        Assert.NotEmpty(signals);
        Assert.All(signals, s => Assert.False(string.IsNullOrWhiteSpace(s.Brief) || string.IsNullOrWhiteSpace(s.NextAction)));
        Assert.Contains(signals, s => s.Kinds.Contains("RenewalSoon") || s.Kinds.Contains("PaymentIssues"));
        Assert.Equal(signals.OrderByDescending(s => s.Score).Select(s => s.Id), signals.Select(s => s.Id));
    }

    [Fact]
    public async Task Semantic_search_finds_notes_by_meaning()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var results = (await rep.GetJsonAsync<List<SemanticNoteDto>>("/api/search/semantic?q=" + Uri.EscapeDataString("consolidating regional billing systems")))!;
        Assert.NotEmpty(results);
        Assert.Equal("Acme Corporation", results[0].CompanyName);
        Assert.Equal(HttpStatusCode.BadRequest, (await rep.GetAsync("/api/search/semantic?q=ab")).StatusCode);
    }

    [Fact]
    public async Task Cost_guard_caps_output_tokens_caches_identical_prompts_and_refuses_over_budget()
    {
        await using var scope = factory.Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(DemoTenant.Id);
        var options = Options.Create(new AiOptions
        {
            MaxOutputTokens = 300,
            DailyCapUsd = 0.08m,
            TotalCapUsd = 100m,
            Rates = { [AiOptions.MockChatModel] = new ModelRate { InputPerMillionUsd = 200m, OutputPerMillionUsd = 0m } },
        });
        var ledger = new AiSpendLedger(scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System,
            scope.ServiceProvider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<AiSpendLedger>>());
        var spy = new SpyChatClient(new MockChatClient(TimeProvider.System));
        var guard = new AiCostGuardChatClient(spy, ledger, options, scope.ServiceProvider.GetRequiredService<ITenantContext>(), scope.ServiceProvider.GetRequiredService<ICurrentUser>());
        var start = (await ledger.GetStatusAsync(default)).SpentTodayUsd;
        var unique = Guid.NewGuid().ToString("N");
        var chatOptions = AiCallContext.ChatOptions(AgentKind.Collections);
        chatOptions.MaxOutputTokens = 5000;
        var prompt = "{\"invoice\":\"INV-1\",\"contactFirstName\":\"Pat\",\"amountDue\":100,\"currency\":\"USD\",\"daysOverdue\":20,\"tone\":\"Firm\",\"pad\":\"" + new string('x', 160) + unique + "\"}";

        // 1st call: priced and recorded, output capped at the configured maximum.
        await guard.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], chatOptions);
        Assert.Equal(300, spy.LastOptions!.MaxOutputTokens);
        var afterFirst = (await ledger.GetStatusAsync(default)).SpentTodayUsd;
        Assert.True(afterFirst > start);

        // 2nd identical call: served from the cache — no model call, no cost.
        await guard.GetResponseAsync([new ChatMessage(ChatRole.User, prompt)], chatOptions);
        Assert.Equal(1, spy.Calls);
        Assert.Equal(afterFirst, (await ledger.GetStatusAsync(default)).SpentTodayUsd);

        // Once today's spend would pass the daily cap, calls are refused before reaching the model.
        var big = new string('y', 4000) + unique;
        await Assert.ThrowsAsync<AiBudgetExceededException>(() => guard.GetResponseAsync([new ChatMessage(ChatRole.User, big)], chatOptions));
        Assert.Equal(1, spy.Calls);

        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.True(await db.AiUsages.AnyAsync(u => u.Cached && u.Agent == AgentKind.Collections));

        // The budget endpoint reports Mock mode and the spend.
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        var budget = await admin.GetJsonAsync<AiBudgetStatus>("/api/ai/budget");
        Assert.Equal(("Mock", 0.75m, 8.00m), (budget!.Mode, budget.DailyCapUsd, budget.TotalCapUsd));
        Assert.True(budget.CallsToday > 0);
    }

    private sealed class SpyChatClient(IChatClient inner) : DelegatingChatClient(inner)
    {
        public int Calls { get; private set; }
        public ChatOptions? LastOptions { get; private set; }

        public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastOptions = options;
            return base.GetResponseAsync(messages, options, cancellationToken);
        }
    }

    /// <summary>Sends a fresh quote on an open deal owned by Sam Rivera and returns its public token.</summary>
    private async Task<string> SendQuoteAsync()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var me = await rep.GetJsonAsync<Application.Features.Auth.UserDto>("/api/auth/me");
        var board = await rep.GetJsonAsync<DealBoardDto>("/api/deals/board");
        var deal = board!.Columns.Where(c => !c.Stage.IsClosed()).SelectMany(c => c.Deals).First(d => d.PrimaryContactId is not null && d.OwnerId == me!.Id);
        var quote = await (await rep.PostJsonAsync("/api/quotes", new CreateQuoteRequest(deal.Id, null, null, null))).ReadJsonAsync<QuoteDetailDto>();
        var catalog = await rep.GetJsonAsync<PriceBookDetailDto>($"/api/price-books/{quote.PriceBookId}");
        var pro = catalog!.Entries.Single(e => e.Sku == "OR-PRO");
        await (await rep.PutJsonAsync($"/api/quotes/{quote.Summary.Id}", new UpdateQuoteRequest(
            quote.Summary.Title, quote.ContactId, quote.Summary.ValidUntil, quote.PriceBookId, quote.TemplateId, quote.Terms, null,
            [new QuoteLineInput(pro.ProductId, 10, 5m, null)]))).ReadJsonAsync<QuoteDetailDto>();
        var sent = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/send", null)).ReadJsonAsync<QuoteDetailDto>();
        return sent.PublicUrl!.Split('/').Last();
    }
}
