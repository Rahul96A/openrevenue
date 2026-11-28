using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Integrations;

/// <summary>Event types sent to webhook endpoints.</summary>
public static class WebhookEvents
{
    public const string QuoteSent = "quote.sent";
    public const string QuoteAccepted = "quote.accepted";
    public const string InvoiceIssued = "invoice.issued";
    public const string PaymentReceived = "payment.received";
    public const string InvoicePaid = "invoice.paid";
    public const string Ping = "ping";

    public static readonly IReadOnlyList<string> All = [QuoteSent, QuoteAccepted, InvoiceIssued, PaymentReceived, InvoicePaid];
}

/// <summary>An HTTPS endpoint that receives signed event notifications.</summary>
public sealed class WebhookEndpoint : TenantEntity
{
    public required string Url { get; set; }
    public string? Description { get; set; }

    /// <summary>HMAC signing secret, encrypted with ASP.NET Core Data Protection (never stored in plain text).</summary>
    public required string ProtectedSecret { get; set; }

    /// <summary>Comma-separated event types, e.g. "invoice.paid,quote.accepted".</summary>
    public required string Events { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastDeliveryAt { get; set; }
    public int? LastStatusCode { get; set; }

    public bool Subscribes(string eventType) =>
        eventType == WebhookEvents.Ping || Events.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Contains(eventType);
}

public enum WebhookDeliveryStatus
{
    Pending = 0,
    Succeeded = 1,
    Failed = 2,
}

/// <summary>One event for one endpoint, retried with backoff until it succeeds or runs out of attempts.</summary>
public sealed class WebhookDelivery : TenantOwnedEntity
{
    public const int MaxAttempts = 5;

    public Guid EndpointId { get; set; }
    public Guid EventId { get; set; }
    public required string EventType { get; set; }
    public required string PayloadJson { get; set; }
    public WebhookDeliveryStatus Status { get; set; }
    public int Attempts { get; set; }
    public int? ResponseCode { get; set; }
    public string? Error { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? DeliveredAt { get; set; }

    /// <summary>1 min, 5 min, 30 min, 2 h after attempts 1–4.</summary>
    public static TimeSpan Backoff(int attempts) => attempts switch
    {
        1 => TimeSpan.FromMinutes(1),
        2 => TimeSpan.FromMinutes(5),
        3 => TimeSpan.FromMinutes(30),
        _ => TimeSpan.FromHours(2),
    };
}
