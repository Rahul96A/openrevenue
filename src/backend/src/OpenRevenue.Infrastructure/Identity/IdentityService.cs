using Microsoft.AspNetCore.Identity;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Infrastructure.Identity;

internal sealed class IdentityService(UserManager<AppUser> users, TimeProvider clock) : IIdentityService
{
    public const string MagicLinkProvider = "MagicLink";
    private const string MagicLinkPurpose = "portal-sign-in";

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

    public async Task<(UserIdentity User, string Token)?> CreateMagicLinkTokenAsync(string email, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        if (user is not { IsActive: true, CompanyId: not null } || !await users.IsInRoleAsync(user, Roles.Customer))
        {
            return null; // portal sign-in links are for customer users only
        }

        var token = await users.GenerateUserTokenAsync(user, MagicLinkProvider, MagicLinkPurpose);
        return (await ToIdentityAsync(user), token);
    }

    public async Task<UserIdentity?> RedeemMagicLinkTokenAsync(string email, string token, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email);
        if (user is not { IsActive: true } || !await users.VerifyUserTokenAsync(user, MagicLinkProvider, MagicLinkPurpose, token))
        {
            return null;
        }

        // Tokens are bound to the security stamp: rotating it makes this link single-use.
        await users.UpdateSecurityStampAsync(user);
        user.LastLoginAt = clock.GetUtcNow();
        await users.UpdateAsync(user);
        return await ToIdentityAsync(user);
    }

    private async Task<UserIdentity> ToIdentityAsync(AppUser user)
    {
        var roles = await users.GetRolesAsync(user);
        return new UserIdentity(user.Id, user.Email!, user.DisplayName, user.TenantId, roles.Order().ToList(), user.CompanyId);
    }
}
