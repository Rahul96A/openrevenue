using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Hangfire;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Application.Features.Reporting;
using OpenRevenue.Domain.Integrations;
using OpenRevenue.Infrastructure.Jobs;

namespace OpenRevenue.Infrastructure.Integrations;

public sealed class IntegrationOptions
{
    public const string SectionName = "Integrations";

    /// <summary>Expose the read-only MCP server at /mcp (staff bearer token required).</summary>
    public bool McpEnabled { get; set; } = true;

    /// <summary>Allow http:// webhook URLs (local testing only; production endpoints must use https).</summary>
    public bool WebhooksAllowHttp { get; set; }

    /// <summary>Allow webhooks to loopback/private/link-local addresses (local testing only; blocks SSRF otherwise).</summary>
    public bool WebhooksAllowPrivateNetworks { get; set; }

    public int WebhookTimeoutSeconds { get; set; } = 10;
}

internal sealed class IntegrationSettings(IOptions<IntegrationOptions> options) : IIntegrationSettings
{
    public bool McpEnabled => options.Value.McpEnabled;
}

/// <summary>Journal as CSV (UTF-8 with BOM, formula-safe): importable by QuickBooks, Xero and most ledgers.</summary>
internal sealed class CsvAccountingSync : IAccountingSync
{
    public string Provider => "csv";
    public string DisplayName => "CSV journal";
    public bool IsConfigured => true;

    public Task<AccountingExport> ExportAsync(IReadOnlyList<JournalEntry> entries, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var sb = new StringBuilder("Date,Type,Number,Customer,Account,Description,Amount,Currency,Reference\r\n");
        foreach (var e in entries)
        {
            sb.Append(e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)).Append(',')
                .Append(ReportCsv.Escape(e.Type)).Append(',')
                .Append(ReportCsv.Escape(e.Number)).Append(',')
                .Append(ReportCsv.Escape(e.Customer)).Append(',')
                .Append(ReportCsv.Escape(e.Account)).Append(',')
                .Append(ReportCsv.Escape(e.Description)).Append(',')
                .Append(e.Amount.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                .Append(e.Currency).Append(',')
                .Append(ReportCsv.Escape(e.Reference ?? "")).Append("\r\n");
        }

        byte[] content = [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
        return Task.FromResult(new AccountingExport($"openrevenue-journal-{from:yyyyMMdd}-{to:yyyyMMdd}.csv", "text/csv; charset=utf-8", content, entries.Count));
    }
}

/// <summary>Stub with the real interface: a QuickBooks Online connector (OAuth 2.0 + Accounting API) plugs in here.</summary>
internal sealed class QuickBooksAccountingSync : IAccountingSync
{
    public string Provider => "quickbooks";
    public string DisplayName => "QuickBooks Online";
    public bool IsConfigured => false;

    public Task<AccountingExport> ExportAsync(IReadOnlyList<JournalEntry> entries, DateOnly from, DateOnly to, CancellationToken ct) =>
        throw new BusinessRuleException("integration_not_configured", "QuickBooks Online isn't connected yet.");
}

/// <summary>Stub with the real interface: a Xero connector (OAuth 2.0 + Accounting API) plugs in here.</summary>
internal sealed class XeroAccountingSync : IAccountingSync
{
    public string Provider => "xero";
    public string DisplayName => "Xero";
    public bool IsConfigured => false;

    public Task<AccountingExport> ExportAsync(IReadOnlyList<JournalEntry> entries, DateOnly from, DateOnly to, CancellationToken ct) =>
        throw new BusinessRuleException("integration_not_configured", "Xero isn't connected yet.");
}

internal sealed class DataProtectionSecretProtector(IDataProtectionProvider provider) : ISecretProtector
{
    private readonly IDataProtector _protector = provider.CreateProtector("OpenRevenue.Webhooks.Secrets.v1");

    public string Protect(string plaintext) => _protector.Protect(plaintext);

    public string Unprotect(string protectedText) => _protector.Unprotect(protectedText);
}

/// <summary>Enqueues the delivery job right away when Hangfire runs; otherwise the minutely job or an admin run delivers.</summary>
internal sealed class HangfireWebhookDispatchTrigger(IServiceProvider services, IOptions<JobsOptions> jobs, ILogger<HangfireWebhookDispatchTrigger> logger) : IWebhookDispatchTrigger
{
    public void Trigger()
    {
        if (!jobs.Value.Enabled || BuildTimeTooling.IsActive) return;
        try
        {
            services.GetRequiredService<IBackgroundJobClient>().Enqueue<WebhookDeliveryJob>(j => j.RunAsync(CancellationToken.None));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not enqueue webhook delivery; the minutely job will pick it up");
        }
    }
}

/// <summary>
/// Signs and posts webhook payloads. Signature header: <c>OpenRevenue-Signature: t={unix},v1={hex HMAC-SHA256 of "{t}.{body}"}</c>.
/// Blocks SSRF: https only and no loopback/private/link-local targets unless explicitly allowed for local testing.
/// </summary>
public sealed class WebhookHttpSender(IHttpClientFactory http, IOptions<IntegrationOptions> options, TimeProvider clock) : IWebhookSender
{
    public const string ClientName = "webhooks";

