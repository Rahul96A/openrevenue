using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Auth;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Cpq;

namespace OpenRevenue.Application.Features.Portal;

public sealed record PortalSubscriptionDto(
    Guid Id, int Number, SubscriptionStatus Status, BillingCycle BillingCycle, string Currency, decimal AmountPerCycle,
    DateOnly NextBillingDate, DateOnly? CurrentPeriodEnd, bool CancelAtPeriodEnd, IReadOnlyList<string> Items);

public sealed record PortalQuoteDto(Guid Id, int Number, int Version, string Title, QuoteStatus Status, decimal Total, string Currency, DateOnly ValidUntil, string? PublicUrl);

public sealed record PortalSummaryDto(
    string CompanyName,
    string TenantName,
    string Currency,
    decimal OpenBalance,
    decimal OverdueBalance,
    int OpenInvoiceCount,
    IReadOnlyList<PortalSubscriptionDto> Subscriptions,
    IReadOnlyList<InvoiceSummaryDto> RecentInvoices,
    IReadOnlyList<PortalQuoteDto> Quotes);

public sealed record PortalPayResponse(string Url, PaymentProvider Provider);

public sealed record GetPortalSummaryQuery : IRequest<PortalSummaryDto>;
public sealed record ListPortalInvoicesQuery : IRequest<IReadOnlyList<InvoiceSummaryDto>>;
public sealed record GetPortalInvoiceQuery(Guid Id) : IRequest<InvoiceDetailDto>;
public sealed record PayPortalInvoiceCommand(Guid Id) : IRequest<PortalPayResponse>;

public sealed record RequestMagicLinkCommand(string Email) : IRequest<bool>;
public sealed record RedeemMagicLinkCommand(string Email, string Token) : IRequest<AuthResponse>;

public sealed class RequestMagicLinkCommandValidator : AbstractValidator<RequestMagicLinkCommand>
{
    public RequestMagicLinkCommandValidator() => RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
}

public sealed class RedeemMagicLinkCommandValidator : AbstractValidator<RedeemMagicLinkCommand>
{
    public RedeemMagicLinkCommandValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress();
        RuleFor(x => x.Token).NotEmpty().MaximumLength(1000);
    }
}

/// <summary>Customer portal: everything is scoped to the signed-in customer's company.</summary>
internal sealed class PortalHandlers(
    IAppDbContext db, ICurrentUser user, InvoiceReader reader, PaymentLinkService links, IAppUrls urls, TimeProvider clock) :
    IRequestHandler<GetPortalSummaryQuery, PortalSummaryDto>,
    IRequestHandler<ListPortalInvoicesQuery, IReadOnlyList<InvoiceSummaryDto>>,
    IRequestHandler<GetPortalInvoiceQuery, InvoiceDetailDto>,
    IRequestHandler<PayPortalInvoiceCommand, PortalPayResponse>
{
    private Guid CompanyId => user.CompanyId ?? throw new ForbiddenException("Your account isn't linked to a customer company.");
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public async Task<PortalSummaryDto> HandleAsync(GetPortalSummaryQuery request, CancellationToken cancellationToken)
    {
        var companyId = CompanyId;
        var company = await db.Companies.AsNoTracking().Where(c => c.Id == companyId).Select(c => c.Name).SingleOrDefaultAsync(cancellationToken)
                      ?? throw new NotFoundException("Company", companyId);
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.Name, t.DefaultCurrency }).FirstAsync(cancellationToken);
        var today = Today;

        var invoices = (await InvoiceReader.Rows(db.Invoices.AsNoTracking().Where(i => i.CompanyId == companyId && i.Status != InvoiceStatus.Draft)
                .OrderByDescending(i => i.IssueDate)).ToListAsync(cancellationToken))
            .Select(r => InvoiceReader.ToDto(r, today)).ToList();
        var open = invoices.Where(i => i.AmountDue > 0 && i.Status != InvoiceStatus.Void).ToList();

        var subscriptions = await db.Subscriptions.AsNoTracking().Include(s => s.Items)
            .Where(s => s.CompanyId == companyId && s.Status != SubscriptionStatus.Canceled)
            .ToListAsync(cancellationToken);

        var quotes = await db.Quotes.AsNoTracking()
            .Where(q => q.CompanyId == companyId && (q.Status == QuoteStatus.Sent || q.Status == QuoteStatus.Accepted))
            .OrderByDescending(q => q.SentAt)
            .Select(q => new { q.Id, q.Number, q.Version, q.Title, q.Status, q.Total, q.Currency, q.ValidUntil, q.PublicToken })
            .Take(10)
            .ToListAsync(cancellationToken);

        return new PortalSummaryDto(
            company,
            tenant.Name,
            invoices.FirstOrDefault()?.Currency ?? tenant.DefaultCurrency,
            open.Sum(i => i.AmountDue),
            open.Where(i => i.DaysOverdue > 0).Sum(i => i.AmountDue),
            open.Count,
            subscriptions.Select(s => new PortalSubscriptionDto(
                s.Id, s.Number, s.Status, s.BillingCycle, s.Currency, s.RecurringAmountPerCycle, s.NextBillingDate, s.CurrentPeriodEnd, s.CancelAtPeriodEnd,
                s.Items.Where(i => i.IsRecurring).OrderBy(i => i.Name).Select(i => $"{i.Quantity} × {i.Name}").ToList())).ToList(),
            invoices.Take(5).ToList(),
            quotes.Select(q => new PortalQuoteDto(q.Id, q.Number, q.Version, q.Title, q.Status, q.Total, q.Currency, q.ValidUntil,
                q.PublicToken is null ? null : urls.PublicQuote(q.PublicToken))).ToList());
    }

    public async Task<IReadOnlyList<InvoiceSummaryDto>> HandleAsync(ListPortalInvoicesQuery request, CancellationToken cancellationToken)
    {
        var companyId = CompanyId;
        var today = Today;
        return (await InvoiceReader.Rows(db.Invoices.AsNoTracking().Where(i => i.CompanyId == companyId && i.Status != InvoiceStatus.Draft)
                .OrderByDescending(i => i.IssueDate)).ToListAsync(cancellationToken))
            .Select(r => InvoiceReader.ToDto(r, today)).ToList();
    }

    public Task<InvoiceDetailDto> HandleAsync(GetPortalInvoiceQuery request, CancellationToken cancellationToken) =>
        reader.GetAsync(request.Id, CompanyId, cancellationToken);

    public async Task<PortalPayResponse> HandleAsync(PayPortalInvoiceCommand request, CancellationToken cancellationToken)
    {
        var companyId = CompanyId;
        if (!await db.Invoices.AnyAsync(i => i.Id == request.Id && i.CompanyId == companyId, cancellationToken))
        {
            throw new NotFoundException("Invoice", request.Id);
        }

        var link = await links.GetOrCreateAsync(request.Id, user.DisplayName ?? "Customer", $"/portal/invoices/{request.Id}", cancellationToken);
        return new PortalPayResponse(link.Url, link.Provider);
    }
}

