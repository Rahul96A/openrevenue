using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Identity;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Identity;

/// <summary>
/// Scoped user lookup for the current tenant. Tenants have few users, so the whole roster is loaded
/// once per request and served from memory for owner/assignee name resolution.
/// </summary>
internal sealed class UserDirectory(AppDbContext db, ITenantContext tenantContext) : IUserDirectory
{
    private Dictionary<Guid, UserSummary>? _roster;

    public async Task<IReadOnlyList<UserSummary>> ListStaffAsync(CancellationToken cancellationToken) =>
        (await GetRosterAsync(cancellationToken)).Values
            .Where(IsStaff)
            .OrderBy(u => u.DisplayName)
            .ToList();

    public async Task<IReadOnlyDictionary<Guid, UserSummary>> GetManyAsync(IEnumerable<Guid?> userIds, CancellationToken cancellationToken)
    {
        var roster = await GetRosterAsync(cancellationToken);
        return userIds.OfType<Guid>().Distinct()
            .Where(roster.ContainsKey)
            .ToDictionary(id => id, id => roster[id]);
    }

    public async Task<bool> IsStaffAsync(Guid userId, CancellationToken cancellationToken) =>
        (await GetRosterAsync(cancellationToken)).TryGetValue(userId, out var user) && IsStaff(user);

    private static bool IsStaff(UserSummary user) => user.Roles.Any(r => Roles.Staff.Contains(r));

    private async Task<Dictionary<Guid, UserSummary>> GetRosterAsync(CancellationToken cancellationToken)
    {
        if (_roster is not null)
        {
            return _roster;
        }

        var tenantId = tenantContext.TenantId;
        if (tenantId is null)
        {
            return _roster = [];
        }

        var rows = await (
                from user in db.Users.AsNoTracking()
                where user.TenantId == tenantId && user.IsActive
                join userRole in db.UserRoles on user.Id equals userRole.UserId into userRoles
                from userRole in userRoles.DefaultIfEmpty()
                join role in db.Roles on userRole.RoleId equals role.Id into roles
                from role in roles.DefaultIfEmpty()
                select new { user.Id, user.DisplayName, user.Email, RoleName = role == null ? null : role.Name })
            .ToListAsync(cancellationToken);

        return _roster = rows
            .GroupBy(r => r.Id)
            .ToDictionary(
                g => g.Key,
                g => new UserSummary(
                    g.Key,
                    g.First().DisplayName,
                    g.First().Email ?? string.Empty,
                    g.Select(r => r.RoleName).OfType<string>().Order().ToList()));
    }
}
