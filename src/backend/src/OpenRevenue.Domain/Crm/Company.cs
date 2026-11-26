using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Crm;

public sealed class Company : TenantEntity
{
    public required string Name { get; set; }
    public string? Domain { get; set; }
    public string? Industry { get; set; }
    public int? EmployeeCount { get; set; }
    public decimal? AnnualRevenue { get; set; }
    public string? Phone { get; set; }
    public string? Website { get; set; }
    public string? City { get; set; }
    public string? Region { get; set; }

    /// <summary>ISO 3166-1 alpha-2 country code; drives tax rules from Phase 5 on.</summary>
    public string? Country { get; set; }

    public string? Description { get; set; }

    /// <summary>Owning user (sales rep). Users live in the identity store, so this is a plain id.</summary>
    public Guid? OwnerId { get; set; }

    public List<Contact> Contacts { get; set; } = [];
    public List<Deal> Deals { get; set; } = [];
}
