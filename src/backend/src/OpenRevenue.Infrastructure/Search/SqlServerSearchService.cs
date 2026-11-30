using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Crm;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Search;

/// <summary>Helpers shared by the search implementations.</summary>
internal static partial class SearchText
{
    /// <summary>Lower-cased letter/digit runs of the query, de-duplicated — never SQL or wildcard syntax.</summary>
    public static List<string> Terms(string query, int maxTerms) =>
        TermRegex().Matches(query.ToLowerInvariant())
            .Select(m => m.Value)
            .Distinct()
            .Take(maxTerms)
            .ToList();

    public static string? Join(params string?[] parts)
    {
        var present = parts.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return present.Length == 0 ? null : string.Join(" · ", present);
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex TermRegex();
}

/// <summary>
/// SQL Server / Azure SQL search: every term must appear (case-insensitively, via the default collation) in one of the
/// same columns the Postgres tsvector covers. Hits whose title starts with the first term rank higher. Small demo
/// tenants don't need a full-text catalog, and Azure SQL's free offer works without one.
/// </summary>
internal sealed class SqlServerSearchService(AppDbContext db) : ISearchService
{
    private const int MaxTerms = 6;

    public async Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int perTypeLimit, CancellationToken cancellationToken)
    {
        var terms = SearchText.Terms(query, MaxTerms);
        if (terms.Count == 0)
        {
            return [];
        }

        var first = terms[0];
        var hits = new List<SearchHit>();

        var companyQuery = db.Companies.AsNoTracking();
        foreach (var term in terms)
        {
            companyQuery = companyQuery.Where(c => c.Name.Contains(term) || (c.Domain != null && c.Domain.Contains(term))
                || (c.Industry != null && c.Industry.Contains(term)) || (c.City != null && c.City.Contains(term)));
        }

        var companies = await companyQuery
            .Select(c => new { c.Id, c.Name, c.Industry, c.City, Rank = c.Name.StartsWith(first) ? 1.0 : 0.5 })
            .OrderByDescending(c => c.Rank).ThenBy(c => c.Name)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(companies.Select(c => new SearchHit(
            SearchResultType.Company, c.Id, c.Name, SearchText.Join(c.Industry, c.City), SearchResultType.Company, c.Id, c.Rank)));

        var contactQuery = db.Contacts.AsNoTracking();
        foreach (var term in terms)
        {
            contactQuery = contactQuery.Where(c => c.FirstName.Contains(term) || c.LastName.Contains(term)
                || (c.Email != null && c.Email.Contains(term)) || (c.JobTitle != null && c.JobTitle.Contains(term)));
        }

        var contacts = await contactQuery
            .Select(c => new
            {
                c.Id, c.FirstName, c.LastName, c.JobTitle,
                CompanyName = c.Company == null ? null : c.Company.Name,
                Rank = c.FirstName.StartsWith(first) || c.LastName.StartsWith(first) ? 1.0 : 0.5,
            })
            .OrderByDescending(c => c.Rank).ThenBy(c => c.LastName)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(contacts.Select(c => new SearchHit(
            SearchResultType.Contact, c.Id, $"{c.FirstName} {c.LastName}", SearchText.Join(c.JobTitle, c.CompanyName), SearchResultType.Contact, c.Id, c.Rank)));

        var dealQuery = db.Deals.AsNoTracking();
        foreach (var term in terms)
        {
            dealQuery = dealQuery.Where(d => d.Name.Contains(term));
        }

        var deals = await dealQuery
            .Select(d => new { d.Id, d.Name, d.Stage, CompanyName = d.Company!.Name, Rank = d.Name.StartsWith(first) ? 1.0 : 0.5 })
            .OrderByDescending(d => d.Rank).ThenBy(d => d.Name)
            .Take(perTypeLimit)
            .ToListAsync(cancellationToken);
        hits.AddRange(deals.Select(d => new SearchHit(
            SearchResultType.Deal, d.Id, d.Name, SearchText.Join(d.Stage.Label(), d.CompanyName), SearchResultType.Deal, d.Id, d.Rank)));

        var noteQuery = db.Activities.AsNoTracking()
            .Where(a => a.Kind == ActivityKind.Note || a.Kind == ActivityKind.Call || a.Kind == ActivityKind.Email
                        || a.Kind == ActivityKind.Meeting || a.Kind == ActivityKind.Task);
        foreach (var term in terms)
        {
            noteQuery = noteQuery.Where(a => a.Subject.Contains(term) || (a.Body != null && a.Body.Contains(term)));
        }

        var notes = await noteQuery
            .Select(a => new
            {
                a.Id, a.Kind, a.Subject, a.DealId, a.ContactId, a.CompanyId, a.OccurredAt,
                Context = db.Deals.Where(d => d.Id == a.DealId).Select(d => d.Name).FirstOrDefault()
                          ?? db.Companies.Where(c => c.Id == a.CompanyId).Select(c => c.Name).FirstOrDefault(),
                Rank = a.Subject.StartsWith(first) ? 1.0 : 0.5,
            })
            .OrderByDescending(a => a.Rank).ThenByDescending(a => a.OccurredAt)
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
                return new SearchHit(SearchResultType.Note, n.Id, n.Subject, SearchText.Join(n.Kind.ToString(), n.Context), targetType, targetId, n.Rank);
            }));

        return hits;
    }
}
