using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Features.Integrations;
using OpenRevenue.Domain.Integrations;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Billing;

/// <summary>Customer emails and live UI pushes for billing events.</summary>
public sealed class BillingNotifier(IEmailSender email, IAppUrls urls, IAppDbContext db, IRealtimeNotifier realtime, IWebhookPublisher webhooks)
{
    /// <param name="announce">False when an existing invoice is only re-sent (no invoice.issued webhook).</param>
    public async Task InvoiceIssuedAsync(Invoice invoice, CancellationToken ct, bool announce = true)
    {
        if (announce)
        {
            await webhooks.PublishAsync(WebhookEvents.InvoiceIssued, new
            {
                invoiceId = invoice.Id, number = invoice.DisplayNumber, invoice.CompanyId, invoice.SubscriptionId, invoice.Total, invoice.AmountDue, invoice.Currency,
                issueDate = invoice.IssueDate, dueDate = invoice.DueDate, status = invoice.Status.ToString(),
            }, ct);
        }

        await realtime.PublishAsync(RealtimeEvents.InvoiceCreated, new { invoiceId = invoice.Id, number = invoice.DisplayNumber, invoice.CompanyId }, invoice.CompanyId, ct);
        var contact = invoice.Contact ?? (invoice.ContactId is { } id ? await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) : null);
        if (string.IsNullOrWhiteSpace(contact?.Email))
        {
            return;
        }

        var tenant = await db.Tenants.Select(t => t.Name).FirstAsync(ct);
        var link = urls.App($"/portal/invoices/{invoice.Id}");
        var sent = await email.SendAsync(new EmailMessage(contact.Email, $"{contact.FirstName} {contact.LastName}",
            $"Invoice {invoice.DisplayNumber} from {tenant} — {invoice.Total:N2} {invoice.Currency} due {invoice.DueDate:MMM d}",
            $"<p>Hi {Enc(contact.FirstName)},</p><p>Your invoice <strong>{invoice.DisplayNumber}</strong> for {invoice.Total:N2} {invoice.Currency} is ready{(invoice.PeriodStart is { } s ? $" for {s:MMM d} – {invoice.PeriodEnd:MMM d, yyyy}" : "")}. It is due on <strong>{invoice.DueDate:MMMM d, yyyy}</strong>.</p><p><a href=\"{link}\">View and pay online</a></p><p style=\"color:#64748b;font-size:12px\">Sent by OpenRevenue on behalf of {Enc(tenant)}.</p>",
            $"Invoice {invoice.DisplayNumber}: {invoice.Total:N2} {invoice.Currency}, due {invoice.DueDate:yyyy-MM-dd}.\nView and pay: {link}"), ct);
        if (sent)
        {
            invoice.SentAt = DateTimeOffset.UtcNow;
        }
    }

    public async Task PaymentReceivedAsync(Invoice invoice, Payment payment, CancellationToken ct)
    {
        var paymentData = new
        {
            paymentId = payment.Id, invoiceId = invoice.Id, invoiceNumber = invoice.DisplayNumber, invoice.CompanyId, payment.Amount, payment.Currency,
            method = payment.Method.ToString(), provider = payment.Provider.ToString(), invoiceStatus = invoice.Status.ToString(), amountDue = invoice.AmountDue,
        };
        await webhooks.PublishAsync(WebhookEvents.PaymentReceived, paymentData, ct);
        if (invoice.Status == InvoiceStatus.Paid)
        {
            await webhooks.PublishAsync(WebhookEvents.InvoicePaid, new { invoiceId = invoice.Id, number = invoice.DisplayNumber, invoice.CompanyId, invoice.Total, invoice.Currency, paidAt = invoice.PaidAt }, ct);
        }

        var eventName = invoice.Status == InvoiceStatus.Paid ? RealtimeEvents.InvoicePaid : RealtimeEvents.PaymentRecorded;
        await realtime.PublishAsync(eventName, new
        {
            invoiceId = invoice.Id,
            number = invoice.DisplayNumber,
            amount = payment.Amount,
            currency = payment.Currency,
            invoice.CompanyId,
            status = invoice.Status.ToString(),
        }, invoice.CompanyId, ct);

        var contact = invoice.ContactId is { } id ? await db.Contacts.AsNoTracking().SingleOrDefaultAsync(c => c.Id == id, ct) : null;
        if (payment.Provider == PaymentProvider.Manual || string.IsNullOrWhiteSpace(contact?.Email))
        {
            return;
        }

        var tenant = await db.Tenants.Select(t => t.Name).FirstAsync(ct);
        await email.SendAsync(new EmailMessage(contact.Email, $"{contact.FirstName} {contact.LastName}",
            $"Payment received for {invoice.DisplayNumber} — thank you",
            $"<p>Hi {Enc(contact.FirstName)},</p><p>We received your payment of <strong>{payment.Amount:N2} {payment.Currency}</strong> for invoice {invoice.DisplayNumber}. Remaining balance: {invoice.AmountDue:N2} {invoice.Currency}.</p><p><a href=\"{urls.App($"/portal/invoices/{invoice.Id}")}\">View your invoice</a></p><p style=\"color:#64748b;font-size:12px\">{Enc(tenant)} · receipt from OpenRevenue</p>",
            $"Payment of {payment.Amount:N2} {payment.Currency} received for {invoice.DisplayNumber}. Remaining: {invoice.AmountDue:N2}."), ct);
    }

    private static string Enc(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);
}

