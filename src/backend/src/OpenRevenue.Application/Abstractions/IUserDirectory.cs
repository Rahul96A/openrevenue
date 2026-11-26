namespace OpenRevenue.Application.Abstractions;

public sealed record UserSummary(Guid Id, string DisplayName, string Email, IReadOnlyList<string> Roles);

/// <summary>Read-only lookup of users in the current tenant (owners, assignees, actors).</summary>
public interface IUserDirectory
{
    Task<IReadOnlyList<UserSummary>> ListStaffAsync(CancellationToken cancellationToken);

    Task<IReadOnlyDictionary<Guid, UserSummary>> GetManyAsync(IEnumerable<Guid?> userIds, CancellationToken cancellationToken);

    /// <summary>True when the id belongs to a staff user of the current tenant (guards owner/assignee assignment).</summary>
    Task<bool> IsStaffAsync(Guid userId, CancellationToken cancellationToken);
}
