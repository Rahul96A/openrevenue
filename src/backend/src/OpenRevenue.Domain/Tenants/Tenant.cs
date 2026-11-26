using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Tenants;

/// <summary>An isolated organisation. All tenant-owned data is filtered by <see cref="ITenantEntity.TenantId"/>.</summary>
public sealed class Tenant : AuditableEntity
{
    public required string Name { get; set; }
    public required string Slug { get; set; }
    public string DefaultCurrency { get; set; } = Currencies.Usd;
    public string TimeZone { get; set; } = "UTC";

    /// <summary>Hex brand color used on quotes, invoices and the portal (e.g. "#0F766E").</summary>
    public string BrandPrimaryColor { get; set; } = "#0F766E";
    public string? LogoUrl { get; set; }
}
