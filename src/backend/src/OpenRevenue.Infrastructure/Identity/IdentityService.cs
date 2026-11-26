using Microsoft.AspNetCore.Identity;
using OpenRevenue.Application.Abstractions;

namespace OpenRevenue.Infrastructure.Identity;

internal sealed class IdentityService(UserManager<AppUser> users, TimeProvider clock) : IIdentityService
{
    public async Task<UserIdentity?> ValidateCredentialsAsync(string email, string password, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        if (user is null || !user.IsActive || await users.IsLockedOutAsync(user))
        {
            return null;
        }

        if (!await users.CheckPasswordAsync(user, password))
        {
            await users.AccessFailedAsync(user);
            return null;
        }

        await users.ResetAccessFailedCountAsync(user);
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);

        return await ToIdentityAsync(user);
    }

    public async Task<UserIdentity?> FindByIdAsync(Guid userId, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByIdAsync(userId.ToString());
        return user is { IsActive: true } ? await ToIdentityAsync(user) : null;
    }

    private async Task<UserIdentity> ToIdentityAsync(AppUser user)
    {
        var roles = await users.GetRolesAsync(user);
        return new UserIdentity(user.Id, user.Email!, user.DisplayName, user.TenantId, roles.Order().ToList());
    }
}
