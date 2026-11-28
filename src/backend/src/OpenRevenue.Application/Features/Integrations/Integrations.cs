using System.Security.Cryptography;
using System.Text.Json;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Application.Common.Messaging;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Integrations;

namespace OpenRevenue.Application.Features.Integrations;

// ---- Abstractions ---------------------------------------------------------------------------------------------

/// <summary>One line of the accounting journal (double-entry friendly, one row per account movement).</summary>
public sealed record JournalEntry(DateOnly Date, string Type, string Number, string Customer, string Account, string Description, decimal Amount, string Currency, string? Reference);

public sealed record AccountingExport(string FileName, string ContentType, byte[] Content, int Entries);

/// <summary>
/// Pushes the journal to an accounting system. The CSV implementation produces a file any ledger can import;
/// QuickBooks and Xero are stubs with the same interface, ready for an OAuth connector.
/// </summary>
public interface IAccountingSync
{
    string Provider { get; }
    string DisplayName { get; }
    bool IsConfigured { get; }

    Task<AccountingExport> ExportAsync(IReadOnlyList<JournalEntry> entries, DateOnly from, DateOnly to, CancellationToken ct);
}

public sealed record WebhookSendResult(bool Success, int? StatusCode, string? Error);

/// <summary>Sends one signed webhook request (HTTPS, private networks blocked unless allowed by configuration).</summary>
public interface IWebhookSender
{
    Task<WebhookSendResult> SendAsync(string url, string secret, string eventType, Guid deliveryId, string payloadJson, CancellationToken ct);
}

/// <summary>Encrypts secrets at rest (ASP.NET Core Data Protection).</summary>
public interface ISecretProtector
{
    string Protect(string plaintext);
    string Unprotect(string protectedText);
}

/// <summary>Asks the background job server to deliver queued webhooks soon (no-op when jobs are disabled).</summary>
public interface IWebhookDispatchTrigger
{
    void Trigger();
}

public interface IWebhookPublisher
{
    /// <summary>Queues <paramref name="eventType"/> for every active endpoint subscribed to it. Never throws.</summary>
    Task PublishAsync(string eventType, object data, CancellationToken ct);
}

// ---- Accounting --------------------------------------------------------------------------------------------------

/// <summary>Builds the journal for a period from invoices, payments and credit notes (workspace currency or not).</summary>
public sealed class AccountingJournal(IAppDbContext db)
{
    public const string Receivable = "Accounts receivable";

