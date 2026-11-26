using System.Linq.Expressions;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Crm;

/// <summary>EF-translatable projections. Owner names are filled in afterwards from <see cref="IUserDirectory"/>.</summary>
internal static class CrmProjections
{
    public static Expression<Func<Deal, DealSummaryDto>> DealSummary(DateOnly today) => d => new DealSummaryDto(
        d.Id,
        d.Name,
        d.CompanyId,
        d.Company!.Name,
        d.PrimaryContactId,
        d.PrimaryContact == null ? null : d.PrimaryContact.FirstName + " " + d.PrimaryContact.LastName,
        d.OwnerId,
        null,
        d.Stage,
        d.Amount,
        d.Currency,
        d.Probability,
        d.CloseDate,
        d.StageChangedAt,
        d.CloseDate != null && d.CloseDate < today && d.Stage != DealStage.ClosedWon && d.Stage != DealStage.ClosedLost);

    public static readonly Expression<Func<Contact, ContactSummaryDto>> ContactSummary = c => new ContactSummaryDto(
        c.Id,
        c.FirstName,
        c.LastName,
        c.FirstName + " " + c.LastName,
        c.Email,
        c.Phone,
        c.JobTitle,
        c.CompanyId,
        c.Company == null ? null : c.Company.Name,
        c.OwnerId,
        null,
        c.CreatedAt);

    public static List<DealSummaryDto> WithOwners(this IEnumerable<DealSummaryDto> deals, IReadOnlyDictionary<Guid, UserSummary> owners) =>
        deals.Select(d => d with { OwnerName = owners.NameOf(d.OwnerId) }).ToList();

    public static List<ContactSummaryDto> WithOwners(this IEnumerable<ContactSummaryDto> contacts, IReadOnlyDictionary<Guid, UserSummary> owners) =>
        contacts.Select(c => c with { OwnerName = owners.NameOf(c.OwnerId) }).ToList();

    public static DateOnly Today(this TimeProvider clock) => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
}
