namespace OpenRevenue.Domain.Common;

/// <summary>Audited, soft-deletable entity. Audit fields are populated by the persistence layer, never by callers.</summary>
public abstract class AuditableEntity : Entity, IAuditable, ISoftDelete
{
    public DateTimeOffset CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }

    public bool IsDeleted { get; set; }
    public DateTimeOffset? DeletedAt { get; set; }
    public string? DeletedBy { get; set; }
}

/// <summary>Audited, soft-deletable entity that belongs to a tenant.</summary>
public abstract class TenantEntity : AuditableEntity, ITenantEntity
{
    public Guid TenantId { get; set; }
}
