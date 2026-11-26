namespace OpenRevenue.Application.Abstractions;

/// <summary>
/// Resolves the tenant used by EF Core global query filters. Defaults to the authenticated user's tenant;
/// background jobs and the seeder call <see cref="UseTenant"/> to act on behalf of a specific tenant.
/// </summary>
public interface ITenantContext
{
    Guid? TenantId { get; }

    /// <summary>Overrides the tenant until the returned scope is disposed.</summary>
    IDisposable UseTenant(Guid tenantId);
}
