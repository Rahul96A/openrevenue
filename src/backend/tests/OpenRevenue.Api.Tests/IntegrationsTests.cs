using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OpenRevenue.Api.Tests.Infrastructure;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Integrations;
using OpenRevenue.Infrastructure.Integrations;

namespace OpenRevenue.Api.Tests;

[Collection(ApiCollection.Name)]
public sealed class IntegrationsTests(ApiFactory factory)
{
    private const string Finance = "finance@northwind.test";
    private const string Rep = "sam.rivera@northwind.test";

    [Fact]
    public async Task Accounting_csv_journal_balances_and_unconnected_providers_explain_themselves()
    {
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var to = DateOnly.FromDateTime(DateTime.UtcNow);
        var from = to.AddMonths(-3);

        var response = await finance.GetAsync($"/api/integrations/accounting/csv/export?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var bytes = await response.Content.ReadAsByteArrayAsync();
        Assert.Equal(Encoding.UTF8.GetPreamble(), bytes[..3]);
        var lines = Encoding.UTF8.GetString(bytes[3..]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("Date,Type,Number,Customer,Account,Description,Amount,Currency,Reference", lines[0]);
        Assert.True(lines.Length > 20);

        // Double entry: each document's rows net to zero.
        var rows = lines.Skip(1).Select(ParseCsv).ToList();
        foreach (var document in rows.GroupBy(r => (r[1], r[2])))
        {
            Assert.InRange(document.Sum(r => decimal.Parse(r[6], CultureInfo.InvariantCulture)), -0.05m, 0.05m);
        }

        Assert.Contains(rows, r => r[4] == "Accounts receivable");
        Assert.Contains(rows, r => r[4] == "Subscription revenue");

        var quickbooks = await finance.GetAsync($"/api/integrations/accounting/quickbooks/export?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, quickbooks.StatusCode);
        Assert.Contains("integration_not_configured", await quickbooks.Content.ReadAsStringAsync());

        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Equal(HttpStatusCode.Forbidden, (await rep.GetAsync($"/api/integrations/accounting/csv/export?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}")).StatusCode);
        var status = await rep.GetJsonAsync<IntegrationsStatusDto>("/api/integrations");
        Assert.Equal(["csv", "quickbooks", "xero"], status!.Accounting.Select(a => a.Provider));
        Assert.True(status.McpEnabled);
    }

    [Fact]
    public async Task Webhooks_are_signed_queued_on_business_events_and_retried()
    {
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        var created = await (await admin.PostJsonAsync("/api/integrations/webhooks",
            new WebhookEndpointInput("https://hooks.example.test/openrevenue", "ERP", [WebhookEvents.PaymentReceived, WebhookEvents.InvoicePaid], true)))
            .ReadJsonAsync<WebhookEndpointCreated>();
        Assert.StartsWith("whsec_or_", created.Secret);
        Assert.DoesNotContain(created.Secret, await admin.GetStringAsync("/api/integrations/webhooks")); // never shown again

        // A test ping is delivered right away and verifiably signed.
        var ping = await (await admin.PostAsync($"/api/integrations/webhooks/{created.Endpoint.Id}/test", null)).ReadJsonAsync<WebhookDeliveryDto>();
        Assert.Equal((WebhookDeliveryStatus.Succeeded, 200), (ping.Status, ping.ResponseCode));
        var received = factory.Webhooks.Requests.Last(r => r.EventType == WebhookEvents.Ping);
        AssertSigned(received, created.Secret);

        // A business event is queued and delivered by the job.
        var finance = await factory.CreateAuthenticatedClientAsync(Finance);
        var open = (await finance.GetJsonAsync<PagedResult<InvoiceSummaryDto>>("/api/invoices?openOnly=true&pageSize=100"))!.Items.First(i => i.AmountDue > 50);
        await (await finance.PostJsonAsync($"/api/invoices/{open.Id}/payments", new RecordPaymentRequest(open.AmountDue, PaymentMethod.BankTransfer, null, "WH-TEST", null))).ReadJsonAsync<InvoiceDetailDto>();
        var run = await (await admin.PostAsync("/api/admin/jobs/webhooks/run", null)).ReadJsonAsync<WebhookRunSummary>();
        Assert.True(run.Succeeded >= 2);
        var payment = factory.Webhooks.Requests.Last(r => r.EventType == WebhookEvents.PaymentReceived);
        AssertSigned(payment, created.Secret);
        using var doc = JsonDocument.Parse(payment.Body);
        Assert.Equal(WebhookEvents.PaymentReceived, doc.RootElement.GetProperty("type").GetString());
        Assert.Equal($"INV-{open.Number}", doc.RootElement.GetProperty("data").GetProperty("invoiceNumber").GetString());
        Assert.Contains(factory.Webhooks.Requests, r => r.EventType == WebhookEvents.InvoicePaid && r.Body.Contains($"INV-{open.Number}"));

        // A failing endpoint keeps the event for a later retry.
        var failing = await (await admin.PostJsonAsync("/api/integrations/webhooks",
            new WebhookEndpointInput("https://fail.example.test/hook", null, [WebhookEvents.PaymentReceived], true))).ReadJsonAsync<WebhookEndpointCreated>();
        var other = (await finance.GetJsonAsync<PagedResult<InvoiceSummaryDto>>("/api/invoices?openOnly=true&pageSize=100"))!.Items.First(i => i.AmountDue > 50);
        await (await finance.PostJsonAsync($"/api/invoices/{other.Id}/payments", new RecordPaymentRequest(10m, PaymentMethod.Check, null, null, null))).ReadJsonAsync<InvoiceDetailDto>();
        await (await admin.PostAsync("/api/admin/jobs/webhooks/run", null)).ReadJsonAsync<WebhookRunSummary>();
        var deliveries = (await admin.GetJsonAsync<List<WebhookDeliveryDto>>($"/api/integrations/webhooks/deliveries?endpointId={failing.Endpoint.Id}"))!;
        var retry = Assert.Single(deliveries);
        Assert.Equal((WebhookDeliveryStatus.Pending, 1, 500), (retry.Status, retry.Attempts, retry.ResponseCode));
        Assert.True(retry.NextAttemptAt > DateTimeOffset.UtcNow);

        await admin.DeleteAsync($"/api/integrations/webhooks/{failing.Endpoint.Id}");
        await admin.DeleteAsync($"/api/integrations/webhooks/{created.Endpoint.Id}");
    }

    [Fact]
    public async Task Webhook_targets_must_be_https_and_public()
    {
        var admin = await factory.CreateAuthenticatedClientAsync(ApiFactory.AdminEmail);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJsonAsync("/api/integrations/webhooks",
            new WebhookEndpointInput("ftp://x.test", null, [WebhookEvents.InvoicePaid], true))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostJsonAsync("/api/integrations/webhooks",
            new WebhookEndpointInput("https://x.test/hook", null, ["something.else"], true))).StatusCode);

        foreach (var (url, error) in new[] { ("https://127.0.0.1/hook", "private"), ("https://169.254.169.254/latest", "private"), ("http://hooks.example.test/x", "https") })
        {
            var endpoint = await (await admin.PostJsonAsync("/api/integrations/webhooks", new WebhookEndpointInput(url, null, [WebhookEvents.InvoicePaid], true))).ReadJsonAsync<WebhookEndpointCreated>();
            var ping = await (await admin.PostAsync($"/api/integrations/webhooks/{endpoint.Endpoint.Id}/test", null)).ReadJsonAsync<WebhookDeliveryDto>();
            Assert.Equal(WebhookDeliveryStatus.Failed, ping.Status);
            Assert.Contains(error, ping.Error, StringComparison.OrdinalIgnoreCase);
            await admin.DeleteAsync($"/api/integrations/webhooks/{endpoint.Endpoint.Id}");
        }

        var rep = await factory.CreateAuthenticatedClientAsync(Rep);
        Assert.Equal(HttpStatusCode.Forbidden, (await rep.GetAsync("/api/integrations/webhooks")).StatusCode);
    }

    [Fact]
    public async Task Mcp_server_exposes_read_only_tools_to_staff()
    {
        var staff = await factory.CreateAuthenticatedClientAsync(Finance);
        var tools = await McpAsync(staff, "tools/list", new { });
        var names = tools.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()).ToList();
        Assert.Equal(["ar_summary", "get_invoice_status", "search_deals"], names.Order());

        var ar = await McpAsync(staff, "tools/call", new { name = "ar_summary", arguments = new { } });
        var text = ar.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains("openReceivables", text);

        var deals = await McpAsync(staff, "tools/call", new { name = "search_deals", arguments = new { query = "Acme" } });
        Assert.Contains("Acme", deals.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());

        var anonymous = factory.CreateClient();
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(request)).StatusCode);

        var customer = await factory.CreateAuthenticatedClientAsync("buyer@acme.test");
        var forbidden = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.Forbidden, (await customer.SendAsync(forbidden)).StatusCode);
    }

    private static async Task<JsonElement> McpAsync(HttpClient client, string method, object @params)
    {
        var body = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method, @params });
        var request = new HttpRequestMessage(HttpMethod.Post, "/mcp") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {text}");
        // Streamable HTTP answers with JSON or a single SSE message.
        var json = text.TrimStart().StartsWith('{') ? text : text.Split('\n').First(l => l.StartsWith("data:"))["data:".Length..].Trim();
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    private static void AssertSigned(CapturingWebhookHandler.Received received, string secret)
    {
        var parts = received.Signature.Split(',').Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        Assert.Equal(WebhookHttpSender.Sign(secret, parts["t"], received.Body), parts["v1"]);
        Assert.True(Guid.TryParse(received.DeliveryId, out _));
    }

    private static string[] ParseCsv(string line)
    {
        var fields = new List<string>();
        var current = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < line.Length && line[i + 1] == '"') { current.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else current.Append(c);
            }
            else if (c == '"') quoted = true;
            else if (c == ',') { fields.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }

        fields.Add(current.ToString());
        return [.. fields];
    }
}
