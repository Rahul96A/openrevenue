using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Application.Features.Quotes;

internal sealed class QuoteDiffHandler(IAppDbContext db) : IRequestHandler<GetQuoteDiffQuery, QuoteDiffDto>
{
    public async Task<QuoteDiffDto> HandleAsync(GetQuoteDiffQuery request, CancellationToken cancellationToken)
    {
        var to = await LoadAsync(request.Id, cancellationToken) ?? throw new NotFoundException("Quote", request.Id);
        Quote from;
        if (request.AgainstId is { } againstId)
        {
            from = await LoadAsync(againstId, cancellationToken) ?? throw new NotFoundException("Quote", againstId);
            if (from.Number != to.Number)
            {
                throw new BusinessRuleException("different_quotes", "Only versions of the same quote can be compared.");
            }
        }
        else
        {
            var previousId = await db.Quotes.Where(q => q.Number == to.Number && q.Version < to.Version)
                .OrderByDescending(q => q.Version).Select(q => (Guid?)q.Id).FirstOrDefaultAsync(cancellationToken)
                ?? throw new BusinessRuleException("no_previous_version", "This is the first version; there's nothing to compare.");
            from = (await LoadAsync(previousId, cancellationToken))!;
        }

        var header = new List<FieldChangeDto>();
        void Compare(string field, string? a, string? b)
        {
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                header.Add(new FieldChangeDto(field, a, b));
            }
        }

        Compare("Title", from.Title, to.Title);
        Compare("Valid until", from.ValidUntil.ToString("yyyy-MM-dd"), to.ValidUntil.ToString("yyyy-MM-dd"));
        Compare("Recipient", Name(from.Contact), Name(to.Contact));
        Compare("Price book", from.PriceBook?.Name, to.PriceBook?.Name);
        Compare("Terms", Summarize(from.Terms), Summarize(to.Terms));
        Compare("Notes", Summarize(from.Notes), Summarize(to.Notes));

        var fromLines = from.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First());
        var toLines = to.Lines.GroupBy(l => l.ProductId).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<LineChangeDto>();

        foreach (var line in to.Lines.OrderBy(l => l.SortOrder))
        {
            if (!fromLines.TryGetValue(line.ProductId, out var before))
            {
                changes.Add(new LineChangeDto(LineChangeType.Added, line.Sku, line.Name, null, line.Quantity, null, line.DiscountPercent, null, line.AnnualizedNetAmount));
            }
            else if (before.Quantity != line.Quantity || before.DiscountPercent != line.DiscountPercent || before.AnnualizedNetAmount != line.AnnualizedNetAmount)
            {
                changes.Add(new LineChangeDto(LineChangeType.Changed, line.Sku, line.Name, before.Quantity, line.Quantity,
                    before.DiscountPercent, line.DiscountPercent, before.AnnualizedNetAmount, line.AnnualizedNetAmount));
            }
        }

        foreach (var line in from.Lines.Where(l => !toLines.ContainsKey(l.ProductId)).OrderBy(l => l.SortOrder))
        {
            changes.Add(new LineChangeDto(LineChangeType.Removed, line.Sku, line.Name, line.Quantity, null, line.DiscountPercent, null, line.AnnualizedNetAmount, null));
        }

        return new QuoteDiffDto(from.Id, from.Version, to.Id, to.Version, to.Currency, from.Total, to.Total, header, changes);
    }

    private Task<Quote?> LoadAsync(Guid id, CancellationToken ct) =>
        db.Quotes.AsNoTracking()
            .Include(q => q.Lines)
            .Include(q => q.Contact)
            .Include(q => q.PriceBook)
            .SingleOrDefaultAsync(q => q.Id == id, ct);

    private static string? Name(Domain.Crm.Contact? c) => c is null ? null : $"{c.FirstName} {c.LastName}";

    private static string? Summarize(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : text.Length <= 80 ? text : text[..77] + "…";
}

internal sealed class QuotePdfHandler(IAppDbContext db, IUserDirectory users, IQuotePdfRenderer renderer)
    : IRequestHandler<GetQuotePdfQuery, QuotePdfFile>
{
    public async Task<QuotePdfFile> HandleAsync(GetQuotePdfQuery request, CancellationToken cancellationToken)
    {
        var quote = await db.Quotes.AsNoTracking()
                        .Include(q => q.Lines.OrderBy(l => l.SortOrder))
                        .Include(q => q.Company)
                        .Include(q => q.Contact)
                        .Include(q => q.Template)
                        .SingleOrDefaultAsync(q => q.Id == request.Id, cancellationToken)
                    ?? throw new NotFoundException("Quote", request.Id);
        var model = await QuotePdfModelFactory.BuildAsync(db, users, quote, cancellationToken);
        return new QuotePdfFile(renderer.Render(model), $"{quote.DisplayNumber}-v{quote.Version}.pdf");
    }
}

/// <summary>Maps a quote (with Lines, Company, Contact and Template loaded) to the PDF model. Reused by the public quote page.</summary>
public static class QuotePdfModelFactory
{
    public static async Task<QuotePdfModel> BuildAsync(IAppDbContext db, IUserDirectory users, Quote quote, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.Name, t.BrandPrimaryColor, t.LogoUrl }).FirstAsync(ct);
        var owner = quote.OwnerId is { } id && (await users.GetManyAsync([id], ct)).TryGetValue(id, out var o) ? o.DisplayName : null;
        var company = quote.Company!;
        var address = string.Join(", ", new[] { company.City, company.Region, company.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));

        return new QuotePdfModel(
            tenant.Name,
            quote.Template?.AccentColor ?? tenant.BrandPrimaryColor,
            quote.Template?.LogoUrl ?? tenant.LogoUrl,
            quote.DisplayNumber,
            quote.Version,
            quote.Title,
            quote.Status.ToString(),
            DateOnly.FromDateTime((quote.SentAt ?? quote.CreatedAt).UtcDateTime),
            quote.ValidUntil,
            quote.Currency,
            company.Name,
            string.IsNullOrEmpty(address) ? null : address,
            quote.Contact is null ? null : $"{quote.Contact.FirstName} {quote.Contact.LastName}",
            quote.Contact?.Email,
            owner,
            quote.Template?.HeaderText,
            quote.Lines.Select(l => new QuotePdfLine(
                l.Name, l.Description, l.Sku, l.Quantity, l.Unit, l.ListUnitPrice, l.DiscountPercent, l.NetAmount,
                l.ProductType == ProductType.Recurring ? $"per {(l.BillingPeriod ?? BillingPeriod.Annual).Per()}" : "one-time")).ToList(),
            quote.ListTotal,
            quote.DiscountTotal,
            quote.RecurringAnnualTotal,
            quote.OneTimeTotal,
            quote.Total,
            quote.Terms,
            quote.Notes,
            quote.Template?.FooterText);
    }
}