    public async Task<WebhookSendResult> SendAsync(string url, string secret, string eventType, Guid deliveryId, string payloadJson, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return new(false, null, "Invalid URL.");
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && options.Value.WebhooksAllowHttp))
        {
            return new(false, null, "Only https:// endpoints are allowed.");
        }

        if (!options.Value.WebhooksAllowPrivateNetworks && await ResolvesToPrivateAddressAsync(uri, ct))
        {
            return new(false, null, "Blocked: the endpoint resolves to a private or local network address.");
        }

        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new StringContent(payloadJson, Encoding.UTF8, "application/json") };
        request.Headers.Add("OpenRevenue-Event", eventType);
        request.Headers.Add("OpenRevenue-Delivery", deliveryId.ToString());
        request.Headers.Add("OpenRevenue-Signature", $"t={timestamp},v1={Sign(secret, timestamp, payloadJson)}");

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(options.Value.WebhookTimeoutSeconds));
            using var response = await http.CreateClient(ClientName).SendAsync(request, cts.Token);
            var code = (int)response.StatusCode;
            return response.IsSuccessStatusCode ? new(true, code, null) : new(false, code, $"Endpoint returned {code}.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return new(false, null, ex is TaskCanceledException ? "Timed out." : ex.Message);
        }
    }

    public static string Sign(string secret, string timestamp, string payload) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{payload}")));

    private static async Task<bool> ResolvesToPrivateAddressAsync(Uri uri, CancellationToken ct)
    {
        IPAddress[] addresses;
        try
        {
            addresses = IPAddress.TryParse(uri.Host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(uri.Host, ct);
        }
        catch (SocketException)
        {
            return false; // unresolvable: the request itself will fail
        }

        return addresses.Any(IsPrivate);
    }

    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6UniqueLocal) return true;
        if (address.AddressFamily != AddressFamily.InterNetwork) return address.Equals(IPAddress.IPv6Any);
        var b = address.GetAddressBytes();
        return b[0] == 10 || b[0] == 127 || b[0] == 0
               || (b[0] == 172 && b[1] >= 16 && b[1] <= 31)
               || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254) // link-local incl. cloud metadata 169.254.169.254
               || (b[0] == 100 && b[1] >= 64 && b[1] <= 127); // carrier-grade NAT
    }
}

public static class IntegrationSetup
{
    public static IServiceCollection AddIntegrations(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<IntegrationOptions>().Bind(configuration.GetSection(IntegrationOptions.SectionName));
        services.AddSingleton<IIntegrationSettings, IntegrationSettings>();
        services.AddSingleton<IAccountingSync, CsvAccountingSync>();
        services.AddSingleton<IAccountingSync, QuickBooksAccountingSync>();
        services.AddSingleton<IAccountingSync, XeroAccountingSync>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<IWebhookDispatchTrigger, HangfireWebhookDispatchTrigger>();
        services.AddScoped<IWebhookSender, WebhookHttpSender>();
        services.AddHttpClient(WebhookHttpSender.ClientName, c => c.DefaultRequestHeaders.UserAgent.ParseAdd("OpenRevenue-Webhooks/1.0"))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false }); // no redirects around the SSRF check
        return services;
    }
}

internal sealed class WebhookEndpointConfiguration : IEntityTypeConfiguration<WebhookEndpoint>
{
    public void Configure(EntityTypeBuilder<WebhookEndpoint> builder)
    {
        builder.Property(e => e.Url).HasMaxLength(500);
        builder.Property(e => e.Description).HasMaxLength(200);
        builder.Property(e => e.Events).HasMaxLength(500);
    }
}

internal sealed class WebhookDeliveryConfiguration : IEntityTypeConfiguration<WebhookDelivery>
{
    public void Configure(EntityTypeBuilder<WebhookDelivery> builder)
    {
        builder.Property(d => d.EventType).HasMaxLength(60);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.PayloadJson).HasColumnType("jsonb");
        builder.Property(d => d.Error).HasMaxLength(500);
        builder.HasIndex(d => new { d.TenantId, d.Status, d.NextAttemptAt });
        builder.HasIndex(d => new { d.EndpointId, d.CreatedAt });
        builder.HasOne<WebhookEndpoint>().WithMany().HasForeignKey(d => d.EndpointId).OnDelete(DeleteBehavior.Cascade);
    }
}
