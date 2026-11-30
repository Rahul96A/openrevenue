using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Outbound;

public sealed class SmtpOptions
{
    public const string SectionName = "Smtp";

    public bool Enabled { get; set; } = true;
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 1025;
    public bool UseStartTls { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string FromAddress { get; set; } = "no-reply@openrevenue.local";
    public string FromName { get; set; } = "OpenRevenue";
}

/// <summary>SMTP via MailKit. Locally every message lands in Mailpit (http://localhost:8125).</summary>
internal sealed class SmtpEmailSender(IOptions<SmtpOptions> options, ILogger<SmtpEmailSender> logger) : IEmailSender
{
    public async Task<bool> SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        var smtp = options.Value;
        if (!smtp.Enabled)
        {
            logger.LogInformation("SMTP disabled; skipped email {Subject} to {To}", message.Subject, message.ToEmail);
            return false;
        }

        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(smtp.FromName, smtp.FromAddress));
        mime.To.Add(new MailboxAddress(message.ToName ?? message.ToEmail, message.ToEmail));
        mime.Subject = message.Subject;
        mime.Body = new BodyBuilder { HtmlBody = message.HtmlBody, TextBody = message.TextBody }.ToMessageBody();

        try
        {
            using var client = new SmtpClient();
            await client.ConnectAsync(smtp.Host, smtp.Port, smtp.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.None, cancellationToken);
            if (!string.IsNullOrEmpty(smtp.Username))
            {
                await client.AuthenticateAsync(smtp.Username, smtp.Password ?? string.Empty, cancellationToken);
            }

            await client.SendAsync(new SendRequest(mime), cancellationToken); // MailKit 5 request-based API
            await client.DisconnectAsync(quit: true, cancellationToken);
            logger.LogInformation("Sent email {Subject} to {To}", message.Subject, message.ToEmail);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Failed to send email {Subject} to {To} via {Host}:{Port}", message.Subject, message.ToEmail, smtp.Host, smtp.Port);
            return false;
        }
    }
}

/// <summary>Atomic per-tenant counter: one upsert statement, safe under concurrency, no gaps on success.</summary>
internal sealed class SequenceGenerator(AppDbContext db, ITenantContext tenantContext) : ISequenceGenerator
{
    public async Task<long> NextAsync(string name, long start, CancellationToken cancellationToken)
    {
        var tenantId = tenantContext.TenantId ?? throw new InvalidOperationException("No tenant in context for sequence generation.");
        var query = db.Database.IsSqlServer()
            // HOLDLOCK makes the MERGE's existence check and write atomic under concurrent callers.
            ? db.Database.SqlQuery<long>($"""
                MERGE number_sequences WITH (HOLDLOCK) AS t
                USING (SELECT {tenantId} AS tenant_id, {name} AS name) AS s
                ON t.tenant_id = s.tenant_id AND t.name = s.name
                WHEN MATCHED THEN UPDATE SET next_value = t.next_value + 1
                WHEN NOT MATCHED THEN INSERT (tenant_id, name, next_value) VALUES (s.tenant_id, s.name, {start + 1})
                OUTPUT inserted.next_value - 1 AS [Value];
                """)
            : db.Database.SqlQuery<long>($"""
                INSERT INTO number_sequences (tenant_id, name, next_value) VALUES ({tenantId}, {name}, {start + 1})
                ON CONFLICT (tenant_id, name) DO UPDATE SET next_value = number_sequences.next_value + 1
                RETURNING next_value - 1 AS "Value"
                """);
        var values = await query.ToListAsync(cancellationToken);
        return values[0];
    }
}

public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Base URL of the web app as customers reach it (used in emails and public links).</summary>
    public string PublicBaseUrl { get; set; } = "http://localhost:5173";
}

internal sealed class AppUrls(IOptions<AppOptions> options) : IAppUrls
{
    public string App(string path) => $"{options.Value.PublicBaseUrl.TrimEnd('/')}/{path.TrimStart('/')}";

    public string PublicQuote(string token) => App($"/q/{Uri.EscapeDataString(token)}");
}
