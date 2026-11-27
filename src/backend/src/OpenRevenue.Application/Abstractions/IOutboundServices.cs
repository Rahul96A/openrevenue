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
    public const string Subscription = "subscription";
    public const string Invoice = "invoice";
    public const string CreditNote = "credit-note";
    public const long DefaultStart = 1001;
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

// ---------------------------------------------------------------- Payments & realtime

public sealed record CheckoutRequest(
    Guid InvoiceId, string InvoiceNumber, decimal Amount, string Currency, string? CustomerEmail,
    string LinkToken, Guid TenantId, string SuccessUrl, string CancelUrl);

public sealed record CheckoutSession(string SessionId, string Url);

public sealed record CheckoutStatus(bool Paid, decimal AmountPaid, string? PaymentReference);

/// <summary>
/// Hosted checkout. Stripe Checkout in test mode when a <c>sk_test_</c> key is configured; otherwise a clearly
/// labelled simulated checkout page so demos work without Stripe credentials.
/// </summary>
public interface IPaymentGateway
{
    Domain.Billing.PaymentProvider Provider { get; }
    Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken);

    /// <summary>Looks the session up at the provider (null for the simulated gateway).</summary>
    Task<CheckoutStatus?> GetCheckoutStatusAsync(string sessionId, CancellationToken cancellationToken);
}

/// <summary>Pushes events to connected browsers of the current tenant (and optionally one customer company).</summary>
public interface IRealtimeNotifier
{
    Task PublishAsync(string eventName, object payload, Guid? companyId, CancellationToken cancellationToken);
}

public static class RealtimeEvents
{
    public const string InvoiceCreated = "invoiceCreated";
    public const string InvoicePaid = "invoicePaid";
    public const string PaymentRecorded = "paymentRecorded";
}

public sealed record InvoicePdfLine(string Description, string? Period, int Quantity, decimal UnitPrice, decimal Amount);

public sealed record InvoicePdfModel(
    string TenantName,
    string AccentColor,
    string InvoiceNumber,
    string Status,
    DateOnly IssueDate,
    DateOnly DueDate,
    string Currency,
    string CompanyName,
    string? CompanyAddress,
    string? ContactName,
    string? ContactEmail,
    string? SubscriptionNumber,
    IReadOnlyList<InvoicePdfLine> Lines,
    decimal Subtotal,
    string? TaxName,
    decimal TaxRatePercent,
    bool TaxInclusive,
    decimal TaxTotal,
    decimal Total,
    decimal CreditApplied,
    decimal AmountPaid,
    decimal AmountDue,
    string? PayUrl,
    string? FooterText);

public interface IInvoicePdfRenderer
{
    byte[] Render(InvoicePdfModel model);
}
