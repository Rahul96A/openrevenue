using System.Net;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Domain.Catalog;
using OpenRevenue.Domain.Cpq;
using OpenRevenue.Domain.Identity;

namespace OpenRevenue.Application.Features.Quotes;

/// <summary>Prices quote lines from a price book. The single source of truth for previews and saves.</summary>
public sealed class QuotePricer(IAppDbContext db)
{
    public async Task<(PriceBook Book, List<QuoteLineItem> Lines)> PriceAsync(
        Guid priceBookId, IReadOnlyList<QuoteLineInput> inputs, CancellationToken ct)
    {
        var book = await db.PriceBooks.AsNoTracking().SingleOrDefaultAsync(p => p.Id == priceBookId, ct)
                   ?? throw new NotFoundException("Price book", priceBookId);
        if (!book.IsActive)
        {
            throw new BusinessRuleException("price_book_inactive", $"Price book “{book.Name}” is inactive.");
        }

        var productIds = inputs.Select(i => i.ProductId).Distinct().ToList();
        var entries = await db.PriceBookEntries.AsNoTracking()
            .Include(e => e.Product)
            .Where(e => e.PriceBookId == priceBookId && productIds.Contains(e.ProductId))
            .ToDictionaryAsync(e => e.ProductId, ct);

        var lines = new List<QuoteLineItem>(inputs.Count);
        foreach (var input in inputs)
        {
            if (!entries.TryGetValue(input.ProductId, out var entry))
            {
                throw new BusinessRuleException("product_not_in_price_book", $"A product on this quote isn't priced in “{book.Name}”.");
            }

            if (!entry.Product!.IsActive)
            {
                throw new BusinessRuleException("product_inactive", $"{entry.Product.Name} is no longer sold.");
            }

            lines.Add(QuoteLineItem.Create(entry.Product, entry, input.Quantity, input.DiscountPercent, input.Description));
        }

        return (book, lines);
    }
}

internal static class QuoteMapping
{
    public static QuoteLineDto ToDto(this QuoteLineItem l) => new(
        l.Id, l.ProductId, l.Sku, l.Name, l.Description, l.ProductType, l.BillingPeriod, l.Unit, l.PricingModel,
        l.Quantity, l.ListUnitPrice, l.ListAmount, l.DiscountPercent, l.NetAmount, l.AnnualizedNetAmount);

    public static QuoteTotalsDto Totals(this Quote q) =>
        new(q.ListTotal, q.DiscountTotal, q.RecurringAnnualTotal, q.OneTimeTotal, q.Total, q.MaxDiscountPercent);

    public static GuardrailEvaluationDto ToDto(this GuardrailResult r) => new(
        r.Violations.Select(v => new GuardrailViolationDto(v.RuleName, v.Message)).ToList(),
        r.RequiredApprovals.Select(a => new RequiredApprovalDto(a.Step, a.ApproverRole, a.Reasons)).ToList());

    /// <summary>Approvers act on steps for their own role; admins can act on any step.</summary>
    public static bool CanDecide(this ICurrentUser user, QuoteApproval approval) =>
        approval.Status == ApprovalStatus.Pending && (user.IsInRole(Roles.Admin) || user.IsInRole(approval.ApproverRole));

    public static bool IsSales(this ICurrentUser user) => user.IsInRole(Roles.Admin) || user.IsInRole(Roles.SalesRep);
}

/// <summary>Builds and sends quote workflow emails. Copy is written by people, not generated.</summary>
public sealed class QuoteNotifier(IEmailSender email, IUserDirectory users, IAppUrls urls, IAppDbContext db)
{
    public async Task ApprovalRequestedAsync(Quote quote, QuoteApproval approval, string requestedBy, CancellationToken ct)
    {
        var approvers = (await users.ListStaffAsync(ct)).Where(u => u.Roles.Contains(approval.ApproverRole)).ToList();
        var link = urls.App($"/quotes/{quote.Id}");
        foreach (var approver in approvers)
        {
            await email.SendAsync(await BuildAsync(
                approver.Email, approver.DisplayName,
                $"Approval needed: {quote.DisplayNumber} v{quote.Version} — {quote.Title}",
                $"{requestedBy} submitted <strong>{Enc(quote.DisplayNumber)} v{quote.Version}</strong> ({Enc(quote.Title)}) for approval.",
                [("Total", $"{quote.Total:N2} {quote.Currency}"), ("Highest discount", $"{quote.MaxDiscountPercent:0.##}%"), ("Why", approval.Reason)],
                "Review quote", link, ct), ct);
        }
    }

