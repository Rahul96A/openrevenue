namespace OpenRevenue.Application.Abstractions;

public sealed record UserIdentity(
    Guid Id,
    string Email,
    string DisplayName,
    Guid TenantId,
    IReadOnlyList<string> Roles);

/// <summary>Wraps ASP.NET Core Identity so Application code never depends on Identity types.</summary>
public interface IIdentityService
{
    /// <summary>Returns the user if the credentials are valid and the account is active and not locked out; otherwise null.</summary>
    Task<UserIdentity?> ValidateCredentialsAsync(string email, string password, CancellationToken cancellationToken);

    Task<UserIdentity?> FindByIdAsync(Guid userId, CancellationToken cancellationToken);
}

public sealed record AccessToken(string Token, DateTimeOffset ExpiresAt);

public interface ITokenService
{
    AccessToken CreateAccessToken(UserIdentity user);
}
