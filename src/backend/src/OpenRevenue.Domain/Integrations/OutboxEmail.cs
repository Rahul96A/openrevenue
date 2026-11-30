using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Integrations;

/// <summary>
/// An email captured instead of sent (Email:Delivery=Outbox, used by the hosted demo). Admins read it in the app's
/// Outbox page, so the demo never emails real people and needs no mail service.
/// </summary>
public sealed class OutboxEmail : TenantEntity
{
    public required string ToEmail { get; set; }
    public string? ToName { get; set; }
    public required string Subject { get; set; }
    public required string HtmlBody { get; set; }
    public required string TextBody { get; set; }
}
