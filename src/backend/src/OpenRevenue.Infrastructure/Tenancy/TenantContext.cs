using OpenRevenue.Application.Abstractions;

namespace OpenRevenue.Infrastructure.Tenancy;

/// <summary>Scoped. Uses the authenticated user's tenant unless overridden (background jobs, seeding).</summary>
internal sealed class TenantContext(ICurrentUser currentUser) : ITenantContext
{
    private Guid? _override;

    public Guid? TenantId => _override ?? currentUser.TenantId;

    public IDisposable UseTenant(Guid tenantId)
    {
        var previous = _override;
        _override = tenantId;
        return new Scope(() => _override = previous);
    }

    private sealed class Scope(Action onDispose) : IDisposable
    {
        private Action? _onDispose = onDispose;

        public void Dispose()
        {
            _onDispose?.Invoke();
            _onDispose = null;
        }
    }
}
