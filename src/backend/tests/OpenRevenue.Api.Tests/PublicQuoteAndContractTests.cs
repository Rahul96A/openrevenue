using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Catalog;
using OpenRevenue.Application.Features.Contracts;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class PublicQuoteAndContractTests(ApiFactory factory)
{
    private const string Rep = "sam.rivera@northwind.test";
    private const string Finance = "finance@northwind.test";

    // A genuine 1×1 PNG.
    private const string TinyPng = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

    [Fact]
    public async Task Customer_views_and_signs_and_the_deal_is_won_with_a_contract_and_signed_pdf()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (sent, token) = await SendNewQuoteAsync(rep);
        var anonymous = factory.CreateClient();

        var view = await anonymous.GetJsonAsync<PublicQuoteDto>($"/api/public/quotes/{token}");
        Assert.Equal(QuoteStatus.Sent, view!.Status);
        Assert.Equal("Northwind Demo", view.TenantName);
        Assert.NotEmpty(view.Lines);
        Assert.Contains("not a certified e-signature", view.ConsentText);
        Assert.NotNull((await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{sent.Summary.Id}"))!.ViewedAt);

        var before = factory.Emails.Sent.Count;
        var signed = await (await anonymous.PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat Buyer", "PAT@example.test", SignatureMethod.Typed, "Pat Buyer", null, true))).ReadJsonAsync<PublicQuoteDto>();

        Assert.Equal(QuoteStatus.Accepted, signed.Status);
        Assert.NotNull(signed.Signature);
        Assert.Matches("^C-\\d{4,}$", signed.Signature!.ContractNumber);
        Assert.Matches("^[0-9a-f]{64}$", signed.Signature.DocumentSha256);

        // Back office: quote accepted, deal won, contract created with the signature evidence.
        var quote = await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{sent.Summary.Id}");
        Assert.Equal(QuoteStatus.Accepted, quote!.Summary.Status);
        Assert.Equal("Pat Buyer", quote.Acceptance!.SignerName);
        var deal = await rep.GetJsonAsync<DealDetailDto>($"/api/deals/{sent.Summary.DealId}");
        Assert.Equal(DealStage.ClosedWon, deal!.Deal.Stage);
        Assert.Equal(sent.Totals.Total, deal.Deal.Amount);

        var contract = await rep.GetJsonAsync<ContractDetailDto>($"/api/contracts/{quote.Acceptance.ContractId}");
        Assert.Equal(ContractStatus.Active, contract!.Summary.Status);
        Assert.Equal(contract.Summary.StartDate.AddMonths(12).AddDays(-1), contract.Summary.EndDate);
        Assert.Equal(RenewalType.AutoRenew, contract.Summary.RenewalType);
        Assert.Equal(sent.Totals.RecurringAnnualTotal, contract.Summary.AnnualRecurringValue);
        Assert.Equal(signed.Signature.DocumentSha256, contract.Signature!.AcceptedPdfSha256);
        Assert.Equal(("pat@example.test", SignatureMethod.Typed), (contract.Signature.SignerEmail, contract.Signature.Method));
        Assert.NotEqual(contract.Signature.AcceptedPdfSha256, contract.Signature.SignedPdfSha256);

        var signedPdf = await rep.GetAsync($"/api/contracts/{contract.Summary.Id}/signed-pdf");
        Assert.Equal("%PDF"u8.ToArray(), (await signedPdf.Content.ReadAsByteArrayAsync())[..4]);
        var publicPdf = await anonymous.GetAsync($"/api/public/quotes/{token}/pdf");
        Assert.EndsWith("-signed.pdf", publicPdf.Content.Headers.ContentDisposition?.FileName?.Trim('"'));

        var emails = factory.Emails.Sent.Skip(before).ToList();
        Assert.Contains(emails, m => m.ToEmail == "pat@example.test" && m.Subject.StartsWith("Signed:"));
        Assert.Contains(emails, m => m.Subject.Contains("accepted") && m.Subject.Contains(signed.Signature.ContractNumber));

        // The same link can't be used to sign twice.
        var again = await anonymous.PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat Buyer", "pat@example.test", SignatureMethod.Typed, "Pat Buyer", null, true));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
    }

    [Fact]
    public async Task Drawn_signatures_must_be_a_png_and_terms_must_be_accepted()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (_, token) = await SendNewQuoteAsync(rep);
        var anonymous = factory.CreateClient();

        var notPng = await anonymous.PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat", "pat@example.test", SignatureMethod.Drawn, null, "data:image/png;base64,bm90IGEgcG5n", true));
        Assert.Equal(HttpStatusCode.BadRequest, notPng.StatusCode);

        var noConsent = await anonymous.PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat", "pat@example.test", SignatureMethod.Drawn, null, TinyPng, false));
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);

        var signed = await (await anonymous.PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat", "pat@example.test", SignatureMethod.Drawn, null, TinyPng, true))).ReadJsonAsync<PublicQuoteDto>();
        Assert.Equal(QuoteStatus.Accepted, signed.Status);
    }

    [Fact]
    public async Task Customer_can_decline_with_a_reason()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (sent, token) = await SendNewQuoteAsync(rep);

        var declined = await (await factory.CreateClient().PostJsonAsync($"/api/public/quotes/{token}/decline",
            new DeclineQuoteRequest("Went with a cheaper option"))).ReadJsonAsync<PublicQuoteDto>();

        Assert.Equal(QuoteStatus.Declined, declined.Status);
        var quote = await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{sent.Summary.Id}");
        Assert.Equal("Went with a cheaper option", quote!.DeclineReason);
        Assert.True(quote.Actions.CanRevise);
    }

    [Fact]
    public async Task Expired_and_unknown_links_return_410()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (sent, token) = await SendNewQuoteAsync(rep);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(DemoTenant.Id);
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var quote = await db.Quotes.SingleAsync(q => q.Id == sent.Summary.Id);
            quote.PublicTokenExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1);
            await db.SaveChangesAsync();
        }

        var anonymous = factory.CreateClient();
        var expired = await anonymous.GetAsync($"/api/public/quotes/{token}");
        Assert.Equal(HttpStatusCode.Gone, expired.StatusCode);
        Assert.Contains("expired", await expired.Content.ReadAsStringAsync());
        Assert.Equal(QuoteStatus.Expired, (await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{sent.Summary.Id}"))!.Summary.Status);

        Assert.Equal(HttpStatusCode.Gone, (await anonymous.GetAsync($"/api/public/quotes/{new string('x', 43)}")).StatusCode);
        Assert.Equal(HttpStatusCode.Gone, (await anonymous.GetAsync("/api/public/quotes/bad!token")).StatusCode);
    }

    [Fact]
    public async Task Seeded_contracts_feed_the_renewal_calendar_and_alerts_fire_once()
    {
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        var all = await admin.GetJsonAsync<PagedResult<ContractSummaryDto>>("/api/contracts?pageSize=100");
        Assert.True(all!.TotalCount >= 18);
        Assert.Equal(4, all.Items.Count(c => c.Status == ContractStatus.Renewed));
        Assert.Contains(all.Items, c => c.HasSignature);

        var renewals = (await admin.GetJsonAsync<List<ContractSummaryDto>>("/api/contracts/renewals?days=365"))!;
        Assert.NotEmpty(renewals);
        Assert.Equal(renewals.OrderBy(c => c.EndDate).Select(c => c.Id), renewals.Select(c => c.Id));
        Assert.All(renewals, c => Assert.InRange(c.DaysUntilEnd, 0, 365));

        var first = await (await admin.PostAsync("/api/admin/jobs/contract-renewals/run", null)).ReadJsonAsync<RenewalRunSummary>();
        var expectedAlerts = renewals.Count(c => c.DaysUntilEnd <= 90);
        Assert.Equal(expectedAlerts, first.AlertsCreated);
        var second = await (await admin.PostAsync("/api/admin/jobs/contract-renewals/run", null)).ReadJsonAsync<RenewalRunSummary>();
        Assert.Equal(0, second.AlertsCreated);

        if (renewals.FirstOrDefault(c => c.DaysUntilEnd <= 90) is { } soon)
        {
            var timeline = await admin.GetJsonAsync<List<ActivityDto>>($"/api/activities?dealId={soon.DealId}");
            Assert.Contains(timeline!, a => a.Kind == ActivityKind.Task && a.Subject.StartsWith("Renewal in") && a.AssigneeId == soon.OwnerId);
        }
    }

    [Fact]
    public async Task Renewal_settings_can_change_and_only_finance_can_terminate()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var active = (await rep.GetJsonAsync<PagedResult<ContractSummaryDto>>("/api/contracts?status=Active&pageSize=100"))!.Items.Last();

        var updated = await (await rep.PutJsonAsync($"/api/contracts/{active.Id}", new UpdateContractRequest(RenewalType.Manual, 60, "Wants a two-year option")))
            .ReadJsonAsync<ContractDetailDto>();
        Assert.Equal((RenewalType.Manual, 60), (updated.Summary.RenewalType, updated.NoticeDays));
        Assert.Equal(updated.Summary.EndDate.AddDays(-60), updated.Summary.NoticeDeadline);

        Assert.Equal(HttpStatusCode.Forbidden, (await rep.PostJsonAsync($"/api/contracts/{active.Id}/terminate", new TerminateContractRequest("x"))).StatusCode);
        var terminated = await (await finance.PostJsonAsync($"/api/contracts/{active.Id}/terminate", new TerminateContractRequest("Company acquired")))
            .ReadJsonAsync<ContractDetailDto>();
        Assert.Equal(ContractStatus.Terminated, terminated.Summary.Status);
        Assert.False(terminated.Actions.CanEdit);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await rep.PutJsonAsync($"/api/contracts/{active.Id}", new UpdateContractRequest(RenewalType.AutoRenew, 30, null))).StatusCode);
    }

    /// <summary>Creates a quote on an open deal within guardrails and sends it; returns the quote and its public token.</summary>
    private static async Task<(QuoteDetailDto Quote, string Token)> SendNewQuoteAsync(HttpClient rep)
    {
        var board = await rep.GetJsonAsync<DealBoardDto>("/api/deals/board");
        var deal = board!.Columns.Where(c => !c.Stage.IsClosed()).SelectMany(c => c.Deals).First(d => d.PrimaryContactId is not null);
        var quote = await (await rep.PostJsonAsync("/api/quotes", new CreateQuoteRequest(deal.Id, null, null, null))).ReadJsonAsync<QuoteDetailDto>();
        var catalog = await rep.GetJsonAsync<PriceBookDetailDto>($"/api/price-books/{quote.PriceBookId}");
        var pro = catalog!.Entries.Single(e => e.Sku == "OR-PRO");
        var onboarding = catalog.Entries.Single(e => e.Sku == "OR-ONBOARD");
        await (await rep.PutJsonAsync($"/api/quotes/{quote.Summary.Id}", new UpdateQuoteRequest(
            quote.Summary.Title, quote.ContactId, quote.Summary.ValidUntil, quote.PriceBookId, quote.TemplateId, quote.Terms, null,
            [new QuoteLineInput(pro.ProductId, 12, 5m, null), new QuoteLineInput(onboarding.ProductId, 1, 0m, null)]))).ReadJsonAsync<QuoteDetailDto>();
        var sent = await (await rep.PostAsync($"/api/quotes/{quote.Summary.Id}/send", null)).ReadJsonAsync<QuoteDetailDto>();
        return (sent, sent.PublicUrl!.Split('/').Last());
    }
}
