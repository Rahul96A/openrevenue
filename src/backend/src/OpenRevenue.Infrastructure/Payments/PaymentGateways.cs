using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Identity;
using Stripe;
using Stripe.Checkout;

namespace OpenRevenue.Infrastructure.Payments;

public sealed class StripeOptions
{
    public const string SectionName = "Stripe";

    /// <summary>Test-mode secret key (sk_test_…). Live keys are refused: this project only ever runs Stripe in test mode.</summary>
    public string? SecretKey { get; set; }

    /// <summary>Signing secret of the webhook endpoint (whsec_…), e.g. from `stripe listen`.</summary>
    public string? WebhookSecret { get; set; }

    public bool IsTestModeConfigured => SecretKey?.StartsWith("sk_test_", StringComparison.Ordinal) == true;

    public bool IsLiveKey => SecretKey?.StartsWith("sk_live_", StringComparison.Ordinal) == true
                             || SecretKey?.StartsWith("rk_live_", StringComparison.Ordinal) == true;
}

/// <summary>Stripe Checkout (test mode). Payment is recorded from the verified webhook or by polling the session.</summary>
internal sealed class StripePaymentGateway(IOptions<StripeOptions> options) : IPaymentGateway
{
    private readonly StripeClient _client = new(options.Value.SecretKey);

    public PaymentProvider Provider => PaymentProvider.Stripe;

    public async Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken)
    {
        var metadata = new Dictionary<string, string>
        {
            ["invoice_id"] = request.InvoiceId.ToString(),
            ["tenant_id"] = request.TenantId.ToString(),
            ["link_token"] = request.LinkToken,
        };
        var session = await new SessionService(_client).CreateAsync(new SessionCreateOptions
        {
            Mode = "payment",
            CustomerEmail = request.CustomerEmail,
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            ClientReferenceId = request.InvoiceId.ToString(),
            Metadata = metadata,
            PaymentIntentData = new SessionPaymentIntentDataOptions { Metadata = metadata, Description = $"Invoice {request.InvoiceNumber}" },
            LineItems =
            [
                new SessionLineItemOptions
                {
                    Quantity = 1,
                    PriceData = new SessionLineItemPriceDataOptions
                    {
                        Currency = request.Currency.ToLowerInvariant(),
                        UnitAmount = ToMinorUnits(request.Amount),
                        ProductData = new SessionLineItemPriceDataProductDataOptions { Name = $"Invoice {request.InvoiceNumber}" },
                    },
                },
            ],
        }, cancellationToken: cancellationToken);
        return new CheckoutSession(session.Id, session.Url);
    }

    public async Task<CheckoutStatus?> GetCheckoutStatusAsync(string sessionId, CancellationToken cancellationToken)
    {
        var session = await new SessionService(_client).GetAsync(sessionId, cancellationToken: cancellationToken);
        return new CheckoutStatus(session.PaymentStatus == "paid", (session.AmountTotal ?? 0) / 100m, session.PaymentIntentId ?? session.Id);
    }

    /// <summary>Two-decimal currencies only (USD, EUR, GBP…), which is all the demo uses.</summary>
    private static long ToMinorUnits(decimal amount) => (long)decimal.Round(amount * 100, 0, MidpointRounding.AwayFromZero);
}

/// <summary>
/// Used when no Stripe test key is configured: links point to OpenRevenue's own test checkout page, which accepts
/// Stripe's documented test cards and completes the payment through the same code path as the Stripe webhook.
/// </summary>
internal sealed class SimulatedPaymentGateway(IAppUrls urls) : IPaymentGateway
{
    public PaymentProvider Provider => PaymentProvider.Simulated;

    public Task<CheckoutSession> CreateCheckoutAsync(CheckoutRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new CheckoutSession($"sim_{request.LinkToken}", urls.App($"/pay/{request.LinkToken}")));

    public Task<CheckoutStatus?> GetCheckoutStatusAsync(string sessionId, CancellationToken cancellationToken) =>
        Task.FromResult<CheckoutStatus?>(null);
}

public sealed record StripeCheckoutCompleted(string LinkToken, string SessionId, decimal Amount);

/// <summary>Verifies Stripe webhook signatures and extracts completed Checkout payments.</summary>
public sealed class StripeWebhookParser(IOptions<StripeOptions> options, ILogger<StripeWebhookParser> logger)
{
    public bool IsConfigured => !string.IsNullOrWhiteSpace(options.Value.WebhookSecret);

    /// <returns>False when the signature is invalid; true with a null result for valid events we don't act on.</returns>
    public bool TryReadCheckout(string json, string? signatureHeader, out StripeCheckoutCompleted? completed)
    {
        completed = null;
        Event stripeEvent;
        try
        {
            stripeEvent = EventUtility.ConstructEvent(json, signatureHeader, options.Value.WebhookSecret, tolerance: 300, throwOnApiVersionMismatch: false);
        }
        catch (StripeException ex)
        {
            logger.LogWarning("Rejected Stripe webhook: {Message}", ex.Message);
            return false;
        }

        if (stripeEvent.Type is EventTypes.CheckoutSessionCompleted or EventTypes.CheckoutSessionAsyncPaymentSucceeded
            && stripeEvent.Data.Object is Session { PaymentStatus: "paid" } session
            && session.Metadata.TryGetValue("link_token", out var token))
        {
            completed = new StripeCheckoutCompleted(token, session.PaymentIntentId ?? session.Id, (session.AmountTotal ?? 0) / 100m);
        }

        return true;
    }
}

/// <summary>Live updates. Staff of a tenant share one group; each customer company has its own.</summary>
[Authorize]
public sealed class NotificationsHub : Hub
{
    public override async Task OnConnectedAsync()
    {
        var user = Context.User!;
        var tenantId = user.FindFirst(AppClaims.TenantId)?.Value;
        if (tenantId is null)
        {
            Context.Abort();
            return;
        }

        if (user.IsInRole(Roles.Customer))
        {
            if (user.FindFirst(AppClaims.CompanyId)?.Value is { } companyId)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, SignalRRealtimeNotifier.CompanyGroup(tenantId, companyId));
            }
        }
        else
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, SignalRRealtimeNotifier.StaffGroup(tenantId));
        }

        await base.OnConnectedAsync();
    }
}

internal sealed class SignalRRealtimeNotifier(IHubContext<NotificationsHub> hub, ITenantContext tenantContext, ILogger<SignalRRealtimeNotifier> logger) : IRealtimeNotifier
{
    public static string StaffGroup(string tenantId) => $"tenant:{tenantId}:staff";
    public static string CompanyGroup(string tenantId, string companyId) => $"tenant:{tenantId}:company:{companyId}";

    public async Task PublishAsync(string eventName, object payload, Guid? companyId, CancellationToken cancellationToken)
    {
        if (tenantContext.TenantId is not { } tenantId)
        {
            return;
        }

        try
        {
            var tenant = tenantId.ToString();
            await hub.Clients.Group(StaffGroup(tenant)).SendAsync(eventName, payload, cancellationToken);
            if (companyId is { } company)
            {
                await hub.Clients.Group(CompanyGroup(tenant, company.ToString())).SendAsync(eventName, payload, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Realtime publish of {Event} failed", eventName); // never fail the business operation
        }
    }
}
