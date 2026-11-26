using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Common;

namespace OpenRevenue.Infrastructure.Persistence.Interceptors;

/// <summary>
/// Stamps audit columns, assigns/guards <see cref="ITenantEntity.TenantId"/>, and turns deletes into soft deletes.
/// </summary>
public sealed class AuditingInterceptor(ICurrentUser currentUser, ITenantContext tenantContext, TimeProvider clock)
    : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Apply(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Apply(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private void Apply(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var now = clock.GetUtcNow();
        var actor = currentUser.AuditName;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.Entity is ITenantEntity tenantEntity)
            {
                GuardTenant(entry, tenantEntity);
            }

            if (entry is { State: EntityState.Deleted, Entity: ISoftDelete softDelete })
            {
                entry.State = EntityState.Modified;
                softDelete.IsDeleted = true;
                softDelete.DeletedAt = now;
                softDelete.DeletedBy = actor;
            }

            if (entry.Entity is not IAuditable auditable)
            {
                continue;
            }

            switch (entry.State)
            {
                case EntityState.Added:
                    // Respect an explicit timestamp (demo seed, imports); otherwise stamp now.
                    if (auditable.CreatedAt == default)
                    {
                        auditable.CreatedAt = now;
                    }

                    auditable.CreatedBy ??= actor;
                    break;
                case EntityState.Modified:
                    auditable.UpdatedAt = now;
                    auditable.UpdatedBy = actor;
                    entry.Property(nameof(IAuditable.CreatedAt)).IsModified = false;
                    entry.Property(nameof(IAuditable.CreatedBy)).IsModified = false;
                    break;
            }
        }
    }

    private void GuardTenant(EntityEntry entry, ITenantEntity entity)
    {
        var currentTenant = tenantContext.TenantId;
        switch (entry.State)
        {
            case EntityState.Added when entity.TenantId == Guid.Empty:
                entity.TenantId = currentTenant
                                  ?? throw new InvalidOperationException(
                                      $"Cannot create {entry.Metadata.ClrType.Name} without a tenant in context.");
                break;
            case EntityState.Added when currentTenant is not null && entity.TenantId != currentTenant:
                throw new InvalidOperationException(
                    $"Cross-tenant write blocked for {entry.Metadata.ClrType.Name}.");
            case EntityState.Modified or EntityState.Deleted:
                // TenantId is immutable once persisted.
                entry.Property(nameof(ITenantEntity.TenantId)).IsModified = false;
                break;
        }
    }
}
