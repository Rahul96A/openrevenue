namespace OpenRevenue.Application.Abstractions;

public sealed record EmailMessage(string ToEmail, string? ToName, string Subject, string HtmlBody, string TextBody);

/// <summary>Sends transactional email (SMTP → Mailpit locally). Never throws: returns false and logs on failure.</summary>
public interface IEmailSender
{
    Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken);
}

/// <summary>Gap-free, per-tenant counters for human-readable numbers (quotes, invoices).</summary>
public interface ISequenceGenerator
{
    /// <summary>Returns the next value for <paramref name="name"/>, starting at <paramref name="start"/>.</summary>
    Task<long> NextAsync(string name, long start, CancellationToken cancellationToken);
}

public static class Sequences
{
    public const string Quote = "quote";
    public const long QuoteStart = 1001;
    public const string Contract = "contract";
    public const long ContractStart = 1001;
}

/// <summary>Absolute URLs for links that leave the app (emails, public pages).</summary>
public interface IAppUrls
{
    string App(string path);
    string PublicQuote(string token);
}

public sealed record QuotePdfLine(
    string Name,
    string? Description,
    string Sku,
    int Quantity,
    string UnitLabel,
    decimal ListUnitPrice,
    decimal DiscountPercent,
    decimal NetAmount,
    string Cadence);

public sealed record QuotePdfModel(
    string TenantName,
    string AccentColor,
    string? LogoUrl,
    string QuoteNumber,
    int Version,
    string Title,
    string Status,
    DateOnly IssuedOn,
    DateOnly ValidUntil,
    string Currency,
    string CompanyName,
    string? CompanyAddress,
    string? ContactName,
    string? ContactEmail,
    string? PreparedBy,
    string? HeaderText,
    IReadOnlyList<QuotePdfLine> Lines,
    decimal ListTotal,
    decimal DiscountTotal,
    decimal RecurringAnnualTotal,
    decimal OneTimeTotal,
    decimal Total,
    string? Terms,
    string? Notes,
    string? FooterText);

/// <summary>Evidence printed on the signature certificate page appended to a signed quote.</summary>
public sealed record SignatureCertificate(
    string QuoteNumber,
    int Version,
    string ContractNumber,
    string DocumentSha256,
    string SignerName,
    string SignerEmail,
    string Method,
    string? TypedName,
    byte[]? DrawnImagePng,
    DateTimeOffset SignedAt,
    string? IpAddress,
    string? UserAgent,
    string ConsentText);

public interface IQuotePdfRenderer
{
    /// <summary>Renders the quote; with a certificate, appends the signature certificate page.</summary>
    byte[] Render(QuotePdfModel model, SignatureCertificate? certificate = null);
}
