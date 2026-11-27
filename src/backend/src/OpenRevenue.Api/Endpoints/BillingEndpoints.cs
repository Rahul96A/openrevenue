using Microsoft.AspNetCore.Http.HttpResults;
using OpenRevenue.Api.Hosting;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Application.Features.Auth;
using OpenRevenue.Application.Features.Billing;
using OpenRevenue.Application.Features.Portal;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Identity;
using OpenRevenue.Infrastructure.Payments;

namespace OpenRevenue.Api.Endpoints;

public static class BillingEndpoints
{
    public static IEndpointRouteBuilder MapBillingEndpoints(this IEndpointRouteBuilder app)
    {
        var invoices = app.MapGroup("/api/invoices").WithTags("Invoices").RequireAuthorization(Policies.Staff);

        invoices.MapGet("/", async Task<Ok<PagedResult<InvoiceSummaryDto>>> (
                    string? search, InvoiceStatus? status, Guid? companyId, bool? openOnly, int? page, int? pageSize, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListInvoicesQuery(search, status, companyId, openOnly ?? false, page, pageSize), ct)))
            .WithName("ListInvoices");

        invoices.MapGet("/summary", async Task<Ok<BillingSummaryDto>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetBillingSummaryQuery(), ct)))
            .WithName("GetBillingSummary").WithSummary("Billing KPIs and receivables aging");

        invoices.MapGet("/{id:guid}", async Task<Ok<InvoiceDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetInvoiceQuery(id), ct)))
            .WithName("GetInvoice").ProducesProblem(404);

        invoices.MapGet("/{id:guid}/pdf", async Task<FileContentHttpResult> (Guid id, ISender s, CancellationToken ct) =>
            {
                var file = await s.SendAsync(new GetInvoicePdfQuery(id), ct);
                return TypedResults.File(file.Content, "application/pdf", file.FileName);
            })
            .WithName("GetInvoicePdf").ProducesProblem(404);

        invoices.MapPost("/{id:guid}/payments", async Task<Ok<InvoiceDetailDto>> (Guid id, RecordPaymentRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new RecordPaymentCommand(id, request), ct)))
            .RequireAuthorization(Policies.Finance).WithName("RecordInvoicePayment").WithSummary("Record a manual payment (bank transfer, ACH, check…)")
            .ProducesValidationProblem().ProducesProblem(422);

        invoices.MapPost("/{id:guid}/credit-notes", async Task<Ok<InvoiceDetailDto>> (Guid id, CreditNoteRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new IssueCreditNoteCommand(id, request), ct)))
            .RequireAuthorization(Policies.Finance).WithName("IssueCreditNote").ProducesValidationProblem().ProducesProblem(422);

        invoices.MapPost("/{id:guid}/void", async Task<Ok<InvoiceDetailDto>> (Guid id, VoidInvoiceRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new VoidInvoiceCommand(id, request), ct)))
            .RequireAuthorization(Policies.Finance).WithName("VoidInvoice").ProducesValidationProblem().ProducesProblem(422);

        invoices.MapPost("/{id:guid}/payment-links", async Task<Ok<PaymentLinkDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new CreatePaymentLinkCommand(id), ct)))
            .RequireAuthorization(Policies.Finance).WithName("CreatePaymentLink")
            .WithSummary("Create (or reuse) a card payment link: Stripe test mode, or the built-in test checkout").ProducesProblem(422);

        invoices.MapPost("/{id:guid}/send", async Task<Ok<InvoiceDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SendInvoiceCommand(id), ct)))
            .RequireAuthorization(Policies.Finance).WithName("SendInvoice").WithSummary("Email the invoice with a portal link").ProducesProblem(422);

        app.MapPost("/api/admin/jobs/billing/run", async Task<Ok<BillingRunSummary>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new RunBillingCommand(), ct)))
            .RequireAuthorization(Policies.Finance).WithTags("Admin").WithName("RunBilling")
            .WithSummary("Run the daily billing job now for this workspace (invoice due subscriptions, apply cancellations, mark overdue)");

        var subscriptions = app.MapGroup("/api/subscriptions").WithTags("Subscriptions").RequireAuthorization(Policies.Staff);

        subscriptions.MapGet("/", async Task<Ok<PagedResult<SubscriptionSummaryDto>>> (
                    string? search, SubscriptionStatus? status, Guid? companyId, int? page, int? pageSize, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListSubscriptionsQuery(search, status, companyId, page, pageSize), ct)))
            .WithName("ListSubscriptions");

        subscriptions.MapGet("/{id:guid}", async Task<Ok<SubscriptionDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetSubscriptionQuery(id), ct)))
            .WithName("GetSubscription").ProducesProblem(404);

        subscriptions.MapPost("/{id:guid}/changes/preview", async Task<Ok<ProrationPreviewDto>> (Guid id, ChangeQuantityRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new PreviewSubscriptionChangeQuery(id, request), ct)))
            .WithName("PreviewSubscriptionChange").WithSummary("Proration preview for a mid-term quantity change")
            .ProducesValidationProblem().ProducesProblem(422);

        subscriptions.MapPost("/{id:guid}/changes", async Task<Ok<SubscriptionDetailDto>> (Guid id, ChangeQuantityRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ChangeSubscriptionQuantityCommand(id, request), ct)))
            .WithName("ChangeSubscriptionQuantity").WithSummary("Upgrade (proration invoice now) or downgrade (credit on the next invoice)")
            .ProducesValidationProblem().ProducesProblem(422);

        subscriptions.MapPost("/{id:guid}/cancel", async Task<Ok<SubscriptionDetailDto>> (Guid id, CancelSubscriptionRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new CancelSubscriptionCommand(id, request), ct)))
            .WithName("CancelSubscription").WithSummary("Cancel at the end of the paid period").ProducesValidationProblem().ProducesProblem(422);

        subscriptions.MapPost("/{id:guid}/reactivate", async Task<Ok<SubscriptionDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ReactivateSubscriptionCommand(id), ct)))
            .WithName("ReactivateSubscription").ProducesProblem(422);

        var taxRules = app.MapGroup("/api/tax-rules").WithTags("Tax rules").RequireAuthorization(Policies.Staff);

        taxRules.MapGet("/", async Task<Ok<IReadOnlyList<TaxRuleDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListTaxRulesQuery(), ct)))
            .WithName("ListTaxRules");

        taxRules.MapPost("/", async Task<Ok<TaxRuleDto>> (TaxRuleInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new CreateTaxRuleCommand(input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("CreateTaxRule").ProducesValidationProblem().ProducesProblem(422);

        taxRules.MapPut("/{id:guid}", async Task<Ok<TaxRuleDto>> (Guid id, TaxRuleInput input, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new UpdateTaxRuleCommand(id, input), ct)))
            .RequireAuthorization(Policies.Finance).WithName("UpdateTaxRule").ProducesValidationProblem().ProducesProblem(404);

        taxRules.MapDelete("/{id:guid}", async Task<NoContent> (Guid id, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(new DeleteTaxRuleCommand(id), ct);
                return TypedResults.NoContent();
            })
            .RequireAuthorization(Policies.Finance).WithName("DeleteTaxRule").ProducesProblem(404);

        return app;
    }

    /// <summary>Customer portal: everything is scoped to the signed-in customer's company.</summary>
    public static IEndpointRouteBuilder MapPortalEndpoints(this IEndpointRouteBuilder app)
    {
        var portal = app.MapGroup("/api/portal").WithTags("Portal").RequireAuthorization(Policies.Customer);

        portal.MapGet("/summary", async Task<Ok<PortalSummaryDto>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetPortalSummaryQuery(), ct)))
            .WithName("GetPortalSummary");

        portal.MapGet("/invoices", async Task<Ok<IReadOnlyList<InvoiceSummaryDto>>> (ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new ListPortalInvoicesQuery(), ct)))
            .WithName("ListPortalInvoices");

        portal.MapGet("/invoices/{id:guid}", async Task<Ok<InvoiceDetailDto>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetPortalInvoiceQuery(id), ct)))
            .WithName("GetPortalInvoice").ProducesProblem(404);

        portal.MapGet("/invoices/{id:guid}/pdf", async Task<FileContentHttpResult> (Guid id, ICurrentUser user, ISender s, CancellationToken ct) =>
            {
                var companyId = user.CompanyId ?? throw new ForbiddenException("Your account isn't linked to a company.");
                var file = await s.SendAsync(new GetInvoicePdfQuery(id, companyId), ct);
                return TypedResults.File(file.Content, "application/pdf", file.FileName);
            })
            .WithName("GetPortalInvoicePdf").ProducesProblem(404);

        portal.MapPost("/invoices/{id:guid}/pay", async Task<Ok<PortalPayResponse>> (Guid id, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new PayPortalInvoiceCommand(id), ct)))
            .WithName("PayPortalInvoice").WithSummary("Start a card payment; returns the checkout URL").ProducesProblem(422);

        var auth = app.MapGroup("/api/auth").WithTags("Auth").AllowAnonymous().RequireRateLimiting(ApiServiceCollectionExtensions.AuthRateLimit);

        auth.MapPost("/magic-link", async Task<Accepted> (RequestMagicLinkCommand command, ISender s, CancellationToken ct) =>
            {
                await s.SendAsync(command, ct); // always 202, so the endpoint can't be used to discover accounts
                return TypedResults.Accepted((string?)null);
            })
            .WithName("RequestMagicLink").WithSummary("Email a one-time portal sign-in link (customer accounts)").ProducesValidationProblem();

        auth.MapPost("/magic-link/verify", async Task<Ok<AuthResponse>> (RedeemMagicLinkCommand command, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(command, ct)))
            .WithName("VerifyMagicLink").WithSummary("Exchange a magic-link token for an access token").ProducesValidationProblem().ProducesProblem(401);

        return app;
    }

    /// <summary>Anonymous payment endpoints: the unguessable link token is the credential.</summary>
    public static IEndpointRouteBuilder MapPublicPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var pay = app.MapGroup("/api/public/pay/{token}").WithTags("Public payment").AllowAnonymous()
            .RequireRateLimiting(ApiServiceCollectionExtensions.PublicRateLimit);

        pay.MapGet("/", async Task<Ok<PublicPaymentDto>> (string token, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new GetPublicPaymentQuery(token), ct)))
            .WithName("GetPublicPayment").ProducesProblem(404).ProducesProblem(410);

        pay.MapPost("/simulate", async Task<Ok<PublicPaymentDto>> (string token, SimulatePaymentRequest request, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SimulatePaymentCommand(token, request), ct)))
            .WithName("SimulatePayment").WithSummary("Built-in test checkout: accepts Stripe's documented test card numbers only")
            .ProducesValidationProblem().ProducesProblem(410).ProducesProblem(422);

        pay.MapPost("/status", async Task<Ok<PublicPaymentDto>> (string token, ISender s, CancellationToken ct) =>
                TypedResults.Ok(await s.SendAsync(new SyncPaymentStatusCommand(token), ct)))
            .WithName("SyncPaymentStatus").WithSummary("After Stripe Checkout returns: confirm the session status (webhook fallback)")
            .ProducesProblem(410);

        // Stripe webhook: verified by signature, never by the caller's identity.
        app.MapPost("/api/webhooks/stripe", async Task<Results<Ok, BadRequest, NotFound>> (
                HttpRequest request, StripeWebhookParser parser, ISender s, CancellationToken ct) =>
            {
                if (!parser.IsConfigured)
                {
                    return TypedResults.NotFound();
                }

                using var reader = new StreamReader(request.Body);
                var json = await reader.ReadToEndAsync(ct);
                if (!parser.TryReadCheckout(json, request.Headers["Stripe-Signature"], out var completed))
                {
                    return TypedResults.BadRequest();
                }

                if (completed is not null)
                {
                    await s.SendAsync(new CompleteStripeCheckoutCommand(completed.LinkToken, completed.SessionId, completed.Amount), ct);
                }

                return TypedResults.Ok();
            })
            .AllowAnonymous().WithTags("Webhooks").WithName("StripeWebhook").ExcludeFromDescription();

        app.MapHub<NotificationsHub>("/hubs/notifications");
        return app;
    }
}
