using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Auth;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Catalog;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.Portal;
using OpenRevenue.Application.Features.PublicQuotes;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Seed;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed partial class BillingAndPortalTests(ApiFactory factory)
{
    private const string Rep = "sam.rivera@northwind.test";
    private const string Finance = "finance@northwind.test";
    private const string AcmeBuyer = "buyer@acme.test";

    [Fact]
    public async Task Signing_creates_a_subscription_and_the_billing_run_invoices_it_once_with_tax()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var (subscription, invoice) = await SignAndBillAsync();

        Assert.Equal(SubscriptionStatus.Active, subscription.Summary.Status);
        Assert.NotNull(subscription.ContractNumber);
        Assert.Contains(subscription.Changes, c => c.Kind == SubscriptionChangeKind.Created);
        Assert.True(subscription.Summary.NextBillingDate > Today);

        Assert.Equal(InvoiceStatus.Open, invoice.Summary.Status);
        Assert.True(invoice.Summary.Number > 1000);
        Assert.Equal(Today, invoice.Summary.IssueDate);
        Assert.Equal(Today.AddDays(30), invoice.Summary.DueDate);
        Assert.Contains(invoice.Lines, l => l.Kind == InvoiceLineKind.Recurring);
        Assert.Contains(invoice.Lines, l => l.Kind == InvoiceLineKind.OneTime); // onboarding fee on the first invoice
        Assert.NotNull(invoice.TaxName); // every seeded country has a tax rule
        Assert.Equal(invoice.Subtotal + invoice.TaxTotal, invoice.Summary.Total);
        Assert.Equal(decimal.Round(invoice.Subtotal * invoice.TaxRatePercent / 100m, 2), invoice.TaxTotal);
        Assert.NotNull(invoice.SentAt);
        Assert.Contains(factory.Emails.Sent, m => m.Subject.Contains($"INV-{invoice.Summary.Number}"));

        // Nothing is due again until the next period: the run is idempotent.
        var again = await (await finance.PostAsync("/api/admin/jobs/billing/run", null)).ReadJsonAsync<BillingRunSummary>();
        Assert.Equal(0, again.InvoicesCreated);

        var pdf = await finance.GetAsync($"/api/invoices/{invoice.Summary.Id}/pdf");
        Assert.Equal("%PDF"u8.ToArray(), (await pdf.Content.ReadAsByteArrayAsync())[..4]);
    }

    [Fact]
    public async Task Partial_then_full_manual_payments_settle_the_invoice_and_overpayment_is_refused()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (_, invoice) = await SignAndBillAsync();
        var half = decimal.Round(invoice.Summary.AmountDue / 2, 2);

        Assert.Equal(HttpStatusCode.Forbidden, (await rep.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/payments",
            new RecordPaymentRequest(half, PaymentMethod.BankTransfer, null, "REM-1", null))).StatusCode);

        var partial = await (await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/payments",
            new RecordPaymentRequest(half, PaymentMethod.BankTransfer, Today, "REM-1", null))).ReadJsonAsync<InvoiceDetailDto>();
        Assert.Equal(InvoiceStatus.PartiallyPaid, partial.Summary.Status);
        Assert.Equal(invoice.Summary.Total - half, partial.Summary.AmountDue);

        var over = await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/payments",
            new RecordPaymentRequest(partial.Summary.AmountDue + 1, PaymentMethod.Ach, null, null, null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);

        var paid = await (await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/payments",
            new RecordPaymentRequest(partial.Summary.AmountDue, PaymentMethod.Ach, null, "ACH-2", null))).ReadJsonAsync<InvoiceDetailDto>();
        Assert.Equal((InvoiceStatus.Paid, 0m), (paid.Summary.Status, paid.Summary.AmountDue));
        Assert.Equal(2, paid.Payments.Count);
        Assert.NotNull(paid.PaidAt);
        Assert.False(paid.Actions.CanRecordPayment);

        // Paid invoices can't be voided.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/void", new VoidInvoiceRequest("Mistake"))).StatusCode);
    }

    [Fact]
    public async Task Credit_notes_reduce_the_balance_and_unpaid_invoices_can_be_voided()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var (_, invoice) = await SignAndBillAsync();

        var tooMuch = await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/credit-notes", new CreditNoteRequest(invoice.Summary.AmountDue + 1, "x"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMuch.StatusCode);

        var credited = await (await finance.PostJsonAsync($"/api/invoices/{invoice.Summary.Id}/credit-notes",
            new CreditNoteRequest(100m, "Goodwill credit"))).ReadJsonAsync<InvoiceDetailDto>();
        Assert.Equal(100m, credited.CreditApplied);
        Assert.Equal(invoice.Summary.Total - 100m, credited.Summary.AmountDue);
        var note = Assert.Single(credited.CreditNotes);
        Assert.Equal(CreditNoteStatus.Applied, note.Status);

        var (_, other) = await SignAndBillAsync();
        var voided = await (await finance.PostJsonAsync($"/api/invoices/{other.Summary.Id}/void", new VoidInvoiceRequest("Billed in error")))
            .ReadJsonAsync<InvoiceDetailDto>();
        Assert.Equal((InvoiceStatus.Void, 0m, "Billed in error"), (voided.Summary.Status, voided.Summary.AmountDue, voided.VoidReason));
    }

    [Fact]
    public async Task Billing_summary_reports_receivables_aging_and_mrr_from_the_seeded_history()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var summary = await finance.GetJsonAsync<BillingSummaryDto>("/api/invoices/summary");

        Assert.True(summary!.ActiveSubscriptions >= 14);
        Assert.True(summary.Mrr > 0);
        Assert.True(summary.OverdueCount > 0);
        Assert.Equal(5, summary.Aging.Count);
        Assert.Equal(summary.OpenReceivables, summary.Aging.Sum(b => b.Amount));

        var all = await finance.GetJsonAsync<PagedResult<InvoiceSummaryDto>>("/api/invoices?pageSize=100");
        Assert.True(all!.TotalCount >= 100);
        var overdue = await finance.GetJsonAsync<PagedResult<InvoiceSummaryDto>>("/api/invoices?status=Overdue&pageSize=100");
        Assert.All(overdue!.Items, i => Assert.True(i.DaysOverdue > 0 && i.AmountDue > 0));

        var subscriptions = await finance.GetJsonAsync<PagedResult<SubscriptionSummaryDto>>("/api/subscriptions?pageSize=100");
        Assert.Equal(4, subscriptions!.Items.Count(s => s.Status == SubscriptionStatus.Canceled));
        Assert.Contains(subscriptions.Items, s => s.BillingCycle == BillingCycle.Monthly);
        Assert.Contains(subscriptions.Items, s => s.BillingCycle == BillingCycle.Quarterly);
        Assert.Contains(subscriptions.Items, s => s.BillingCycle == BillingCycle.Annual);

        var taxRules = await finance.GetJsonAsync<List<TaxRuleDto>>("/api/tax-rules");
        Assert.Contains(taxRules!, r => r is { Country: "GB", RatePercent: 20m });
    }

    [Fact]
    public async Task Upgrades_invoice_the_proration_now_and_downgrades_credit_the_next_invoice()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var (subscription, _) = await SignAndBillAsync();
        var seats = subscription.Items.First(i => i.IsRecurring);

        var preview = await (await rep.PostJsonAsync($"/api/subscriptions/{subscription.Summary.Id}/changes/preview",
            new ChangeQuantityRequest(seats.Id, seats.Quantity + 4))).ReadJsonAsync<ProrationPreviewDto>();
        Assert.Equal(preview.TotalDays, preview.RemainingDays); // changed on the first day of the period
        Assert.InRange(preview.ProrationAmount - decimal.Round(4 * seats.UnitPrice, 2), -0.01m, 0.01m);

        var upgraded = await (await rep.PostJsonAsync($"/api/subscriptions/{subscription.Summary.Id}/changes",
            new ChangeQuantityRequest(seats.Id, seats.Quantity + 4))).ReadJsonAsync<SubscriptionDetailDto>();
        var upgrade = upgraded.Changes.First(c => c.Kind == SubscriptionChangeKind.QuantityChange);
        Assert.NotNull(upgrade.InvoiceId);
        var proration = await rep.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{upgrade.InvoiceId}");
        var line = Assert.Single(proration!.Lines);
        Assert.Equal((InvoiceLineKind.Proration, preview.ProrationAmount), (line.Kind, line.Amount));
        Assert.True(proration.TaxTotal > 0);

        var downgraded = await (await rep.PostJsonAsync($"/api/subscriptions/{subscription.Summary.Id}/changes",
            new ChangeQuantityRequest(seats.Id, seats.Quantity - 2))).ReadJsonAsync<SubscriptionDetailDto>();
        var downgrade = downgraded.Changes.First(c => c.Kind == SubscriptionChangeKind.QuantityChange && c.CreditNoteId != null);
        Assert.True(downgrade.ProrationAmount < 0);
        Assert.Equal(seats.Quantity - 2, downgraded.Items.Single(i => i.Id == seats.Id).Quantity);

        // The credit is applied automatically to the next period's invoice.
        await MoveNextBillingToTodayAsync(subscription.Summary.Id);
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        await (await finance.PostAsync("/api/admin/jobs/billing/run", null)).ReadJsonAsync<BillingRunSummary>();
        var after = await rep.GetJsonAsync<SubscriptionDetailDto>($"/api/subscriptions/{subscription.Summary.Id}");
        var next = await rep.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{after!.Invoices.First(i => i.Id != upgrade.InvoiceId && i.IssueDate == Today && i.Id != subscription.Invoices[0].Id).Id}");
        Assert.True(next!.CreditApplied >= -downgrade.ProrationAmount); // older open credits for the company may apply too
    }

    [Fact]
    public async Task Cancel_at_period_end_can_be_withdrawn_and_otherwise_ends_billing()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var (subscription, _) = await SignAndBillAsync();
        var url = $"/api/subscriptions/{subscription.Summary.Id}";

        var canceling = await (await rep.PostJsonAsync($"{url}/cancel", new CancelSubscriptionRequest("Switching vendors"))).ReadJsonAsync<SubscriptionDetailDto>();
        Assert.Equal(SubscriptionStatus.Canceling, canceling.Summary.Status);
        Assert.True(canceling.Actions.CanReactivate);
        Assert.False(canceling.Actions.CanChange);

        var reactivated = await (await rep.PostAsync($"{url}/reactivate", null)).ReadJsonAsync<SubscriptionDetailDto>();
        Assert.Equal(SubscriptionStatus.Active, reactivated.Summary.Status);

        await (await rep.PostJsonAsync($"{url}/cancel", new CancelSubscriptionRequest("Budget"))).ReadJsonAsync<SubscriptionDetailDto>();
        await MoveNextBillingToTodayAsync(subscription.Summary.Id);
        var run = await (await finance.PostAsync("/api/admin/jobs/billing/run", null)).ReadJsonAsync<BillingRunSummary>();
        Assert.True(run.SubscriptionsCanceled >= 1);

        var canceled = await rep.GetJsonAsync<SubscriptionDetailDto>(url);
        Assert.Equal((SubscriptionStatus.Canceled, 0m), (canceled!.Summary.Status, canceled.Summary.Mrr));
        Assert.Single(canceled.Invoices); // no invoice for the period after cancellation
        Assert.Contains(canceled.Changes, c => c.Kind == SubscriptionChangeKind.Canceled);
    }

    [Fact]
    public async Task Portal_users_only_see_their_own_company()
    {
        var acme = await factory.CreateAuthenticatedClientAsync(AcmeBuyer);
        var globex = await factory.CreateAuthenticatedClientAsync("ap@globex.test");
        var staff = await factory.CreateAuthenticatedClientAsync(Finance);

        var summary = await acme.GetJsonAsync<PortalSummaryDto>("/api/portal/summary");
        Assert.Equal("Acme Corporation", summary!.CompanyName);
        Assert.NotEmpty(summary.Subscriptions);
        Assert.True(summary.OpenBalance >= 0);

        var acmeInvoices = (await acme.GetJsonAsync<List<InvoiceSummaryDto>>("/api/portal/invoices"))!;
        Assert.NotEmpty(acmeInvoices);
        Assert.All(acmeInvoices, i => Assert.Equal("Acme Corporation", i.CompanyName));

        var globexInvoice = (await globex.GetJsonAsync<List<InvoiceSummaryDto>>("/api/portal/invoices"))!.First();
        Assert.Equal(HttpStatusCode.NotFound, (await acme.GetAsync($"/api/portal/invoices/{globexInvoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await acme.GetAsync($"/api/portal/invoices/{globexInvoice.Id}/pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await acme.PostAsync($"/api/portal/invoices/{globexInvoice.Id}/pay", null)).StatusCode);

        // Customers can't use staff APIs and staff can't use the portal.
        Assert.Equal(HttpStatusCode.Forbidden, (await acme.GetAsync("/api/invoices")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await acme.GetAsync("/api/deals/board")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await staff.GetAsync("/api/portal/summary")).StatusCode);

        var own = await acme.GetAsync($"/api/portal/invoices/{acmeInvoices[0].Id}/pdf");
        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
    }

    [Fact]
    public async Task Magic_links_sign_customers_in_once_and_never_reveal_accounts()
    {
        var anonymous = factory.CreateClient();
        var before = factory.Emails.Sent.Count;

        Assert.Equal(HttpStatusCode.Accepted, (await anonymous.PostJsonAsync("/api/auth/magic-link", new RequestMagicLinkCommand("nobody@example.test"))).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await anonymous.PostJsonAsync("/api/auth/magic-link", new RequestMagicLinkCommand(Finance))).StatusCode);
        Assert.Equal(before, factory.Emails.Sent.Count); // unknown and staff emails get nothing

        Assert.Equal(HttpStatusCode.Accepted, (await anonymous.PostJsonAsync("/api/auth/magic-link", new RequestMagicLinkCommand("ops@initech.test"))).StatusCode);
        var email = factory.Emails.To("ops@initech.test").Last();
        var link = LinkPattern().Match(email.TextBody!);
        Assert.True(link.Success);
        Assert.StartsWith("http://app.test/portal/sign-in?", link.Value);
        var query = System.Web.HttpUtility.ParseQueryString(new Uri(link.Value).Query);

        var auth = await (await anonymous.PostJsonAsync("/api/auth/magic-link/verify", new RedeemMagicLinkCommand(query["email"]!, query["token"]!)))
            .ReadJsonAsync<AuthResponse>();
        Assert.Contains("Customer", auth.User.Roles);

        var portal = factory.CreateClient();
        portal.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.AccessToken);
        Assert.Equal("Initech", (await portal.GetJsonAsync<PortalSummaryDto>("/api/portal/summary"))!.CompanyName);

        var reused = await anonymous.PostJsonAsync("/api/auth/magic-link/verify", new RedeemMagicLinkCommand(query["email"]!, query["token"]!));
        Assert.Equal(HttpStatusCode.Unauthorized, reused.StatusCode);
    }

    [Fact]
    public async Task Test_checkout_accepts_only_stripe_test_cards_and_records_the_payment_once()
    {
        var acme = await factory.CreateAuthenticatedClientAsync(AcmeBuyer);
        var open = (await acme.GetJsonAsync<List<InvoiceSummaryDto>>("/api/portal/invoices"))!.First(i => i.AmountDue > 0);

        var start = await (await acme.PostAsync($"/api/portal/invoices/{open.Id}/pay", null)).ReadJsonAsync<PortalPayResponse>();
        Assert.Equal(PaymentProvider.Simulated, start.Provider); // no Stripe key in tests
        Assert.StartsWith("http://app.test/pay/", start.Url);
        var token = start.Url.Split('/').Last();
        var anonymous = factory.CreateClient();

        var page = await anonymous.GetJsonAsync<PublicPaymentDto>($"/api/public/pay/{token}");
        Assert.Equal((PaymentLinkStatus.Active, open.AmountDue, "Acme Corporation"), (page!.Status, page.Amount, page.CompanyName));

        var declined = await anonymous.PostJsonAsync($"/api/public/pay/{token}/simulate", new SimulatePaymentRequest("4000 0000 0000 0002", "Riley Chen"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, declined.StatusCode);
        Assert.Contains("card_declined", await declined.Content.ReadAsStringAsync());
        var realCard = await anonymous.PostJsonAsync($"/api/public/pay/{token}/simulate", new SimulatePaymentRequest("4111 1111 1111 1111", null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, realCard.StatusCode);

        var paid = await (await anonymous.PostJsonAsync($"/api/public/pay/{token}/simulate", new SimulatePaymentRequest("4242 4242 4242 4242", "Riley Chen")))
            .ReadJsonAsync<PublicPaymentDto>();
        Assert.Equal((PaymentLinkStatus.Completed, InvoiceStatus.Paid), (paid.Status, paid.InvoiceStatus));

        await (await anonymous.PostJsonAsync($"/api/public/pay/{token}/simulate", new SimulatePaymentRequest("4242424242424242", null))).ReadJsonAsync<PublicPaymentDto>();
        var invoice = await acme.GetJsonAsync<InvoiceDetailDto>($"/api/portal/invoices/{open.Id}");
        Assert.Single(invoice!.Payments, p => p.Provider == PaymentProvider.Simulated);
        Assert.Contains(factory.Emails.Sent, m => m.Subject.StartsWith($"Payment received for INV-{invoice.Summary.Number}"));

        Assert.Equal(HttpStatusCode.Gone, (await anonymous.GetAsync($"/api/public/pay/{new string('x', 32)}")).StatusCode);
    }

    [Fact]
    public async Task Stripe_webhooks_must_be_signed_and_are_idempotent()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var (_, invoice) = await SignAndBillAsync();
        var link = await (await finance.PostAsync($"/api/invoices/{invoice.Summary.Id}/payment-links", null)).ReadJsonAsync<PaymentLinkDto>();
        var token = link.Url.Split('/').Last();
        var cents = (long)(invoice.Summary.AmountDue * 100);
        var json = $$$"""
            {"id":"evt_test_{{{Guid.NewGuid():N}}}","object":"event","api_version":"2025-01-27.acacia","created":{{{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}}},
             "type":"checkout.session.completed","livemode":false,
             "data":{"object":{"id":"cs_test_{{{token}}}","object":"checkout.session","mode":"payment","payment_status":"paid","status":"complete",
               "amount_total":{{{cents}}},"currency":"usd","payment_intent":"pi_test_{{{Guid.NewGuid():N}}}","metadata":{"link_token":"{{{token}}}"} } } }
            """;
        var anonymous = factory.CreateClient();

        var forged = await PostWebhookAsync(anonymous, json, "whsec_wrong_secret");
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);
        Assert.Equal(InvoiceStatus.Open, (await finance.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{invoice.Summary.Id}"))!.Summary.Status);

        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, json, ApiFactory.StripeWebhookSecret)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PostWebhookAsync(anonymous, json, ApiFactory.StripeWebhookSecret)).StatusCode); // Stripe retries

        var paid = await finance.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{invoice.Summary.Id}");
        Assert.Equal((InvoiceStatus.Paid, 0m), (paid!.Summary.Status, paid.Summary.AmountDue));
        Assert.Single(paid.Payments);
        Assert.Equal(PaymentLinkStatus.Completed, Assert.Single(paid.PaymentLinks).Status);
    }

    // ---- helpers ------------------------------------------------------------------------------------------

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static Task<HttpResponseMessage> PostWebhookAsync(HttpClient client, string json, string secret)
    {
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{json}")));
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/webhooks/stripe") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={signature}");
        return client.SendAsync(request);
    }

    /// <summary>Sends and signs a fresh quote (12 Pro seats + onboarding), runs billing, returns the new subscription and its first invoice.</summary>
    private async Task<(SubscriptionDetailDto Subscription, InvoiceDetailDto Invoice)> SignAndBillAsync()
    {
        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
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
        var token = sent.PublicUrl!.Split('/').Last();
        await (await factory.CreateClient().PostJsonAsync($"/api/public/quotes/{token}/accept",
            new SignQuoteRequest("Pat Buyer", "pat@example.test", SignatureMethod.Typed, "Pat Buyer", null, true))).ReadJsonAsync<PublicQuoteDto>();

        var accepted = await rep.GetJsonAsync<QuoteDetailDto>($"/api/quotes/{quote.Summary.Id}");
        var contractId = accepted!.Acceptance!.ContractId;
        var list = await rep.GetJsonAsync<PagedResult<SubscriptionSummaryDto>>($"/api/subscriptions?companyId={deal.CompanyId}&pageSize=100");
        var summary = list!.Items.Single(s => s.ContractId == contractId);
        Assert.Equal(Today, summary.NextBillingDate);

        var run = await (await finance.PostAsync("/api/admin/jobs/billing/run", null)).ReadJsonAsync<BillingRunSummary>();
        Assert.True(run.InvoicesCreated >= 1);
        var subscription = await rep.GetJsonAsync<SubscriptionDetailDto>($"/api/subscriptions/{summary.Id}");
        var invoice = await finance.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{Assert.Single(subscription!.Invoices).Id}");
        return (subscription, invoice!);
    }

    /// <summary>Simulates the passage of one period by making the subscription due today.</summary>
    private async Task MoveNextBillingToTodayAsync(Guid subscriptionId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(DemoTenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var subscription = await db.Subscriptions.SingleAsync(s => s.Id == subscriptionId);
        subscription.NextBillingDate = Today;
        await db.SaveChangesAsync();
    }

    [GeneratedRegex(@"https?://\S+/portal/sign-in\?\S+")]
    private static partial Regex LinkPattern();
}
