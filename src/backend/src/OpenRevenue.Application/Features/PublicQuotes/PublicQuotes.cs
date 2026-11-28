using System.Security.Cryptography;
using System.Text.RegularExpressions;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Crm;
using OpenRevenue.Application.Features.Quotes;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Contracts;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.PublicQuotes;

// ---------------------------------------------------------------- DTOs

public sealed record PublicQuoteLineDto(
    string Name, string? Description, string Sku, int Quantity, string Unit, decimal ListUnitPrice, decimal DiscountPercent, decimal NetAmount, string Cadence);

public sealed record PublicSignatureDto(string SignerName, DateTimeOffset SignedAt, string ContractNumber, string DocumentSha256);

public sealed record PublicQuoteDto(
    string TenantName,
    string AccentColor,
    string QuoteNumber,
    int Version,
    string Title,
    QuoteStatus Status,
    DateOnly ValidUntil,
    string Currency,
    string CompanyName,
    string? ContactName,
    string? ContactEmail,
    string? PreparedBy,
    string? HeaderText,
    IReadOnlyList<PublicQuoteLineDto> Lines,
    QuoteTotalsDto Totals,
    string? Terms,
    string? Notes,
    string? FooterText,
    string ConsentText,
    PublicSignatureDto? Signature,
    DateTimeOffset? DeclinedAt);

/// <param name="DrawnImageDataUrl">data:image/png;base64,… (Drawn only).</param>
public sealed record SignQuoteRequest(
    string SignerName,
    string SignerEmail,
    SignatureMethod Method,
    string? TypedName,

    string? DrawnImageDataUrl,
    bool AcceptTerms);

public sealed record DeclineQuoteRequest(string Reason);

public sealed record PublicPdfFile(byte[] Content, string FileName);

// ---------------------------------------------------------------- Requests

public sealed record GetPublicQuoteQuery(string Token) : IRequest<PublicQuoteDto>;
public sealed record GetPublicQuotePdfQuery(string Token) : IRequest<PublicPdfFile>;
public sealed record SignQuoteCommand(string Token, SignQuoteRequest Request, string? IpAddress, string? UserAgent) : IRequest<PublicQuoteDto>;
public sealed record DeclineQuoteCommand(string Token, DeclineQuoteRequest Request) : IRequest<PublicQuoteDto>;

public sealed partial class SignQuoteCommandValidator : AbstractValidator<SignQuoteCommand>
{
    public const int MaxImageBytes = 256 * 1024;

    public SignQuoteCommandValidator()
    {
        RuleFor(x => x.Request.SignerName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Request.SignerEmail).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Request.Method).IsInEnum();
        RuleFor(x => x.Request.AcceptTerms).Equal(true).WithMessage("Please confirm you agree to the terms.");
        RuleFor(x => x.Request.TypedName).NotEmpty().MaximumLength(200)
            .When(x => x.Request.Method == SignatureMethod.Typed).WithMessage("Type your full name to sign.");
        RuleFor(x => x.Request.DrawnImageDataUrl)
            .Must(url => PublicQuoteRules.TryDecodePng(url, out _))
            .When(x => x.Request.Method == SignatureMethod.Drawn)
            .WithMessage("Draw your signature before signing.");
    }
}

public sealed class DeclineQuoteCommandValidator : AbstractValidator<DeclineQuoteCommand>
{
    public DeclineQuoteCommandValidator() => RuleFor(x => x.Request.Reason).NotEmpty().MaximumLength(1000);
}

// ---------------------------------------------------------------- Rules

public static partial class PublicQuoteRules
{
    public static string ConsentText(string companyName) =>
        $"By signing, I accept this quote and its terms and confirm I am authorized to do so on behalf of {companyName}. " +
        "This demo e-signature records my name, email, IP address, browser and the time of signing. It is not a certified e-signature service.";

    /// <summary>Accepts only a PNG data URL within the size limit (the PNG signature bytes are checked).</summary>
    public static bool TryDecodePng(string? dataUrl, out byte[] png)
    {
        png = [];
        const string prefix = "data:image/png;base64,";
        if (string.IsNullOrEmpty(dataUrl) || !dataUrl.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            png = Convert.FromBase64String(dataUrl[prefix.Length..]);
        }
        catch (FormatException)
        {
            return false;
        }

        ReadOnlySpan<byte> magic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        return png.Length is >= 60 and <= SignQuoteCommandValidator.MaxImageBytes && png.AsSpan().StartsWith(magic);
    }

