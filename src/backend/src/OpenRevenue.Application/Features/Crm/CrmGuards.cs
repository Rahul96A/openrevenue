using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;

namespace OpenRevenue.Application.Features.Crm;

/// <summary>Reference checks shared by CRM commands. All lookups run through tenant query filters.</summary>
internal sealed class CrmGuards(IAppDbContext db, IUserDirectory users)
{
    public async Task EnsureCompanyExistsAsync(Guid companyId, CancellationToken ct)
    {
        if (!await db.Companies.AnyAsync(c => c.Id == companyId, ct))
        {
            throw new NotFoundException("Company", companyId);
        }
    }

    /// <summary>Returns the contact's company id; optionally requires the contact to belong to <paramref name="expectedCompanyId"/>.</summary>
    public async Task<Guid?> EnsureContactAsync(Guid contactId, Guid? expectedCompanyId, CancellationToken ct)
    {
        var contact = await db.Contacts.Where(c => c.Id == contactId).Select(c => new { c.CompanyId }).SingleOrDefaultAsync(ct)
                      ?? throw new NotFoundException("Contact", contactId);
        if (expectedCompanyId is not null && contact.CompanyId != expectedCompanyId)
        {
            throw new BusinessRuleException("contact_company_mismatch", "The primary contact must work at the deal's company.");
        }

        return contact.CompanyId;
    }

    public async Task<Guid> GetDealCompanyIdAsync(Guid dealId, CancellationToken ct) =>
        await db.Deals.Where(d => d.Id == dealId).Select(d => (Guid?)d.CompanyId).SingleOrDefaultAsync(ct)
        ?? throw new NotFoundException("Deal", dealId);

    public async Task EnsureStaffUserAsync(Guid? userId, string field, CancellationToken ct)
    {
        if (userId is { } id && !await users.IsStaffAsync(id, ct))
        {
            throw new BusinessRuleException("invalid_user", $"{field} must be a member of your team.");
        }
    }
}

internal static class OwnerNames
{
    public static async Task<IReadOnlyDictionary<Guid, UserSummary>> ResolveAsync(
        this IUserDirectory users, IEnumerable<Guid?> ids, CancellationToken ct) =>
        await users.GetManyAsync(ids, ct);

    public static string? NameOf(this IReadOnlyDictionary<Guid, UserSummary> map, Guid? id) =>
        id is { } key && map.TryGetValue(key, out var user) ? user.DisplayName : null;
}
