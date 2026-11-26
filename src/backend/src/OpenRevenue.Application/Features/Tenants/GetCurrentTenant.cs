using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;

namespace OpenRevenue.Application.Features.Tenants;

public sealed record TenantDto(
    Guid Id,
    string Name,
    string Slug,
    string DefaultCurrency,
    string TimeZone,
    string BrandPrimaryColor,
    string? LogoUrl);

public sealed record GetCurrentTenantQuery : IRequest<TenantDto>;

internal sealed class GetCurrentTenantQueryHandler(ITenantContext tenant, IAppDbContext db)
    : IRequestHandler<GetCurrentTenantQuery, TenantDto>
{
    public async Task<TenantDto> HandleAsync(GetCurrentTenantQuery request, CancellationToken cancellationToken)
    {
        var tenantId = tenant.TenantId ?? throw new ForbiddenException("No tenant in context.");
        return await db.Tenants
                   .AsNoTracking()
                   .Where(t => t.Id == tenantId)
                   .Select(t => new TenantDto(t.Id, t.Name, t.Slug, t.DefaultCurrency, t.TimeZone, t.BrandPrimaryColor, t.LogoUrl))
                   .SingleOrDefaultAsync(cancellationToken)
               ?? throw new NotFoundException("Tenant", tenantId);
    }
}
