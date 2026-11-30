namespace OpenRevenue.Application.Abstractions;

public enum SearchResultType
{
    Company,
    Contact,
    Deal,
    Note,
}

/// <param name="TargetType">Record to open for this hit (for notes: the deal, contact or company they belong to).</param>
public sealed record SearchHit(
    SearchResultType Type,
    Guid Id,
    string Title,
    string? Subtitle,
    SearchResultType TargetType,
    Guid TargetId,
    double Rank);

/// <summary>Full-text (Postgres) or LIKE-based (SQL Server) search across CRM records in the current tenant.</summary>
public interface ISearchService
{
    Task<IReadOnlyList<SearchHit>> SearchAsync(string query, int perTypeLimit, CancellationToken cancellationToken);
}

public sealed record DemoDataSummary(int Companies, int Contacts, int Deals, int Activities, int Products = 0, int Quotes = 0, int Contracts = 0, int Subscriptions = 0, int Invoices = 0);

/// <summary>Resets the demo tenant's business data to the deterministic seed.</summary>
public interface IDemoDataService
{
    Task<DemoDataSummary> ResetAsync(CancellationToken cancellationToken);
}