    public async Task<IReadOnlyList<JournalEntry>> BuildAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var fromTs = new DateTimeOffset(from.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var toTs = new DateTimeOffset(to.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.Zero);
        var entries = new List<JournalEntry>();

        var invoices = await db.Invoices.AsNoTracking()
            .Where(i => i.IssueDate >= from && i.IssueDate <= to && i.Status != InvoiceStatus.Draft && i.Status != InvoiceStatus.Void)
            .Select(i => new { i.Number, i.IssueDate, Customer = i.Company!.Name, i.Currency, i.Total, i.TaxTotal, i.TaxName, i.TaxInclusive, Lines = i.Lines.Select(l => new { l.Kind, l.Description, l.Amount }).ToList() })
            .OrderBy(i => i.IssueDate).ThenBy(i => i.Number)
            .ToListAsync(ct);
        foreach (var i in invoices)
        {
            var number = $"INV-{i.Number}";
            var netShare = i.Total == 0 ? 0 : (i.Total - i.TaxTotal) / i.Total;
            entries.Add(new JournalEntry(i.IssueDate, "Invoice", number, i.Customer, Receivable, $"Invoice {number}", i.Total, i.Currency, null));
            foreach (var line in i.Lines)
            {
                // Inclusive tax: the line amounts contain tax, so post their net share.
                var amount = i.TaxInclusive ? decimal.Round(line.Amount * netShare, 2) : line.Amount;
                entries.Add(new JournalEntry(i.IssueDate, "Invoice", number, i.Customer, RevenueAccount(line.Kind), line.Description, -amount, i.Currency, null));
            }

            if (i.TaxTotal != 0)
            {
                entries.Add(new JournalEntry(i.IssueDate, "Invoice", number, i.Customer, "Sales tax payable", i.TaxName ?? "Tax", -i.TaxTotal, i.Currency, null));
            }
        }

        var payments = await db.Payments.AsNoTracking()
            .Where(p => p.ReceivedAt >= fromTs && p.ReceivedAt < toTs)
            .Select(p => new { p.ReceivedAt, p.Amount, p.Currency, p.Method, p.Provider, p.Reference, Number = p.Invoice!.Number, Customer = p.Invoice.Company!.Name })
            .OrderBy(p => p.ReceivedAt)
            .ToListAsync(ct);
        foreach (var p in payments)
        {
            var date = DateOnly.FromDateTime(p.ReceivedAt.UtcDateTime);
            var number = $"INV-{p.Number}";
            var account = p.Method == PaymentMethod.Card ? "Card clearing" : "Bank";
            entries.Add(new JournalEntry(date, "Payment", number, p.Customer, account, $"{p.Method} payment ({p.Provider})", p.Amount, p.Currency, p.Reference));
            entries.Add(new JournalEntry(date, "Payment", number, p.Customer, Receivable, $"Payment for {number}", -p.Amount, p.Currency, p.Reference));
        }

        var credits = await db.CreditNotes.AsNoTracking()
            .Where(c => c.IssuedAt >= fromTs && c.IssuedAt < toTs && c.Status != CreditNoteStatus.Void)
            .Select(c => new { c.Number, c.IssuedAt, c.Amount, c.Currency, c.Reason, Customer = c.Company!.Name })
            .ToListAsync(ct);
        foreach (var c in credits)
        {
            var date = DateOnly.FromDateTime(c.IssuedAt.UtcDateTime);
            entries.Add(new JournalEntry(date, "Credit note", $"CN-{c.Number}", c.Customer, "Sales returns and allowances", c.Reason, c.Amount, c.Currency, null));
            entries.Add(new JournalEntry(date, "Credit note", $"CN-{c.Number}", c.Customer, Receivable, c.Reason, -c.Amount, c.Currency, null));
        }

        return entries.OrderBy(e => e.Date).ThenBy(e => e.Number).ToList();
    }

    private static string RevenueAccount(InvoiceLineKind kind) => kind switch
    {
        InvoiceLineKind.Recurring or InvoiceLineKind.Proration => "Subscription revenue",
        InvoiceLineKind.OneTime => "Services revenue",
        _ => "Other revenue",
    };
}

// ---- Webhooks ----------------------------------------------------------------------------------------------------

public sealed class WebhookPublisher(IAppDbContext db, IWebhookDispatchTrigger trigger, TimeProvider clock, ILogger<WebhookPublisher> logger) : IWebhookPublisher
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } };

    public async Task PublishAsync(string eventType, object data, CancellationToken ct)
    {
        try
        {
            var endpoints = (await db.WebhookEndpoints.Where(e => e.IsActive).ToListAsync(ct)).Where(e => e.Subscribes(eventType)).ToList();
            if (endpoints.Count == 0) return;

            var now = clock.GetUtcNow();
            var eventId = Guid.CreateVersion7();
            var payload = JsonSerializer.Serialize(new { id = eventId, type = eventType, createdAt = now, data }, Json);
            foreach (var endpoint in endpoints)
            {
                db.WebhookDeliveries.Add(new WebhookDelivery
                {
                    EndpointId = endpoint.Id, EventId = eventId, EventType = eventType, PayloadJson = payload,
                    Status = WebhookDeliveryStatus.Pending, CreatedAt = now, NextAttemptAt = now,
                });
            }

            await db.SaveChangesAsync(ct);
            trigger.Trigger();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Queueing webhook {Event} failed", eventType); // a webhook problem never fails the business operation
        }
    }
}

