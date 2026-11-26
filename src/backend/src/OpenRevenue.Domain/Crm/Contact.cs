using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Crm;

public sealed class Contact : TenantEntity
{
    public required string FirstName { get; set; }
    public required string LastName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? JobTitle { get; set; }

    public Guid? CompanyId { get; set; }
    public Company? Company { get; set; }

    public Guid? OwnerId { get; set; }

    public string FullName => $"{FirstName} {LastName}".Trim();
}