    public async Task DecisionAsync(Quote quote, QuoteApproval approval, bool approved, bool fullyApproved, CancellationToken ct)
    {
        var owner = await OwnerAsync(quote, ct);
        if (owner is null)
        {
            return;
        }

        var outcome = approved ? (fullyApproved ? "approved — ready to send" : $"approved by {approval.ApproverRole}; waiting on the next step") : "rejected";
        await email.SendAsync(await BuildAsync(
            owner.Email, owner.DisplayName,
            $"{quote.DisplayNumber} v{quote.Version} {(approved ? "approved" : "rejected")}",
            $"{Enc(approval.DecidedByName ?? "An approver")} {Enc(outcome)}.",
            string.IsNullOrWhiteSpace(approval.Comment) ? [] : [("Comment", approval.Comment!)],
            "Open quote", urls.App($"/quotes/{quote.Id}"), ct), ct);
    }

    public async Task<bool> QuoteSentAsync(Quote quote, string toEmail, string? toName, string senderName, string publicUrl, CancellationToken ct, string? coverNote = null) =>
        await email.SendAsync(await BuildAsync(
            toEmail, toName,
            $"Your quote {quote.DisplayNumber} — {quote.Title}",
            string.IsNullOrWhiteSpace(coverNote)
                ? $"Hi {Enc(toName?.Split(' ')[0] ?? "there")},<br/><br/>{Enc(senderName)} has shared a quote with you. You can review the details, ask questions and accept it online."
                : Enc(coverNote.Trim()).Replace("\n", "<br/>"),
            [("Quote", $"{quote.DisplayNumber} (version {quote.Version})"), ("Total (first year)", $"{quote.Total:N2} {quote.Currency}"), ("Valid until", quote.ValidUntil.ToString("MMMM d, yyyy"))],
            "View your quote", publicUrl, ct), ct);

    private async Task<UserSummary?> OwnerAsync(Quote quote, CancellationToken ct) =>
        quote.OwnerId is { } id && (await users.GetManyAsync([id], ct)).TryGetValue(id, out var owner) ? owner : null;

    private async Task<EmailMessage> BuildAsync(
        string to, string? toName, string subject, string introHtml, IReadOnlyList<(string Label, string Value)> facts,
        string cta, string link, CancellationToken ct)
    {
        var tenant = await db.Tenants.Select(t => new { t.Name, t.BrandPrimaryColor }).FirstAsync(ct);
        var rows = string.Concat(facts.Select(f =>
            $"<tr><td style=\"padding:4px 12px 4px 0;color:#64748b\">{Enc(f.Label)}</td><td style=\"padding:4px 0;font-weight:600\">{Enc(f.Value)}</td></tr>"));
        var html = $"""
            <div style="font-family:Segoe UI,Helvetica,Arial,sans-serif;max-width:560px;margin:0 auto;color:#0f172a">
              <div style="border-top:4px solid {Enc(tenant.BrandPrimaryColor)};padding:24px 0 8px;font-size:18px;font-weight:600">{Enc(tenant.Name)}</div>
              <p style="font-size:15px;line-height:1.5">{introHtml}</p>
              <table style="font-size:14px;margin:12px 0 20px">{rows}</table>
              <a href="{Enc(link)}" style="display:inline-block;background:{Enc(tenant.BrandPrimaryColor)};color:#fff;text-decoration:none;padding:10px 18px;border-radius:6px;font-weight:600">{Enc(cta)}</a>
              <p style="font-size:12px;color:#64748b;margin-top:28px">Sent by OpenRevenue on behalf of {Enc(tenant.Name)}.</p>
            </div>
            """;
        var text = $"{subject}\n\n{WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Replace(introHtml, "<[^>]+>", " "))}\n\n" +
                   string.Join("\n", facts.Select(f => $"{f.Label}: {f.Value}")) + $"\n\n{cta}: {link}\n";
        return new EmailMessage(to, toName, subject, html, text);
    }

    private static string Enc(string value) => WebUtility.HtmlEncode(value);
}
