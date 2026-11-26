using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;

namespace OpenRevenue.Application.Features.Auth;

public sealed record GetCurrentUserQuery : IRequest<UserDto>;

internal sealed class GetCurrentUserQueryHandler(
    ICurrentUser currentUser,
    IIdentityService identity,
    IAppDbContext db) : IRequestHandler<GetCurrentUserQuery, UserDto>
{
    public async Task<UserDto> HandleAsync(GetCurrentUserQuery request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId ?? throw new UnauthorizedException("Not signed in.");
        var user = await identity.FindByIdAsync(userId, cancellationToken)
                   ?? throw new UnauthorizedException("Account no longer exists.");

        var tenantName = await db.Tenants
            .Where(t => t.Id == user.TenantId)
            .Select(t => t.Name)
            .SingleAsync(cancellationToken);

        return new UserDto(user.Id, user.Email, user.DisplayName, user.TenantId, tenantName, user.Roles);
    }
}