public sealed record WebhookEndpointDto(Guid Id, string Url, string? Description, IReadOnlyList<string> Events, bool IsActive, DateTimeOffset? LastDeliveryAt, int? LastStatusCode, DateTimeOffset CreatedAt);
public sealed record WebhookEndpointCreated(WebhookEndpointDto Endpoint, string Secret);
public sealed record WebhookEndpointInput(string Url, string? Description, IReadOnlyList<string> Events, bool IsActive);
public sealed record WebhookDeliveryDto(Guid Id, Guid EndpointId, string EventType, WebhookDeliveryStatus Status, int Attempts, int? ResponseCode, string? Error, DateTimeOffset CreatedAt, DateTimeOffset? DeliveredAt, DateTimeOffset NextAttemptAt);
public sealed record WebhookRunSummary(int Attempted, int Succeeded, int Failed);
public sealed record AccountingProviderDto(string Provider, string Name, bool Configured);
public sealed record IntegrationsStatusDto(IReadOnlyList<AccountingProviderDto> Accounting, int WebhookEndpoints, IReadOnlyList<string> WebhookEvents, bool McpEnabled, string McpPath);

public sealed record GetIntegrationsStatusQuery : IRequest<IntegrationsStatusDto>;
public sealed record ExportAccountingQuery(string Provider, DateOnly From, DateOnly To) : IRequest<AccountingExport>;
public sealed record ListWebhookEndpointsQuery : IRequest<IReadOnlyList<WebhookEndpointDto>>;
public sealed record CreateWebhookEndpointCommand(WebhookEndpointInput Input) : IRequest<WebhookEndpointCreated>;
public sealed record UpdateWebhookEndpointCommand(Guid Id, WebhookEndpointInput Input) : IRequest<WebhookEndpointDto>;
public sealed record DeleteWebhookEndpointCommand(Guid Id) : IRequest<bool>;
public sealed record SendTestWebhookCommand(Guid Id) : IRequest<WebhookDeliveryDto>;
public sealed record ListWebhookDeliveriesQuery(Guid? EndpointId) : IRequest<IReadOnlyList<WebhookDeliveryDto>>;
public sealed record DeliverWebhooksCommand : IRequest<WebhookRunSummary>;

public sealed class WebhookEndpointInputValidator : AbstractValidator<WebhookEndpointInput>
{
    public WebhookEndpointInputValidator()
    {
        RuleFor(x => x.Url).NotEmpty().MaximumLength(500)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && string.IsNullOrEmpty(uri.UserInfo))
            .WithMessage("Enter an absolute https:// URL without credentials.");
        RuleFor(x => x.Description).MaximumLength(200);
        RuleFor(x => x.Events).NotEmpty().WithMessage("Choose at least one event.")
            .Must(e => e.All(WebhookEvents.All.Contains)).WithMessage($"Events must be from: {string.Join(", ", WebhookEvents.All)}.");
    }
}

public sealed class CreateWebhookEndpointCommandValidator : AbstractValidator<CreateWebhookEndpointCommand>
{
    public CreateWebhookEndpointCommandValidator() => RuleFor(x => x.Input).SetValidator(new WebhookEndpointInputValidator());
}

public sealed class UpdateWebhookEndpointCommandValidator : AbstractValidator<UpdateWebhookEndpointCommand>
{
    public UpdateWebhookEndpointCommandValidator() => RuleFor(x => x.Input).SetValidator(new WebhookEndpointInputValidator());
}

public sealed class ExportAccountingQueryValidator : AbstractValidator<ExportAccountingQuery>
{
    public ExportAccountingQueryValidator()
    {
        RuleFor(x => x.To).GreaterThanOrEqualTo(x => x.From);
        RuleFor(x => x).Must(x => x.To.DayNumber - x.From.DayNumber <= 3 * 366).WithName("To").WithMessage("Export at most three years at a time.");
    }
}

