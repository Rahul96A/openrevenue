using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Integrations;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Outbound;

public enum EmailDelivery
{
    /// <summary>Send through SMTP (Mailpit in docker compose).</summary>
    Smtp,

    /// <summary>Capture in the database and show in the admin Outbox page; nothing leaves the app.</summary>
    Outbox,
}

public sealed class EmailOptions
{
    public const string SectionName = "Email";

    public EmailDelivery Delivery { get; set; } = EmailDelivery.Smtp;

    /// <summary>Captured emails older than this are pruned when new ones arrive.</summary>
    public int OutboxRetentionDays { get; set; } = 14;
}

/// <summary>
/// Email "delivery" for hosted demos: each message is stored for the tenant it belongs to and shown to admins in the
/// Outbox page (links in it work, so the quote → sign → pay story still flows). Uses its own DbContext so it never
/// flushes the caller's unsaved changes. Never throws.
/// </summary>
public sealed class OutboxEmailSender(
    ITenantContext tenantContext,
    IServiceScopeFactory scopes,
    Microsoft.Extensions.Options.IOptions<EmailOptions> options,
    TimeProvider clock,
    ILogger<OutboxEmailSender> logger) : IEmailSender
{
    public async Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

            // Anonymous flows (portal magic links) have no tenant in context: use the recipient's account.
            var tenantId = tenantContext.TenantId;
            if (tenantId is null)
            {
                var normalized = message.ToEmail.Trim().ToUpperInvariant();
                tenantId = await db.Users.IgnoreQueryFilters()
                    .Where(u => u.NormalizedEmail == normalized)
                    .Select(u => (Guid?)u.TenantId)
                    .FirstOrDefaultAsync(cancellationToken);
            }

            if (tenantId is not { } tenant)
            {
                logger.LogWarning("Outbox: no tenant for email {Subject} to {To}; dropped", message.Subject, message.ToEmail);
                return false;
            }

            using var _ = scope.ServiceProvider.GetRequiredService<ITenantContext>().UseTenant(tenant);
            db.OutboxEmails.Add(new OutboxEmail
            {
                TenantId = tenant,
                ToEmail = message.ToEmail,
                ToName = message.ToName,
                Subject = message.Subject,
                HtmlBody = message.HtmlBody,
                TextBody = message.TextBody,
            });
            await db.SaveChangesAsync(cancellationToken);

            var cutoff = clock.GetUtcNow().AddDays(-Math.Max(1, options.Value.OutboxRetentionDays));
            await db.OutboxEmails.Where(e => e.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);

            logger.LogInformation("Captured email {Subject} to {To} in the outbox", message.Subject, message.ToEmail);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to capture email {Subject} to {To} in the outbox", message.Subject, message.ToEmail);
            return false;
        }
    }
}

internal sealed class OutboxEmailConfiguration : IEntityTypeConfiguration<OutboxEmail>
{
    public void Configure(EntityTypeBuilder<OutboxEmail> builder)
    {
        builder.ToTable("outbox_emails");
        builder.Property(e => e.ToEmail).HasMaxLength(320).IsRequired();
        builder.Property(e => e.ToName).HasMaxLength(200);
        builder.Property(e => e.Subject).HasMaxLength(500).IsRequired();
        builder.Property(e => e.HtmlBody).IsRequired();
        builder.Property(e => e.TextBody).IsRequired();
        builder.HasIndex(e => new { e.TenantId, e.CreatedAt });
    }
}
