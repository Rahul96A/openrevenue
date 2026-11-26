using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Infrastructure.Persistence;
using OpenRevenue.Infrastructure.Persistence.Configurations;

namespace OpenRevenue.Infrastructure.Search;

/// <summary>
/// Prefix full-text search over the generated tsvector columns ("acm cor" → 'acm:* &amp; cor:*').
/// Tenant and soft-delete query filters still apply.
/// </summary>
internal sealed partial class SearchService(AppDbContext db) : ISearchService
{
    private const int MaxTerms = 6;

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int perTypeLimit, CancellationToken cancellationToken)
    {
        var tsQuery = ToPrefixTsQuery(query);
        if (tsQuery is null)
        {
            return [];
        }

        var hits = new List<SearchHit>();

        var companies = await db.Companies.AsNoTracking()
            .Where(c => EF.Property<NpgsqlTsVector>(c, SearchVector.Property).Matches(EF.Functions.ToTsQuery("simple", tsQuery)))
            .Select(c => new
            {
                c.Id, c.Name, c.Industry, c.City,
                Rank = EF.Property<NpgsqlTsVector>(c, SearchVector.Property).Rank(EF.Functions.ToTsQuery("simple", tsQuery)),
            })
            .OrderByDescending(c => c.Rank).ThenBy(c => c.Name)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(companies.Select(c => new SearchHit(
            SearchResultType.Company, c.Id, c.Name, Join(c.Industry, c.City), SearchResultType.Company, c.Id, c.Rank)));

        var contacts = await db.Contacts.AsNoTracking()
            .Where(c => EF.Property<NpgsqlTsVector>(c, SearchVector.Property).Matches(EF.Functions.ToTsQuery("simple", tsQuery)))
            .Select(c => new
            {
                c.Id, c.FirstName, c.LastName, c.JobTitle,
                CompanyName = c.Company == null ? null : c.Company.Name,
                Rank = EF.Property<NpgsqlTsVector>(c, SearchVector.Property).Rank(EF.Functions.ToTsQuery("simple", tsQuery)),
            })
            .OrderByDescending(c => c.Rank).ThenBy(c => c.LastName)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(contacts.Select(c => new SearchHit(
            SearchResultType.Contact, c.Id, $"{c.FirstName} {c.LastName}", Join(c.JobTitle, c.CompanyName), SearchResultType.Contact, c.Id, c.Rank)));

        var deals = await db.Deals.AsNoTracking()
            .Where(d => EF.Property<NpgsqlTsVector>(d, SearchVector.Property).Matches(EF.Functions.ToTsQuery("simple", tsQuery)))
            .Select(d => new
            {
                d.Id, d.Name, d.Stage, CompanyName = d.Company!.Name,
                Rank = EF.Property<NpgsqlTsVector>(d, SearchVector.Property).Rank(EF.Functions.ToTsQuery("simple", tsQuery)),
            })
            .OrderByDescending(d => d.Rank).ThenBy(d => d.Name)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(deals.Select(d => new SearchHit(
            SearchResultType.Deal, d.Id, d.Name, Join(d.Stage.Label(), d.CompanyName), SearchResultType.Deal, d.Id, d.Rank)));

        var notes = await db.Activities.AsNoTracking()
            .Where(a => a.Kind == ActivityKind.Note || a.Kind == ActivityKind.Call || a.Kind == ActivityKind.Email
                        || a.Kind == ActivityKind.Meeting || a.Kind == ActivityKind.Task)
            .Where(a => EF.Property<NpgsqlTsVector>(a, SearchVector.Property).Matches(EF.Functions.ToTsQuery("simple", tsQuery)))
            .Select(a => new
            {
                a.Id, a.Kind, a.Subject, a.DealId, a.ContactId, a.CompanyId,
                Context = db.Deals.Where(d => d.Id == a.DealId).Select(d => d.Name).FirstOrDefault()
                          ?? db.Companies.Where(c => c.Id == a.CompanyId).Select(c => c.Name).FirstOrDefault(),
                Rank = EF.Property<NpgsqlTsVector>(a, SearchVector.Property).Rank(EF.Functions.ToTsQuery("simple", tsQuery)),
            })
            .OrderByDescending(a => a.Rank)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(notes
            .Where(n => (n.DealId ?? n.ContactId ?? n.CompanyId) is not null)
            .Select(n =>
            {
                var (targetType, targetId) = n switch
                {
                    { DealId: { } id } => (SearchResultType.Deal, id),
                    { ContactId: { } id } => (SearchResultType.Contact, id),
                    _ => (SearchResultType.Company, n.CompanyId!.Value),
                };
                return new SearchHit(SearchResultType.Note, n.Id, n.Subject, Join(n.Kind.ToString(), n.Context), targetType, targetId, n.Rank);
            }));

        return hits;
    }

    /// <summary>Builds a safe prefix tsquery from free text; returns null when no searchable terms remain.</summary>
    internal static string? ToPrefixTsQuery(string query)
    {
        var terms = TermRegex().Matches(query.ToLowerInvariant())
            .Select(m => m.Value)
            .Distinct()
            .Take(MaxTerms)
            .ToList();
        return terms.Count == 0 ? null : string.Join(" & ", terms.Select(t => $"{t}:*"));
    }

    private static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return present.Length == 0 ? null : string.Join(" · ", present);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TermRegex();
}