internal sealed class IntegrationHandlers(
    IAppDbContext db, AccountingJournal journal, IEnumerable<IAccountingSync> accounting, ISecretProtector secrets,
    IWebhookSender sender, IIntegrationSettings settings, TimeProvider clock) :
    IRequestHandler<GetIntegrationsStatusQuery, IntegrationsStatusDto>,
    IRequestHandler<ExportAccountingQuery, AccountingExport>,
    IRequestHandler<ListWebhookEndpointsQuery, IReadOnlyList<WebhookEndpointDto>>,
    IRequestHandler<CreateWebhookEndpointCommand, WebhookEndpointCreated>,
    IRequestHandler<UpdateWebhookEndpointCommand, WebhookEndpointDto>,
    IRequestHandler<DeleteWebhookEndpointCommand, bool>,
    IRequestHandler<SendTestWebhookCommand, WebhookDeliveryDto>,
    IRequestHandler<ListWebhookDeliveriesQuery, IReadOnlyList<WebhookDeliveryDto>>,
    IRequestHandler<DeliverWebhooksCommand, WebhookRunSummary>
{
    public async Task<IntegrationsStatusDto> HandleAsync(GetIntegrationsStatusQuery request, CancellationToken cancellationToken) => new(
        accounting.Select(a => new AccountingProviderDto(a.Provider, a.DisplayName, a.IsConfigured)).ToList(),
        await db.WebhookEndpoints.CountAsync(cancellationToken),
        WebhookEvents.All,
        settings.McpEnabled,
        "/mcp");

    public async Task<AccountingExport> HandleAsync(ExportAccountingQuery request, CancellationToken cancellationToken)
    {
        var provider = accounting.FirstOrDefault(a => string.Equals(a.Provider, request.Provider, StringComparison.OrdinalIgnoreCase))
                       ?? throw new NotFoundException("Accounting provider", request.Provider);
        if (!provider.IsConfigured)
        {
            throw new BusinessRuleException("integration_not_configured", $"{provider.DisplayName} isn't connected yet. Use the CSV export, which every accounting system can import.");
        }

        return await provider.ExportAsync(await journal.BuildAsync(request.From, request.To, cancellationToken), request.From, request.To, cancellationToken);
    }

    public async Task<IReadOnlyList<WebhookEndpointDto>> HandleAsync(ListWebhookEndpointsQuery request, CancellationToken cancellationToken) =>
        (await db.WebhookEndpoints.AsNoTracking().OrderBy(e => e.CreatedAt).ToListAsync(cancellationToken)).Select(ToDto).ToList();

    public async Task<WebhookEndpointCreated> HandleAsync(CreateWebhookEndpointCommand request, CancellationToken cancellationToken)
    {
        var secret = "whsec_or_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var endpoint = new WebhookEndpoint { Url = request.Input.Url.Trim(), ProtectedSecret = secrets.Protect(secret), Events = "" };
        Apply(endpoint, request.Input);
        db.WebhookEndpoints.Add(endpoint);
        await db.SaveChangesAsync(cancellationToken);
        return new WebhookEndpointCreated(ToDto(endpoint), secret); // shown once; only the encrypted form is stored
    }

    public async Task<WebhookEndpointDto> HandleAsync(UpdateWebhookEndpointCommand request, CancellationToken cancellationToken)
    {
        var endpoint = await FindAsync(request.Id, cancellationToken);
        Apply(endpoint, request.Input);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(endpoint);
    }

    public async Task<bool> HandleAsync(DeleteWebhookEndpointCommand request, CancellationToken cancellationToken)
    {
        var endpoint = await FindAsync(request.Id, cancellationToken);
        await db.WebhookDeliveries.Where(d => d.EndpointId == endpoint.Id).ExecuteDeleteAsync(cancellationToken);
        db.WebhookEndpoints.Remove(endpoint);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<WebhookDeliveryDto> HandleAsync(SendTestWebhookCommand request, CancellationToken cancellationToken)
    {
        var endpoint = await FindAsync(request.Id, cancellationToken);
        var now = clock.GetUtcNow();
        var eventId = Guid.CreateVersion7();
        var delivery = new WebhookDelivery
        {
            EndpointId = endpoint.Id, EventId = eventId, EventType = WebhookEvents.Ping, Status = WebhookDeliveryStatus.Pending, CreatedAt = now, NextAttemptAt = now,
            PayloadJson = JsonSerializer.Serialize(new { id = eventId, type = WebhookEvents.Ping, createdAt = now, data = new { message = "Test event from OpenRevenue" } }, WebhookPublisher.Json),
        };
        db.WebhookDeliveries.Add(delivery);
        await AttemptAsync(delivery, endpoint, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(delivery);
    }

    public async Task<IReadOnlyList<WebhookDeliveryDto>> HandleAsync(ListWebhookDeliveriesQuery request, CancellationToken cancellationToken)
    {
        var query = db.WebhookDeliveries.AsNoTracking();
        if (request.EndpointId is { } id) query = query.Where(d => d.EndpointId == id);
        return (await query.OrderByDescending(d => d.CreatedAt).Take(50).ToListAsync(cancellationToken)).Select(ToDto).ToList();
    }

    public async Task<WebhookRunSummary> HandleAsync(DeliverWebhooksCommand request, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var due = await db.WebhookDeliveries.Where(d => d.Status == WebhookDeliveryStatus.Pending && d.NextAttemptAt <= now)
            .OrderBy(d => d.CreatedAt).Take(100).ToListAsync(cancellationToken);
        var endpointIds = due.Select(d => d.EndpointId).Distinct().ToList();
        var endpoints = await db.WebhookEndpoints.Where(e => endpointIds.Contains(e.Id)).ToDictionaryAsync(e => e.Id, cancellationToken);
        var (ok, failed) = (0, 0);
        foreach (var delivery in due)
        {
            if (!endpoints.TryGetValue(delivery.EndpointId, out var endpoint) || !endpoint.IsActive)
            {
                delivery.Status = WebhookDeliveryStatus.Failed;
                delivery.Error = "Endpoint disabled or deleted.";
                failed++;
                continue;
            }

            if (await AttemptAsync(delivery, endpoint, cancellationToken)) ok++;
            else if (delivery.Status == WebhookDeliveryStatus.Failed) failed++;
        }

        await db.SaveChangesAsync(cancellationToken);
        return new WebhookRunSummary(due.Count, ok, failed);
    }

    private async Task<bool> AttemptAsync(WebhookDelivery delivery, WebhookEndpoint endpoint, CancellationToken ct)
    {
        var result = await sender.SendAsync(endpoint.Url, secrets.Unprotect(endpoint.ProtectedSecret), delivery.EventType, delivery.EventId, delivery.PayloadJson, ct);
        var now = clock.GetUtcNow();
        delivery.Attempts++;
        delivery.ResponseCode = result.StatusCode;
        delivery.Error = result.Error is { Length: > 500 } e ? e[..500] : result.Error;
        endpoint.LastDeliveryAt = now;
        endpoint.LastStatusCode = result.StatusCode;
        if (result.Success)
        {
            delivery.Status = WebhookDeliveryStatus.Succeeded;
            delivery.DeliveredAt = now;
            return true;
        }

        if (delivery.Attempts >= WebhookDelivery.MaxAttempts || delivery.EventType == WebhookEvents.Ping)
        {
            delivery.Status = WebhookDeliveryStatus.Failed;
        }
        else
        {
            delivery.NextAttemptAt = now + WebhookDelivery.Backoff(delivery.Attempts);
        }

        return false;
    }

    private async Task<WebhookEndpoint> FindAsync(Guid id, CancellationToken ct) =>
        await db.WebhookEndpoints.SingleOrDefaultAsync(e => e.Id == id, ct) ?? throw new NotFoundException("Webhook endpoint", id);

    private static void Apply(WebhookEndpoint endpoint, WebhookEndpointInput input)
    {
        endpoint.Url = input.Url.Trim();
        endpoint.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim();
        endpoint.Events = string.Join(',', input.Events.Distinct());
        endpoint.IsActive = input.IsActive;
    }

    private static WebhookEndpointDto ToDto(WebhookEndpoint e) => new(
        e.Id, e.Url, e.Description, e.Events.Split(',', StringSplitOptions.RemoveEmptyEntries), e.IsActive, e.LastDeliveryAt, e.LastStatusCode, e.CreatedAt);

    private static WebhookDeliveryDto ToDto(WebhookDelivery d) => new(d.Id, d.EndpointId, d.EventType, d.Status, d.Attempts, d.ResponseCode, d.Error, d.CreatedAt, d.DeliveredAt, d.NextAttemptAt);
}

/// <summary>Integration switches read from configuration.</summary>
public interface IIntegrationSettings
{
    bool McpEnabled { get; }
}
