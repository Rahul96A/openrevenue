namespace OpenRevenue.Domain.Common;

public interface IAuditable
{
    DateTimeOffset CreatedAt { get; set; }
    string? CreatedBy { get; set; }
    DateTimeOffset? UpdatedAt { get; set; }
    string? UpdatedBy { get; set; }
}

public interface ISoftDelete
{
    bool IsDeleted { get; set; }
    DateTimeOffset? DeletedAt { get; set; }
    string? DeletedBy { get; set; }
}

/// <summary>Marks an entity as owned by a single tenant. A global query filter scopes every query to the current tenant.</summary>
public interface ITenantEntity
{
    Guid TenantId { get; set; }
}
