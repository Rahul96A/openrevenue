using System.Net;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Catalog;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class QuoteWorkflowTests(ApiFactory factory)
{
    private const string Rep = "sam.rivera@northwind.test";
    private const string Finance = "finance@northwind.test";

    [Fact]
    public async Task Discount_above_15_percent_goes_through_finance_approval_then_send_revise_and_diff()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var deal = await OpenDealAsync(rep);

        var quote = await (await rep.PostJsonAsync("/api/quotes", new CreateQuoteRequest(deal.Id, null, null, null))).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Draft, quote.Summary.Status);
        Assert.Equal(1, quote.Summary.Version);
        Assert.True(quote.Summary.Number >= 1001);
        Assert.Equal("Standard (USD)", quote.PriceBookName);

        var catalog = await rep.GetJsonAsync<PriceBookDetailDto>($"/api/price-books/{quote.PriceBookId}");
        var pro = catalog!.Entries.Single(e => e.Sku == "OR-PRO");
        var onboarding = catalog.Entries.Single(e => e.Sku == "OR-ONBOARD");
        var request = Draft(quote, [new QuoteLineInput(pro.ProductId, 25, 20m, null), new QuoteLineInput(onboarding.ProductId, 1, 0m, null)]);

        // Live preview prices on the server (volume band 25–99 → 528) and flags the guardrail.
        var preview = await (await rep.PostJsonAsync($"/api/quotes/{quote.Summary.Id}/preview", request)).ReadJsonAsync<QuotePreviewDto>();
        Assert.Equal(528m, preview.Lines[0].ListUnitPrice);
        Assert.Equal("Finance", Assert.Single(preview.Guardrails.RequiredApprovals).ApproverRole);

        var saved = await (await rep.PutJsonAsync($"/api/quotes/{quote.Summary.Id}", request)).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(25 * 528 * 0.8m + 5_000m, saved.Totals.Total);
        Assert.False(saved.Actions.CanSend);
        Assert.True(saved.Actions.CanSubmit);

        var emailsBefore = factory.Emails.Sent.Count;
        var submitted = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/submit", null)).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.PendingApproval, submitted.Summary.Status);
        var approval = Assert.Single(submitted.Approvals);
        Assert.Equal((ApprovalStatus.Pending, "Finance"), (approval.Status, approval.ApproverRole));
        var newEmails = factory.Emails.Sent.Skip(emailsBefore).ToList();
        Assert.True(newEmails.Any(m => m.ToEmail == Finance && m.Subject.StartsWith("Approval needed")),
            $"emails since submit: [{string.Join(", ", newEmails.Select(m => m.ToEmail + ": " + m.Subject))}], total {factory.Emails.Sent.Count}");

        // Reps can't approve their own discounts.
        var repApprove = await rep.PostJsonAsync($"/api/quotes/{quote.Summary.Id}/approvals/{approval.Id}/approve", new ApprovalDecisionRequest(null));
        Assert.Equal(HttpStatusCode.Forbidden, repApprove.StatusCode);

        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        Assert.Contains((await finance.GetJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending"))!, p => p.QuoteId == quote.Summary.Id);
        var beforeDecision = factory.Emails.Sent.Count;
        var approved = await (await finance.PostJsonAsync($"/api/quotes/{quote.Summary.Id}/approvals/{approval.Id}/approve",
            new ApprovalDecisionRequest("Strategic logo"))).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Approved, approved.Summary.Status);
        // The quote owner (the deal owner) hears about the decision.
        Assert.Contains(factory.Emails.Sent.Skip(beforeDecision), m => m.Subject == $"{quote.Summary.DisplayNumber} v1 approved");

        var sent = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/send", null)).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Sent, sent.Summary.Status);
        Assert.StartsWith("http://app.test/q/", sent.PublicUrl);
        var customerEmail = Assert.Single(factory.Emails.To(sent.ContactEmail!), m => m.Subject.Contains(sent.Summary.DisplayNumber));
        Assert.Contains(sent.PublicUrl!, customerEmail.HtmlBody);
        Assert.Contains("Northwind Demo", customerEmail.HtmlBody); // branded with the caller's tenant, never another one

        var pdf = await rep.GetAsync($"/api/quotes/{quote.Summary.Id}/pdf");
        Assert.Equal("application/pdf", pdf.Content.Headers.ContentType?.MediaType);
        Assert.Equal("%PDF"u8.ToArray(), (await pdf.Content.ReadAsByteArrayAsync())[..4]);

        // Revise → v2 draft; v1 is superseded and its public link stops working.
        var v2 = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/revise", null)).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal((2, QuoteStatus.Draft), (v2.Summary.Version, v2.Summary.Status));
        Assert.Equal(quote.Summary.Number, v2.Summary.Number);
        Assert.Null(v2.PublicUrl);
        var v1 = await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{quote.Summary.Id}");
        Assert.Equal(QuoteStatus.Superseded, v1!.Summary.Status);
        Assert.Null(v1.PublicUrl);

        await (await rep.PutJsonAsync($"/api/quotes/{v2.Summary.Id}",
            Draft(v2, [new QuoteLineInput(pro.ProductId, 30, 20m, null), new QuoteLineInput(onboarding.ProductId, 1, 0m, null)]))).ReadJsonAsync<QuoteDetailDto>();
        var diff = await rep.GetJsonAsync<QuoteDiffDto>($"/api/quotes/{v2.Summary.Id}/diff");
        var change = Assert.Single(diff!.LineChanges);
        Assert.Equal((LineChangeType.Changed, "OR-PRO", 25, 30), (change.Change, change.Sku, change.FromQuantity!.Value, change.ToQuantity!.Value));
    }

    [Fact]
    public async Task Hard_limit_blocks_submit_and_send()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var quote = await NewQuoteWithProAsync(rep, discount: 35m);

        Assert.True(quote.Guardrails.IsBlocked);
        Assert.False(quote.Actions.CanSubmit);
        var submit = await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/submit", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, submit.StatusCode);
        Assert.Contains("quote_blocked", await submit.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/send", null)).StatusCode);
    }

    [Fact]
    public async Task Quotes_within_guardrails_can_be_sent_without_approval()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var quote = await NewQuoteWithProAsync(rep, discount: 10m);
        Assert.True(quote.Actions.CanSend, quote.Actions.SendBlockedReason);

        var sent = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/send", null)).ReadJsonAsync<QuoteDetailDto>();

        Assert.Equal(QuoteStatus.Sent, sent.Summary.Status);
        Assert.Empty(sent.Approvals);
        Assert.NotNull(sent.ApprovedAt);
    }

    [Fact]
    public async Task Rejection_needs_a_comment_and_editing_returns_the_quote_to_draft()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var quote = await NewQuoteWithProAsync(rep, discount: 18m);
        var submitted = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/submit", null)).ReadJsonAsync<QuoteDetailDto>();
        var approvalId = submitted.Approvals.Single().Id;

        var noComment = await finance.PostJsonAsync($"/api/quotes/{quote.Summary.Id}/approvals/{approvalId}/reject", new ApprovalDecisionRequest(" "));
        Assert.Equal(HttpStatusCode.BadRequest, noComment.StatusCode);

        var rejected = await (await finance.PostJsonAsync($"/api/quotes/{quote.Summary.Id}/approvals/{approvalId}/reject",
            new ApprovalDecisionRequest("Max 12% for this segment"))).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Rejected, rejected.Summary.Status);
        Assert.False(rejected.Actions.CanEdit); // actions are computed for the caller: Finance can't edit quotes
        Assert.True((await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{quote.Summary.Id}"))!.Actions.CanEdit);

        var edited = await (await rep.PutJsonAsync($"/api/quotes/{quote.Summary.Id}",
            Draft(rejected, rejected.Lines.Select(l => new QuoteLineInput(l.ProductId, l.Quantity, 12m, null)).ToList()))).ReadJsonAsync<QuoteDetailDto>();
        Assert.Equal(QuoteStatus.Draft, edited.Summary.Status);
        Assert.Empty(edited.Approvals);
        Assert.True(edited.Actions.CanSend, edited.Actions.SendBlockedReason);
    }

    [Fact]
    public async Task Seeded_quotes_cover_every_status_and_route_approvals_by_role()
    {
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        var all = await admin.GetJsonAsync<PagedResult<QuoteSummaryDto>>("/api/quotes?pageSize=100&includeSuperseded=true");
        var statuses = all!.Items.Select(q => q.Status).ToHashSet();
        foreach (var expected in new[] { QuoteStatus.Draft, QuoteStatus.PendingApproval, QuoteStatus.Approved, QuoteStatus.Rejected,
                     QuoteStatus.Sent, QuoteStatus.Accepted, QuoteStatus.Declined, QuoteStatus.Expired, QuoteStatus.Superseded })
        {
            Assert.Contains(expected, statuses);
        }

        Assert.True(all.Items.Select(q => q.Number).Distinct().Count() >= 30);

        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var financeInbox = await finance.GetJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending");
        Assert.Contains(financeInbox!, p => p.Title == "Globex Industries — Enterprise plan" && p.ApproverRole == "Finance");
        Assert.All(financeInbox!, p => Assert.Equal("Finance", p.ApproverRole));

        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Empty((await rep.GetJsonAsync<List<PendingApprovalDto>>("/api/approvals/pending"))!);
    }

    [Fact]
    public async Task Finance_manages_the_catalog_and_reps_cannot()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var input = new ProductInput($"T-{Guid.NewGuid():N}"[..12], "Test storage", null, ProductType.Recurring, BillingPeriod.Monthly, "block", "Add-ons", true);

        Assert.Equal(HttpStatusCode.Forbidden, (await rep.PostJsonAsync("/api/products", input)).StatusCode);
        var product = await (await finance.PostJsonAsync("/api/products", input)).ReadJsonAsync<ProductDto>();
        Assert.Equal(input.Sku.ToUpperInvariant(), product.Sku);

        var books = await finance.GetJsonAsync<List<PriceBookDto>>("/api/price-books");
        var standard = books!.Single(b => b.IsDefault);

        var gap = new PriceBookEntryInput(PricingModel.Graduated, 0, [new PriceTierDto(1, 5, 40), new PriceTierDto(7, null, 30)]);
        Assert.Equal(HttpStatusCode.BadRequest, (await finance.PutJsonAsync($"/api/price-books/{standard.Id}/entries/{product.Id}", gap)).StatusCode);

        var tiers = new PriceBookEntryInput(PricingModel.Graduated, 0, [new PriceTierDto(1, 5, 40), new PriceTierDto(6, null, 30)]);
        var book = await (await finance.PutJsonAsync($"/api/price-books/{standard.Id}/entries/{product.Id}", tiers)).ReadJsonAsync<PriceBookDetailDto>();
        var entry = book.Entries.Single(e => e.ProductId == product.Id);
        Assert.Equal((PricingModel.Graduated, 2, 40m), (entry.PricingModel, entry.Tiers.Count, entry.UnitPrice));
    }

    private static UpdateQuoteRequest Draft(QuoteDetailDto quote, IReadOnlyList<QuoteLineInput> lines) => new(
        quote.Summary.Title, quote.ContactId, quote.Summary.ValidUntil, quote.PriceBookId, quote.TemplateId, quote.Terms, quote.Notes, lines);

    private static async Task<DealSummaryDto> OpenDealAsync(HttpClient client)
    {
        var board = await client.GetJsonAsync<DealBoardDto>("/api/deals/board");
        return board!.Columns.Single(c => c.Stage == DealStage.Negotiation).Deals.First(d => d.PrimaryContactId is not null);
    }

    private static async Task<QuoteDetailDto> NewQuoteWithProAsync(HttpClient rep, decimal discount)
    {
        var deal = await OpenDealAsync(rep);
        var quote = await (await rep.PostJsonAsync("/api/quotes", new CreateQuoteRequest(deal.Id, null, null, null))).ReadJsonAsync<QuoteDetailDto>();
        var catalog = await rep.GetJsonAsync<PriceBookDetailDto>($"/api/price-books/{quote.PriceBookId}");
        var pro = catalog!.Entries.Single(e => e.Sku == "OR-PRO");
        return await (await rep.PutJsonAsync($"/api/quotes/{quote.Summary.Id}",
            Draft(quote, [new QuoteLineInput(pro.ProductId, 10, discount, null)]))).ReadJsonAsync<QuoteDetailDto>();
    }
}
