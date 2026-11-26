namespace OpenRevenue.Domain.Common;

/// <summary>Base type for every persisted entity. Ids are time-ordered UUIDv7 for index locality.</summary>
public abstract class Entity
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
}
