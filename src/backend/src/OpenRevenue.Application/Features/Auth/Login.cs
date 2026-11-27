using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;

namespace OpenRevenue.Application.Features.Auth;

public sealed record LoginCommand(string Email, string Password) : IRequest<AuthResponse>;

public sealed class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(128);
    }
}

internal sealed class LoginCommandHandler(
    IIdentityService identity,
    ITokenService tokens,
    IAppDbContext db) : IRequestHandler<LoginCommand, AuthResponse>
{
    public async Task<AuthResponse> HandleAsync(LoginCommand request, CancellationToken cancellationToken)
    {
        var user = await identity.ValidateCredentialsAsync(request.Email.Trim(), request.Password, cancellationToken)
                   ?? throw new UnauthorizedException();

        // No tenant is in context before sign-in, so look the user's tenant up explicitly.
        var tenantName = await db.Tenants
                             .IgnoreQueryFilters()
                             .Where(t => t.Id == user.TenantId && !t.IsDeleted)
                             .Select(t => t.Name)
                             .SingleOrDefaultAsync(cancellationToken)
                         ?? throw new UnauthorizedException("Your organisation is not active.");

        var token = tokens.CreateAccessToken(user);
        return new AuthResponse(
            token.Token,
            token.ExpiresAt,
            new UserDto(user.Id, user.Email, user.DisplayName, user.TenantId, tenantName, user.Roles));
    }
}
