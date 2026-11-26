namespace OpenRevenue.Application.Abstractions;

/// <summary>The authenticated principal for the current request (or a system identity in background jobs).</summary>
public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    Guid? UserId { get; }
    string? Email { get; }
    string? DisplayName { get; }
    Guid? TenantId { get; }
    IReadOnlyCollection<string> Roles { get; }
    bool IsInRole(string role);

    /// <summary>Value written to CreatedBy/UpdatedBy audit columns.</summary>
    string AuditName => Email ?? "system";
}
