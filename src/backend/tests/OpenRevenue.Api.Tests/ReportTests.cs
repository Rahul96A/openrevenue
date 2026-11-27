using System.Net;
using System.Text;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Reporting;
using OpenRevenue.Domain.Billing;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class ReportTests(ApiFactory factory)
{
    private const string Finance = "finance@northwind.test";
    private const string Rep = "sam.rivera@northwind.test";

    private static void Close(decimal expected, decimal actual, decimal tolerance) =>
        Assert.True(Math.Abs(expected - actual) <= tolerance, $"Expected {expected} ± {tolerance}, got {actual}");

    [Fact]
    public async Task Dashboard_totals_agree_with_their_breakdowns()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Finance);
        var d = (await client.GetJsonAsync<RevenueDashboardDto>("/api/reports/dashboard"))!;
        var s = d.Summary;

        Assert.Equal(12, d.Trend.Count); // default: last 12 calendar months
        Assert.Equal("USD", s.Currency);
        Assert.True(s.Billed > 0 && s.Collected > 0 && s.Quoted > 0);
        Close(s.Billed, d.Trend.Sum(p => p.Billed), 0.05m);
        Close(s.Collected, d.Trend.Sum(p => p.Collected), 0.05m);
        Assert.Equal(s.Quoted, d.Trend.Sum(p => p.Quoted));
        Assert.Equal(s.Mrr, d.Trend[^1].Mrr);
        Assert.Equal(s.Mrr * 12, s.Arr);
        Assert.True(s.ActiveSubscriptions >= 14);
        Assert.True(s.SubscriptionsChurned >= 4); // seeded churn falls within the last 12 months
        Assert.True(s.ChurnedMrr > 0 && s.ChurnRatePercent > 0);

        Assert.Equal(4, d.Aging.Count);
        Assert.Equal(s.OpenReceivables, d.Aging.Sum(b => b.Amount));
        Assert.True(s.OverdueReceivables <= s.OpenReceivables);
        Assert.True(s.DsoDays > 0);

        Assert.Equal(s.OpenPipeline, d.Pipeline.Sum(p => p.Amount));
        Close(s.WeightedPipeline, d.Pipeline.Sum(p => p.Weighted), 0.05m);
        Assert.Equal(s.DealsWon, d.WinRates.Sum(r => r.Won));
        Assert.Equal(s.DealsLost, d.WinRates.Sum(r => r.Lost));

        Assert.InRange(d.TopCustomers.Count, 1, 10);
        Assert.Equal(d.TopCustomers.OrderByDescending(c => c.Billed).Select(c => c.CompanyId), d.TopCustomers.Select(c => c.CompanyId));
        Close(s.Billed, d.Products.Sum(p => p.Billed), 0.10m);
        Close(s.Mrr, d.Products.Sum(p => p.Mrr), 0.10m);
        Assert.NotEmpty(d.Reps);
        Assert.NotEmpty(d.ProductOptions);
    }

    [Fact]
    public async Task Mrr_matches_the_live_subscriptions()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Finance);
        var summary = (await client.GetJsonAsync<RevenueDashboardDto>("/api/reports/dashboard"))!.Summary;
        var subscriptions = (await client.GetJsonAsync<PagedResult<SubscriptionSummaryDto>>("/api/subscriptions?pageSize=100"))!.Items
            .Where(x => x.Status != SubscriptionStatus.Canceled && x.StartDate <= DateOnly.FromDateTime(DateTime.UtcNow))
            .ToList();

        Close(subscriptions.Sum(x => x.Mrr), summary.Mrr, 0.01m * subscriptions.Count);
    }

    [Fact]
    public async Task Rep_and_product_filters_narrow_the_figures()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Finance);
        var all = (await client.GetJsonAsync<RevenueDashboardDto>("/api/reports/dashboard"))!;
        var sam = all.Reps.Single(r => r.Name == "Sam Rivera");

        var bySam = (await client.GetJsonAsync<RevenueDashboardDto>($"/api/reports/dashboard?ownerId={sam.Id}"))!;
        Assert.True(bySam.Summary.OpenPipeline < all.Summary.OpenPipeline);
        Assert.True(bySam.Summary.Billed < all.Summary.Billed);
        Assert.All(bySam.WinRates, r => Assert.Equal(sam.Id, r.OwnerId));

        var product = all.Products.First(p => p.ProductId is not null && p.Billed > 0);
        var byProduct = (await client.GetJsonAsync<RevenueDashboardDto>($"/api/reports/dashboard?productId={product.ProductId}"))!;
        Close(product.Billed, byProduct.Summary.Billed, 0.05m);
        Close(product.Mrr, byProduct.Summary.Mrr, 0.05m);
        Assert.Equal(product.ProductId, Assert.Single(byProduct.Products).ProductId);
        Assert.Equal(all.Summary.OpenPipeline, byProduct.Summary.OpenPipeline); // pipeline isn't product-specific
    }

    [Fact]
    public async Task Recording_a_payment_shows_up_as_collected_revenue_excluding_tax()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Finance);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var url = $"/api/reports/dashboard?from={today:yyyy-MM-dd}&to={today:yyyy-MM-dd}";
        var before = (await client.GetJsonAsync<RevenueDashboardDto>(url))!.Summary.Collected;

        var open = (await client.GetJsonAsync<PagedResult<InvoiceSummaryDto>>("/api/invoices?openOnly=true&pageSize=100"))!.Items.First(i => i.AmountDue > 100);
        var invoice = (await client.GetJsonAsync<InvoiceDetailDto>($"/api/invoices/{open.Id}"))!;
        await (await client.PostJsonAsync($"/api/invoices/{open.Id}/payments", new RecordPaymentRequest(100m, PaymentMethod.BankTransfer, today, "REP-TEST", null)))
            .ReadJsonAsync<InvoiceDetailDto>();

        var after = (await client.GetJsonAsync<RevenueDashboardDto>(url))!.Summary.Collected;
        var expected = 100m * (invoice.Summary.Total - invoice.TaxTotal) / invoice.Summary.Total;
        Close(expected, after - before, 0.02m);
    }

    [Fact]
    public async Task Csv_export_and_report_tables_share_columns()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Finance);

        var response = await client.GetAsync("/api/reports/Trend/csv?from=2026-01-01&to=2026-06-30");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("openrevenue-trend-20260101-20260630.csv", response.Content.Headers.ContentDisposition?.FileName?.Trim('"'));
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
        Assert.Equal("Month,Quoted (USD),Billed (USD),Collected (USD),MRR (USD),New MRR (USD),Churned MRR (USD)", lines[0]);
        Assert.Equal(7, lines.Length); // header + Jan..Jun
        Assert.StartsWith("2026-01,", lines[1]);

        var table = (await client.GetJsonAsync<ReportTable>("/api/reports/Products"))!;
        Assert.Equal(ReportKind.Products, table.Kind);
        Assert.Equal(["product", "billed", "collected", "mrr"], table.Columns.Select(c => c.Key));
        Assert.NotEmpty(table.Rows);

        foreach (var kind in Enum.GetValues<ReportKind>())
        {
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/reports/{kind}/csv")).StatusCode);
        }
    }

    [Fact]
    public async Task Reports_validate_ranges_and_are_staff_only()
    {
        var client = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/reports/dashboard?from=2026-06-01&to=2026-05-01")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/reports/dashboard?from=2020-01-01&to=2026-01-01")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/reports/dashboard")).StatusCode);

        var customer = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.GetAsync("/api/reports/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("/api/reports/Summary/csv")).StatusCode);
    }
}