/// <summary>Creates (or reuses) a hosted checkout for an invoice's current balance.</summary>
public sealed class PaymentLinkService(IAppDbContext db, IPaymentGateway gateway, IAppUrls urls, ITenantContext tenantContext, TimeProvider clock)
{
    public async Task<PaymentLink> GetOrCreateAsync(Guid invoiceId, string createdBy, string successPath, CancellationToken ct)
    {
        var invoice = await db.Invoices.Include(i => i.Contact).SingleOrDefaultAsync(i => i.Id == invoiceId, ct)
                      ?? throw new NotFoundException("Invoice", invoiceId);
        if (invoice.AmountDue <= 0 || invoice.Status is InvoiceStatus.Void or InvoiceStatus.Draft)
        {
            throw new BusinessRuleException("nothing_to_pay", $"{invoice.DisplayNumber} has no balance to pay.");
        }

        var now = clock.GetUtcNow();
        var existing = await db.PaymentLinks
            .Where(l => l.InvoiceId == invoiceId && l.Status == PaymentLinkStatus.Active && l.ExpiresAt > now && l.Amount == invoice.AmountDue && l.Provider == gateway.Provider)
            .OrderByDescending(l => l.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (existing is not null)
        {
            return existing;
        }

        var token = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(24));
        var session = await gateway.CreateCheckoutAsync(new CheckoutRequest(
            invoice.Id, invoice.DisplayNumber, invoice.AmountDue, invoice.Currency, invoice.Contact?.Email, token,
            tenantContext.TenantId ?? invoice.TenantId,
            urls.App($"{successPath}{(successPath.Contains('?') ? '&' : '?')}paid={token}"),
            urls.App(successPath)), ct);

        var link = new PaymentLink
        {
            InvoiceId = invoice.Id,
            Provider = gateway.Provider,
            Token = token,
            Url = session.Url,
            ProviderSessionId = session.SessionId,
            Amount = invoice.AmountDue,
            Currency = invoice.Currency,
            ExpiresAt = now.AddHours(23), // Stripe Checkout sessions last at most 24h
            CreatedByName = createdBy,
        };
        db.PaymentLinks.Add(link);
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.System,
            Subject = $"Payment link created for {invoice.DisplayNumber}",
            Body = $"{link.Amount:N2} {link.Currency} via {gateway.Provider}",
            CompanyId = invoice.CompanyId,
            ActorName = createdBy,
            OccurredAt = now,
        });
        await db.SaveChangesAsync(ct);
        return link;
    }
}