internal sealed class MagicLinkHandlers(IIdentityService identity, ITokenService tokens, IEmailSender email, IAppUrls urls, IAppDbContext db) :
    IRequestHandler<RequestMagicLinkCommand, bool>,
    IRequestHandler<RedeemMagicLinkCommand, AuthResponse>
{
    public async Task<bool> HandleAsync(RequestMagicLinkCommand request, CancellationToken cancellationToken)
    {
        // Always "succeeds" so the endpoint never reveals which emails have portal access.
        if (await identity.CreateMagicLinkTokenAsync(request.Email.Trim(), cancellationToken) is not { } issued)
        {
            return true;
        }

        var tenantName = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == issued.User.TenantId).Select(t => t.Name).FirstAsync(cancellationToken);
        var link = urls.App($"/portal/sign-in?email={Uri.EscapeDataString(issued.User.Email)}&token={Uri.EscapeDataString(issued.Token)}");
        await email.SendAsync(new EmailMessage(issued.User.Email, issued.User.DisplayName,
            $"Your sign-in link for {tenantName}",
            $"<p>Hi {System.Net.WebUtility.HtmlEncode(issued.User.DisplayName.Split(' ')[0])},</p><p><a href=\"{link}\">Sign in to the {System.Net.WebUtility.HtmlEncode(tenantName)} customer portal</a></p><p style=\"color:#64748b;font-size:12px\">This link works once and expires in 15 minutes. If you didn't ask for it, you can ignore this email.</p>",
            $"Sign in to the {tenantName} customer portal (works once, expires in 15 minutes):\n{link}"), cancellationToken);
        return true;
    }

    public async Task<AuthResponse> HandleAsync(RedeemMagicLinkCommand request, CancellationToken cancellationToken)
    {
        var user = await identity.RedeemMagicLinkTokenAsync(request.Email.Trim(), request.Token, cancellationToken)
                   ?? throw new UnauthorizedException("This sign-in link is invalid or has expired. Request a new one.");
        var tenantName = await db.Tenants.IgnoreQueryFilters().Where(t => t.Id == user.TenantId).Select(t => t.Name).FirstAsync(cancellationToken);
        var token = tokens.CreateAccessToken(user);
        return new AuthResponse(token.Token, token.ExpiresAt, new UserDto(user.Id, user.Email, user.DisplayName, user.TenantId, tenantName, user.Roles));
    }
}
