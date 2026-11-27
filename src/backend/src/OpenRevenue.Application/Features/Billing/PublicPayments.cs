using FluentValidation;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Billing;

namespace OpenRevenue.Application.Features.Billing;

public sealed record GetPublicPaymentQuery(string Token) : IRequest<PublicPaymentDto>;

/// <summary>Simulated test checkout (only when Stripe isn't configured): Stripe's test cards behave as in Stripe.</summary>
public sealed record SimulatePaymentCommand(string Token, SimulatePaymentRequest Request) : IRequest<PublicPaymentDto>;

/// <summary>Asks Stripe whether the checkout was paid — a fallback when webhooks aren't forwarded to localhost.</summary>
public sealed record SyncPaymentStatusCommand(string Token) : IRequest<PublicPaymentDto>;

/// <summary>Raised by the verified Stripe webhook for a completed Checkout session.</summary>
public sealed record CompleteStripeCheckoutCommand(string Token, string SessionId, decimal Amount) : IRequest<bool>;

public sealed class SimulatePaymentCommandValidator : AbstractValidator<SimulatePaymentCommand>
{
    public SimulatePaymentCommandValidator()
    {
        RuleFor(x => x.Request.CardNumber).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Request.NameOnCard).MaximumLength(200);
    }
}

internal sealed class PublicPaymentHandlers(
    IAppDbContext db, ITenantContext tenantContext, IPaymentGateway gateway, PaymentCompletion completion, TimeProvider clock) :
    IRequestHandler<GetPublicPaymentQuery, PublicPaymentDto>,
    IRequestHandler<SimulatePaymentCommand, PublicPaymentDto>,
    IRequestHandler<SyncPaymentStatusCommand, PublicPaymentDto>,
    IRequestHandler<CompleteStripeCheckoutCommand, bool>
{
    public const string SuccessCard = "4242424242424242";
    public const string DeclineCard = "4000000000000002";

    public async Task<PublicPaymentDto> HandleAsync(GetPublicPaymentQuery request, CancellationToken cancellationToken) =>
        await WithLinkAsync(request.Token, link => ToDtoAsync(link, cancellationToken), cancellationToken);

    public async Task<PublicPaymentDto> HandleAsync(SimulatePaymentCommand request, CancellationToken cancellationToken)
    {
        var (provider, amount, status) = await WithLinkAsync(request.Token,
            link => Task.FromResult((link.Provider, link.Amount, link.Status)), cancellationToken);
        if (provider != PaymentProvider.Simulated)
        {
            throw new BusinessRuleException("not_simulated", "This payment link uses Stripe Checkout.");
        }

        if (status == PaymentLinkStatus.Active)
        {
            var card = new string(request.Request.CardNumber.Where(char.IsDigit).ToArray());
            if (card == DeclineCard)
            {
                throw new BusinessRuleException("card_declined", "Your card was declined (Stripe test card 4000 0000 0000 0002).");
            }

            if (card != SuccessCard)
            {
                throw new BusinessRuleException("test_card_required", "Use the Stripe test card 4242 4242 4242 4242 — this checkout never charges real cards.");
            }

            await completion.CompleteAsync(request.Token, $"sim_{Guid.NewGuid():N}", amount, cancellationToken);
        }

        return await HandleAsync(new GetPublicPaymentQuery(request.Token), cancellationToken);
    }

    public async Task<PublicPaymentDto> HandleAsync(SyncPaymentStatusCommand request, CancellationToken cancellationToken)
    {
        var (provider, sessionId, status) = await WithLinkAsync(request.Token,
            link => Task.FromResult((link.Provider, link.ProviderSessionId, link.Status)), cancellationToken);
        if (provider == PaymentProvider.Stripe && status == PaymentLinkStatus.Active && sessionId is not null
            && await gateway.GetCheckoutStatusAsync(sessionId, cancellationToken) is { Paid: true } paid)
        {
            await completion.CompleteAsync(request.Token, paid.PaymentReference ?? sessionId, paid.AmountPaid, cancellationToken);
        }

        return await HandleAsync(new GetPublicPaymentQuery(request.Token), cancellationToken);
    }

    public Task<bool> HandleAsync(CompleteStripeCheckoutCommand request, CancellationToken cancellationToken) =>
        completion.CompleteAsync(request.Token, request.SessionId, request.Amount, cancellationToken);

    /// <summary>Resolves the link by its token across tenants, then runs <paramref name="work"/> in that tenant.</summary>
    private async Task<T> WithLinkAsync<T>(string token, Func<PaymentLink, Task<T>> work, CancellationToken ct)
    {
        if (token.Length is < 16 or > 64)
        {
            throw new GoneException("This payment link is invalid.");
        }

        var match = await db.PaymentLinks.IgnoreQueryFilters()
                        .Where(l => l.Token == token && !l.IsDeleted)
                        .Select(l => new { l.Id, l.TenantId })
                        .SingleOrDefaultAsync(ct)
                    ?? throw new GoneException("This payment link is invalid.");

        using var _ = tenantContext.UseTenant(match.TenantId);
        var link = await db.PaymentLinks.Include(l => l.Invoice).ThenInclude(i => i!.Company).SingleAsync(l => l.Id == match.Id, ct);
        if (link.Status == PaymentLinkStatus.Active && link.ExpiresAt < clock.GetUtcNow())
        {
            link.Status = PaymentLinkStatus.Expired;
            await db.SaveChangesAsync(ct);
        }

        return await work(link);
    }

    private async Task<PublicPaymentDto> ToDtoAsync(PaymentLink link, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.Name, t.BrandPrimaryColor }).FirstAsync(ct);
        var invoice = link.Invoice!;
        return new PublicPaymentDto(
            tenant.Name, tenant.BrandPrimaryColor, invoice.DisplayNumber, invoice.Company!.Name, link.Amount, link.Currency,
            link.Status, link.Provider, invoice.Status, invoice.PaidAt,
            link.Provider == PaymentProvider.Stripe && link.Status == PaymentLinkStatus.Active ? link.Url : null);
    }
}
