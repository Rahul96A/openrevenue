using System.Security.Claims;
using Microsoft.IdentityModel.JsonWebTokens;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Api.Hosting;

/// <summary>Reads the current principal from the JWT claims on the HTTP request.</summary>
internal sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public Guid? UserId => ParseGuid(JwtRegisteredClaimNames.Sub);

    public string? Email => Principal?.FindFirstValue(JwtRegisteredClaimNames.Email);

    public string? DisplayName => Principal?.FindFirstValue(AppClaims.DisplayName);

    public Guid? TenantId => ParseGuid(AppClaims.TenantId);

    public Guid? CompanyId => ParseGuid(AppClaims.CompanyId);

    public IReadOnlyCollection<string> Roles =>
        Principal?.FindAll("role").Select(c => c.Value).ToArray() ?? [];

    public bool IsInRole(string role) => Principal?.IsInRole(role) == true;

    private Guid? ParseGuid(string claimType) =>
        IsAuthenticated && Guid.TryParse(Principal!.FindFirstValue(claimType), out var value) ? value : null;
}
