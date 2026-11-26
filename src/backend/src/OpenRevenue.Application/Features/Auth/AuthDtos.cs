namespace OpenRevenue.Application.Features.Auth;

public sealed record UserDto(
    Guid Id,
    string Email,
    string DisplayName,
    Guid TenantId,
    string TenantName,
    IReadOnlyList<string> Roles);

public sealed record AuthResponse(string AccessToken, DateTimeOffset ExpiresAt, UserDto User);