    public static bool IsWellFormedToken(string token) => TokenRegex().IsMatch(token);

    public static string Sha256Hex(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    [GeneratedRegex("^[A-Za-z0-9_-]{32,64}$")]
    private static partial Regex TokenRegex();
}

/// <summary>
/// Resolves a public quote token without a signed-in user: finds the quote across tenants by its unguessable
/// token, then switches the tenant context so every later query runs under the normal tenant filters.
/// </summary>
public sealed class PublicQuoteAccess(IAppDbContext db, ITenantContext tenantContext, TimeProvider clock)
{
    public async Task<(Quote Quote, IDisposable TenantScope)> ResolveAsync(string token, CancellationToken ct)
    {
        const string invalid = "This quote link is invalid or has been replaced by a newer version. Ask your contact for the latest link.";
        if (!PublicQuoteRules.IsWellFormedToken(token))
        {
            throw new GoneException(invalid);
        }

        var match = await db.Quotes.IgnoreQueryFilters()
                        .Where(q => q.PublicToken == token && !q.IsDeleted)
                        .Select(q => new { q.Id, q.TenantId })
                        .SingleOrDefaultAsync(ct)
                    ?? throw new GoneException(invalid);

        var scope = tenantContext.UseTenant(match.TenantId);
        try
        {
            var quote = await db.Quotes
                .Include(q => q.Lines.OrderBy(l => l.SortOrder))
                .Include(q => q.Company)
                .Include(q => q.Contact)
                .Include(q => q.Template)
                .Include(q => q.Deal)
                .SingleAsync(q => q.Id == match.Id, ct);

            // Links stop working after the valid-until date (accepted quotes keep a download window).
            if (quote.Status == QuoteStatus.Sent && quote.PublicTokenExpiresAt < clock.GetUtcNow())
            {
                quote.Status = QuoteStatus.Expired;
                await db.SaveChangesAsync(ct);
                throw new GoneException($"This quote expired on {quote.ValidUntil:MMMM d, yyyy}. Ask your contact for an updated quote.");
            }

            if (quote.Status is not (QuoteStatus.Sent or QuoteStatus.Accepted or QuoteStatus.Declined))
            {
                throw new GoneException(invalid);
            }

            return (quote, scope);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }
}

// ---------------------------------------------------------------- Handlers

internal sealed class PublicQuoteHandlers(
    IAppDbContext db,
    PublicQuoteAccess access,
    IUserDirectory users,
    IQuotePdfRenderer renderer,
    ISequenceGenerator sequences,
    IEmailSender email,
    IAppUrls urls,
    ICurrentUser currentUser,
    Integrations.IWebhookPublisher webhooks,
    TimeProvider clock) :
    IRequestHandler<GetPublicQuoteQuery, PublicQuoteDto>,
    IRequestHandler<GetPublicQuotePdfQuery, PublicPdfFile>,
    IRequestHandler<SignQuoteCommand, PublicQuoteDto>,
    IRequestHandler<DeclineQuoteCommand, PublicQuoteDto>
{
    public async Task<PublicQuoteDto> HandleAsync(GetPublicQuoteQuery request, CancellationToken cancellationToken)
    {
        var (quote, scope) = await access.ResolveAsync(request.Token, cancellationToken);
        using (scope)
        {
            if (quote.ViewedAt is null && quote.Status == QuoteStatus.Sent)
            {
                quote.ViewedAt = clock.GetUtcNow();
                Log(quote, $"{quote.DisplayNumber} v{quote.Version} opened by the customer", null, "Customer");
                await db.SaveChangesAsync(cancellationToken);
            }

            return await ToDtoAsync(quote, cancellationToken);
        }
    }

    public async Task<PublicPdfFile> HandleAsync(GetPublicQuotePdfQuery request, CancellationToken cancellationToken)
    {
        var (quote, scope) = await access.ResolveAsync(request.Token, cancellationToken);
        using (scope)
        {
            if (quote.Status == QuoteStatus.Accepted)
            {
                var signed = await db.Signatures.AsNoTracking().Where(s => s.QuoteId == quote.Id).Select(s => s.SignedPdf).SingleOrDefaultAsync(cancellationToken);
                if (signed is not null)
                {
                    return new PublicPdfFile(signed, $"{quote.DisplayNumber}-v{quote.Version}-signed.pdf");
                }
            }

            var model = await QuotePdfModelFactory.BuildAsync(db, users, quote, cancellationToken);
            return new PublicPdfFile(renderer.Render(model), $"{quote.DisplayNumber}-v{quote.Version}.pdf");
        }
    }

    public async Task<PublicQuoteDto> HandleAsync(SignQuoteCommand request, CancellationToken cancellationToken)
    {
        var (quote, scope) = await access.ResolveAsync(request.Token, cancellationToken);
        using (scope)
        {
            if (quote.Status != QuoteStatus.Sent)
            {
                throw new BusinessRuleException("quote_not_open", quote.Status == QuoteStatus.Accepted
                    ? "This quote has already been accepted."
                    : "This quote can no longer be accepted.");
            }

            var input = request.Request;
            var now = clock.GetUtcNow();
            var company = quote.Company!;
            var consent = PublicQuoteRules.ConsentText(company.Name);
            byte[]? drawn = null;
            if (input.Method == SignatureMethod.Drawn && PublicQuoteRules.TryDecodePng(input.DrawnImageDataUrl, out var png))
            {
                drawn = png;
            }

            // 1. The exact document being accepted, and its fingerprint.
            var model = await QuotePdfModelFactory.BuildAsync(db, users, quote, cancellationToken);
            var acceptedPdf = renderer.Render(model);
            var documentHash = PublicQuoteRules.Sha256Hex(acceptedPdf);

            // 2. Contract number + signature evidence + signed PDF with certificate page.
            var contractNumber = (int)await sequences.NextAsync(Sequences.Contract, Sequences.ContractStart, cancellationToken);
            var signerName = input.SignerName.Trim();
            var signerEmail = input.SignerEmail.Trim().ToLowerInvariant();
            var typedName = input.Method == SignatureMethod.Typed ? input.TypedName!.Trim() : null;
            var certificate = new SignatureCertificate(
                quote.DisplayNumber, quote.Version, $"C-{contractNumber}", documentHash, signerName, signerEmail,
                input.Method.ToString(), typedName, drawn, now, Truncate(request.IpAddress, 64), Truncate(request.UserAgent, 512), consent);
            var signedPdf = renderer.Render(model with { Status = QuoteStatus.Accepted.ToString() }, certificate);

            var signature = new Signature
            {
                QuoteId = quote.Id,
                SignerName = signerName,
                SignerEmail = signerEmail,
                Method = input.Method,
                TypedName = typedName,
                DrawnImagePng = drawn,
                SignedAt = now,
                IpAddress = certificate.IpAddress,
                UserAgent = certificate.UserAgent,
                ConsentText = consent,
                AcceptedPdf = acceptedPdf,
                AcceptedPdfSha256 = documentHash,
                SignedPdf = signedPdf,
                SignedPdfSha256 = PublicQuoteRules.Sha256Hex(signedPdf),
            };
            db.Signatures.Add(signature);

            var start = DateOnly.FromDateTime(now.UtcDateTime);
            var contract = new Contract
            {
                Number = contractNumber,
                Title = quote.Title,
                DealId = quote.DealId,
                CompanyId = quote.CompanyId,
                ContactId = quote.ContactId,
                OwnerId = quote.OwnerId,
                QuoteId = quote.Id,
                SignatureId = signature.Id,
                StartDate = start,
                EndDate = Contract.EndFor(start, 12),
                TermMonths = 12,
                RenewalType = RenewalType.AutoRenew,
                NoticeDays = 30,
                Currency = quote.Currency,
                AnnualRecurringValue = quote.RecurringAnnualTotal,
                OneTimeValue = quote.OneTimeTotal,
                TotalValue = quote.Total,
                SignedAt = now,
                Terms = quote.Terms,
            };
            db.Contracts.Add(contract);

            // Subscription billed from the contract start; the next billing run issues the first invoice.
            var subscription = SubscriptionFactory.FromQuote(quote, contract,
                (int)await sequences.NextAsync(Sequences.Subscription, Sequences.DefaultStart, cancellationToken));
            db.Subscriptions.Add(subscription);
            db.SubscriptionChanges.Add(new SubscriptionChange
            {
                SubscriptionId = subscription.Id,
                Kind = SubscriptionChangeKind.Created,
                Description = $"Created from {quote.DisplayNumber} v{quote.Version} ({subscription.BillingCycle} billing)",
                EffectiveDate = start,
                ActorName = "System",
            });

            // 3. Quote accepted (link stays usable for 180 days to download the signed copy); deal won.
            quote.Status = QuoteStatus.Accepted;
            quote.AcceptedAt = now;
            quote.PublicTokenExpiresAt = now.AddDays(180);

            var deal = quote.Deal!;
            deal.Amount = quote.Total;
            Log(quote, $"{quote.DisplayNumber} v{quote.Version} accepted and signed by {signerName}",
                $"Signed {input.Method.ToString().ToLowerInvariant()} from {certificate.IpAddress ?? "unknown IP"}. Document SHA-256 {documentHash[..12]}…", "Customer");
            if (!deal.Stage.IsClosed())
            {
                var previous = deal.MoveTo(DealStage.ClosedWon, now);
                db.Activities.Add(ActivityFactory.System(currentUser, now, ActivityKind.StageChange,
                    $"Stage changed: {previous!.Value.Label()} → {DealStage.ClosedWon.Label()}", deal.CompanyId, dealId: deal.Id,
                    body: $"Quote {quote.DisplayNumber} accepted"));
            }

            Log(quote, $"Subscription {subscription.DisplayNumber} created", $"{subscription.BillingCycle} billing of {subscription.RecurringAmountPerCycle:N2} {subscription.Currency}; first invoice on the next billing run", "System");
            Log(quote, $"Contract {contract.DisplayNumber} created", $"{contract.StartDate:MMM d, yyyy} – {contract.EndDate:MMM d, yyyy}, auto-renews", "System");
            await db.SaveChangesAsync(cancellationToken);

            await NotifyAcceptedAsync(quote, contract, signerName, signerEmail, cancellationToken);
            await webhooks.PublishAsync(Domain.Integrations.WebhookEvents.QuoteAccepted, new
            {
                quoteId = quote.Id, number = quote.DisplayNumber, quote.Version, quote.DealId, quote.CompanyId, quote.Total, quote.Currency,
                acceptedAt = quote.AcceptedAt, contractId = contract.Id, contractNumber = contract.DisplayNumber, subscriptionId = subscription.Id,
            }, cancellationToken);
            return await ToDtoAsync(quote, cancellationToken);
        }
    }

    public async Task<PublicQuoteDto> HandleAsync(DeclineQuoteCommand request, CancellationToken cancellationToken)
    {
        var (quote, scope) = await access.ResolveAsync(request.Token, cancellationToken);
        using (scope)
        {
            if (quote.Status != QuoteStatus.Sent)
            {
                throw new BusinessRuleException("quote_not_open", "This quote can no longer be declined.");
            }

            quote.Status = QuoteStatus.Declined;
            quote.DeclinedAt = clock.GetUtcNow();
            quote.DeclineReason = request.Request.Reason.Trim();
            Log(quote, $"{quote.DisplayNumber} v{quote.Version} declined by the customer", $"Reason: {quote.DeclineReason}", "Customer");
            await db.SaveChangesAsync(cancellationToken);

            if (await OwnerAsync(quote, cancellationToken) is { } owner)
            {
                await email.SendAsync(new EmailMessage(owner.Email, owner.DisplayName,
                    $"{quote.DisplayNumber} declined by {quote.Company!.Name}",
                    $"<p>{System.Net.WebUtility.HtmlEncode(quote.Company.Name)} declined {quote.DisplayNumber} v{quote.Version}.</p><p><strong>Reason:</strong> {System.Net.WebUtility.HtmlEncode(quote.DeclineReason)}</p><p><a href=\"{urls.App($"/quotes/{quote.Id}")}\">Open the quote</a> to revise and resend.</p>",
                    $"{quote.Company.Name} declined {quote.DisplayNumber} v{quote.Version}.\nReason: {quote.DeclineReason}\n{urls.App($"/quotes/{quote.Id}")}"), cancellationToken);
            }

            return await ToDtoAsync(quote, cancellationToken);
        }
    }

    private async Task NotifyAcceptedAsync(Quote quote, Contract contract, string signerName, string signerEmail, CancellationToken ct)
    {
        var tenantName = await db.Tenants.Select(t => t.Name).FirstAsync(ct);
        if (await OwnerAsync(quote, ct) is { } owner)
        {
            await email.SendAsync(new EmailMessage(owner.Email, owner.DisplayName,
                $"🎉 {quote.DisplayNumber} accepted — contract {contract.DisplayNumber} created",
                $"<p>{System.Net.WebUtility.HtmlEncode(signerName)} ({System.Net.WebUtility.HtmlEncode(signerEmail)}) accepted and signed <strong>{quote.DisplayNumber} v{quote.Version}</strong> for {quote.Total:N2} {quote.Currency}.</p><p>Contract {contract.DisplayNumber} runs {contract.StartDate:MMM d, yyyy} – {contract.EndDate:MMM d, yyyy}.</p><p><a href=\"{urls.App($"/quotes/{quote.Id}")}\">Open the quote</a></p>",
                $"{signerName} accepted {quote.DisplayNumber} v{quote.Version}. Contract {contract.DisplayNumber}: {contract.StartDate:yyyy-MM-dd} – {contract.EndDate:yyyy-MM-dd}.\n{urls.App($"/quotes/{quote.Id}")}"), ct);
        }

        var link = urls.PublicQuote(quote.PublicToken!);
        await email.SendAsync(new EmailMessage(signerEmail, signerName,
            $"Signed: {quote.DisplayNumber} — {quote.Title}",
            $"<p>Hi {System.Net.WebUtility.HtmlEncode(signerName.Split(' ')[0])},</p><p>Thank you — you accepted {quote.DisplayNumber} with {System.Net.WebUtility.HtmlEncode(tenantName)}. Your signed copy, including the signature certificate, is available here for 180 days:</p><p><a href=\"{link}\">Download your signed quote</a></p>",
            $"Thank you — you accepted {quote.DisplayNumber} with {tenantName}.\nSigned copy: {link}"), ct);
    }

    private async Task<PublicQuoteDto> ToDtoAsync(Quote quote, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.Name, t.BrandPrimaryColor }).FirstAsync(ct);
        var owner = await OwnerAsync(quote, ct);
        PublicSignatureDto? signature = null;
        if (quote.Status == QuoteStatus.Accepted)
        {
            signature = await (
                    from s in db.Signatures.AsNoTracking()
                    where s.QuoteId == quote.Id
                    join c in db.Contracts on s.Id equals c.SignatureId into contracts
                    from c in contracts.DefaultIfEmpty()
                    select new PublicSignatureDto(s.SignerName, s.SignedAt, c == null ? "" : "C-" + c.Number, s.AcceptedPdfSha256))
                .FirstOrDefaultAsync(ct);
        }

