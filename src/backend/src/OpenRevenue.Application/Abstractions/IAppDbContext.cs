using Microsoft.EntityFrameworkCore;
using OpenRevenue.Domain.Tenants;

namespace OpenRevenue.Application.Abstractions;

/// <summary>Unit of work exposed to Application handlers. Tenant and soft-delete filters are applied automatically.</summary>
public interface IAppDbContext
{
    DbSet<Tenant> Tenants { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}