/// <summary>
/// Records a successful hosted checkout exactly once (webhook retries, the success redirect and status polling
/// can all report the same payment). The tenant is resolved from the link token.
/// </summary>
public sealed class PaymentCompletion(IAppDbContext db, ITenantContext tenantContext, BillingNotifier notifier, TimeProvider clock)
{
    public async Task<bool> CompleteAsync(string linkToken, string providerReference, decimal amount, CancellationToken ct)
    {
        var match = await db.PaymentLinks.IgnoreQueryFilters()
            .Where(l => l.Token == linkToken && !l.IsDeleted)
            .Select(l => new { l.Id, l.TenantId })
            .SingleOrDefaultAsync(ct);
        if (match is null)
        {
            return false;
        }

        using var _ = tenantContext.UseTenant(match.TenantId);
        var link = await db.PaymentLinks.Include(l => l.Invoice).SingleAsync(l => l.Id == match.Id, ct);
        if (link.Status == PaymentLinkStatus.Completed || await db.Payments.AnyAsync(p => p.ProviderReference == providerReference, ct))
        {
            return false; // already recorded
        }

        var invoice = link.Invoice!;
        var now = clock.GetUtcNow();
        var applied = Math.Min(amount, invoice.AmountDue);
        if (applied <= 0)
        {
            link.Status = PaymentLinkStatus.Completed;
            link.CompletedAt = now;
            await db.SaveChangesAsync(ct);
            return false;
        }

        var payment = new Payment
        {
            InvoiceId = invoice.Id,
            CompanyId = invoice.CompanyId,
            Amount = applied,
            Currency = invoice.Currency,
            Method = PaymentMethod.Card,
            Provider = link.Provider,
            ProviderReference = providerReference,
            Reference = providerReference.Length > 40 ? providerReference[..40] : providerReference,
            ReceivedAt = now,
            RecordedByName = link.Provider == PaymentProvider.Stripe ? "Stripe" : "Test checkout",
        };
        db.Payments.Add(payment);
        invoice.ApplyPayment(applied, DateOnly.FromDateTime(now.UtcDateTime), now);
        link.Status = PaymentLinkStatus.Completed;
        link.CompletedAt = now;
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.System,
            Subject = $"Payment received for {invoice.DisplayNumber}",
            Body = $"{applied:N2} {invoice.Currency} by card ({link.Provider}). Balance {invoice.AmountDue:N2}.",
            CompanyId = invoice.CompanyId,
            ActorName = "Customer",
            OccurredAt = now,
        });
        await db.SaveChangesAsync(ct);
        await notifier.PaymentReceivedAsync(invoice, payment, ct);
        return true;
    }
}

public static class InvoicePdfModelFactory
{
    public static async Task<InvoicePdfModel> BuildAsync(IAppDbContext db, Invoice invoice, string? payUrl, CancellationToken ct)
    {
        var tenant = await db.Tenants.AsNoTracking().Select(t => new { t.Name, t.BrandPrimaryColor }).FirstAsync(ct);
        var template = await db.QuoteTemplates.AsNoTracking().Where(t => t.IsDefault).Select(t => t.FooterText).FirstOrDefaultAsync(ct);
        var company = invoice.Company!;
        var address = string.Join(", ", new[] { company.City, company.Region, company.Country }.Where(s => !string.IsNullOrWhiteSpace(s)));
        return new InvoicePdfModel(
            tenant.Name, tenant.BrandPrimaryColor, invoice.DisplayNumber, invoice.Status.ToString(), invoice.IssueDate, invoice.DueDate,
            invoice.Currency, company.Name, string.IsNullOrEmpty(address) ? null : address,
            invoice.Contact is null ? null : $"{invoice.Contact.FirstName} {invoice.Contact.LastName}", invoice.Contact?.Email,
            invoice.Subscription is null ? null : invoice.Subscription.DisplayNumber,
            invoice.Lines.OrderBy(l => l.SortOrder).Select(l => new InvoicePdfLine(
                l.Description, l.PeriodStart is { } s ? $"{s:MMM d} – {l.PeriodEnd:MMM d, yyyy}" : null, l.Quantity, l.UnitPrice, l.Amount)).ToList(),
            invoice.Subtotal, invoice.TaxName, invoice.TaxRatePercent, invoice.TaxInclusive, invoice.TaxTotal, invoice.Total,
            invoice.CreditApplied, invoice.AmountPaid, invoice.AmountDue, payUrl, template);
    }
}