        return new PublicQuoteDto(
            tenant.Name,
            quote.Template?.AccentColor ?? tenant.BrandPrimaryColor,
            quote.DisplayNumber,
            quote.Version,
            quote.Title,
            quote.Status,
            quote.ValidUntil,
            quote.Currency,
            quote.Company!.Name,
            quote.Contact is null ? null : $"{quote.Contact.FirstName} {quote.Contact.LastName}",
            quote.Contact?.Email,
            owner?.DisplayName,
            quote.Template?.HeaderText,
            quote.Lines.Select(l => new PublicQuoteLineDto(
                l.Name, l.Description, l.Sku, l.Quantity, l.Unit, l.ListUnitPrice, l.DiscountPercent, l.NetAmount,
                l.ProductType == ProductType.Recurring ? $"per {(l.BillingPeriod ?? BillingPeriod.Annual).Per()}" : "one-time")).ToList(),
            new QuoteTotalsDto(quote.ListTotal, quote.DiscountTotal, quote.RecurringAnnualTotal, quote.OneTimeTotal, quote.Total, quote.MaxDiscountPercent),
            quote.Terms,
            quote.Notes,
            quote.Template?.FooterText,
            PublicQuoteRules.ConsentText(quote.Company.Name),
            signature,
            quote.DeclinedAt);
    }

    private async Task<UserSummary?> OwnerAsync(Quote quote, CancellationToken ct) =>
        quote.OwnerId is { } id && (await users.GetManyAsync([id], ct)).TryGetValue(id, out var o) ? o : null;

    private void Log(Quote quote, string subject, string? body, string actorName) =>
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.System,
            Subject = subject,
            Body = body,
            CompanyId = quote.CompanyId,
            DealId = quote.DealId,
            ContactId = quote.ContactId,
            ActorName = actorName,
            OccurredAt = clock.GetUtcNow(),
        });

    private static string? Truncate(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Length <= max ? value : value[..max];
}
