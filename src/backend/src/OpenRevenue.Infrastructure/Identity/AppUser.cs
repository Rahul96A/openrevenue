using Microsoft.AspNetCore.Identity;

namespace OpenRevenue.Infrastructure.Identity;

/// <summary>Identity user. Every user belongs to exactly one tenant; customer portal users also link to a company (Phase 5).</summary>
public sealed class AppUser : IdentityUser<Guid>
{
    public AppUser()
    {
        Id = Guid.CreateVersion7();
        SecurityStamp = Guid.NewGuid().ToString();
    }

    public Guid TenantId { get; set; }
    public required string DisplayName { get; set; }

    /// <summary>Company a customer-portal user belongs to (null for staff).</summary>
    public Guid? CompanyId { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }
}

public sealed class AppRole : IdentityRole<Guid>
{
    public AppRole()
    {
        Id = Guid.CreateVersion7();
    }

    public AppRole(string roleName) : this()
    {
        Name = roleName;
    }
}
