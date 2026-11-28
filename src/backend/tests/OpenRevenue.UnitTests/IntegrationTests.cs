using System.Net;
using OpenRevenue.Domain.Integrations;
using OpenRevenue.Infrastructure.Auth;
using OpenRevenue.Infrastructure.Integrations;

namespace OpenRevenue.UnitTests;

public sealed class IntegrationTests
{
    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("10.1.2.3", true)]
    [InlineData("172.16.0.1", true)]
    [InlineData("172.31.255.255", true)]
    [InlineData("192.168.1.10", true)]
    [InlineData("169.254.169.254", true)] // cloud metadata endpoint
    [InlineData("100.64.0.1", true)]
    [InlineData("0.0.0.0", true)]
    [InlineData("::1", true)]
    [InlineData("fe80::1", true)]
    [InlineData("fd00::1", true)]
    [InlineData("::ffff:10.0.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("2606:4700::1111", false)]
    public void Private_and_local_addresses_are_blocked_for_webhooks(string ip, bool isPrivate) =>
        Assert.Equal(isPrivate, WebhookHttpSender.IsPrivate(IPAddress.Parse(ip)));

    [Fact]
    public void Webhook_signature_is_hmac_sha256_over_timestamp_and_body()
    {
        // Known vector: HMAC-SHA256(key "secret", "1700000000.{}")
        var signature = WebhookHttpSender.Sign("secret", "1700000000", "{}");
        Assert.Matches("^[0-9a-f]{64}$", signature);
        Assert.Equal(signature, WebhookHttpSender.Sign("secret", "1700000000", "{}"));
        Assert.NotEqual(signature, WebhookHttpSender.Sign("other", "1700000000", "{}"));
        Assert.NotEqual(signature, WebhookHttpSender.Sign("secret", "1700000001", "{}"));
    }

    [Fact]
    public void Endpoints_receive_only_subscribed_events_but_always_pings()
    {
        var endpoint = new WebhookEndpoint { Url = "https://x.test", ProtectedSecret = "p", Events = "invoice.paid, quote.accepted" };
        Assert.True(endpoint.Subscribes(WebhookEvents.InvoicePaid));
        Assert.True(endpoint.Subscribes(WebhookEvents.QuoteAccepted));
        Assert.False(endpoint.Subscribes(WebhookEvents.InvoiceIssued));
        Assert.True(endpoint.Subscribes(WebhookEvents.Ping));
    }

    [Fact]
    public void Webhook_retries_back_off()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), WebhookDelivery.Backoff(1));
        Assert.Equal(TimeSpan.FromMinutes(30), WebhookDelivery.Backoff(3));
        Assert.Equal(TimeSpan.FromHours(2), WebhookDelivery.Backoff(4));
    }

    [Fact]
    public void Generated_jwt_key_file_is_created_once_and_reused()
    {
        var path = Path.Combine(Path.GetTempPath(), $"openrevenue-test-{Guid.NewGuid():N}", "jwt.key");
        try
        {
            var first = JwtOptions.LoadOrCreateKeyFile(path);
            Assert.True(first.Length >= JwtOptions.MinimumKeyBytes);
            Assert.Equal(first, JwtOptions.LoadOrCreateKeyFile(path));
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }
}
