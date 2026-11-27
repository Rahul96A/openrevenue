namespace OpenRevenue.Application.Abstractions;

public sealed record UserIdentity(
    Guid Id,
    string Email,
    string DisplayName,
    Guid TenantId,
    IReadOnlyList<string> Roles,
    Guid? CompanyId = null);

/// <summary>Wraps ASP.NET Core Identity so Application code never depends on Identity types.</summary>
public interface IIdentityService
{
    /// <summary>Returns the user if the credentials are valid and the account is active and not locked out; otherwise null.</summary>
    Task<UserIdentity?> ValidateCredentialsAsync(string email, string password, CancellationToken cancellationToken);

    Task<UserIdentity?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>Single-use sign-in token for an active customer-portal user (null when no such user — never reveal which).</summary>
    Task<(UserIdentity User, string Token)?> CreateMagicLinkTokenAsync(string email, CancellationToken cancellationToken);

    /// <summary>Verifies and consumes a magic-link token.</summary>
    Task<UserIdentity?> RedeemMagicLinkTokenAsync(string email, string token, CancellationToken cancellationToken);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public interface ITokenService
{
    AccessToken CreateAccessToken(UserIdentity user);
}
