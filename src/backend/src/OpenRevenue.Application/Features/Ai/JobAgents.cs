using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Contracts;

namespace OpenRevenue.Application.Features.Ai;

public sealed record CollectionsRunSummary(int Ranked, int Drafted, bool BudgetReached);

public sealed record SignalsRunSummary(int Accounts, int Briefed, bool BudgetReached);

/// <summary>Pure ranking rules for the Collections Agent (unit-tested).</summary>
public static class CollectionsRules
{
    /// <summary>1 + 0.25 per late payment in the last year + 0.25 per other overdue invoice, capped at 3.</summary>
    public static decimal Risk(int latePaymentsLastYear, int otherOverdueInvoices) =>
        Math.Min(3m, 1m + 0.25m * latePaymentsLastYear + 0.25m * otherOverdueInvoices);

    public static decimal Priority(decimal amountDue, int daysOverdue, decimal risk) => decimal.Round(amountDue * daysOverdue * risk / 100m, 2);

    /// <summary>Tone escalates with age, and never softens after a reminder was already sent.</summary>
    public static DunningTone Tone(int daysOverdue, DunningTone? lastSentTone)
    {
        var byAge = daysOverdue <= 14 ? DunningTone.Friendly : daysOverdue <= 45 ? DunningTone.Firm : DunningTone.Final;
        return lastSentTone is { } last && last >= byAge ? (DunningTone)Math.Min((int)DunningTone.Final, (int)last + 1) : byAge;
    }

    public const string PaymentLinkPlaceholder = "{{payment_link}}";
}

/// <summary>
/// Agent 4 — Revenue/Collections. Ranks overdue invoices by amount × days overdue × risk and drafts personalised
/// dunning emails with escalating tone into the Collections inbox. Nothing is sent until a person approves it.
/// </summary>
public sealed class CollectionsAgent(IAppDbContext db, IChatClient chat, TimeProvider clock, ILogger<CollectionsAgent> logger)
{
    public async Task<CollectionsRunSummary> RunAsync(int maxDrafts, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var yearAgo = now.AddYears(-1);

        var overdue = await db.Invoices.AsNoTracking()
            .Where(i => i.Status == InvoiceStatus.Overdue && i.AmountDue > 0)
            .Select(i => new { i.Id, i.Number, i.CompanyId, Company = i.Company!.Name, i.Currency, i.AmountDue, i.Total, i.DueDate, i.IssueDate, i.LastReminderAt,
                Contact = i.Contact == null ? null : new { i.Contact.FirstName, i.Contact.LastName, i.Contact.Email } })
            .ToListAsync(ct);
        var pending = await db.CollectionDrafts.Where(d => d.Status == CollectionDraftStatus.Pending).Select(d => d.InvoiceId).ToListAsync(ct);
        var lastSent = (await db.CollectionDrafts.AsNoTracking().Where(d => d.Status == CollectionDraftStatus.Sent)
                .Select(d => new { d.InvoiceId, d.Tone, d.ReviewedAt }).ToListAsync(ct))
            .GroupBy(d => d.InvoiceId).ToDictionary(g => g.Key, g => g.OrderByDescending(d => d.ReviewedAt).First().Tone);
        var companyIds = overdue.Select(i => i.CompanyId).Distinct().ToList();
        var latePayers = (await db.Invoices.AsNoTracking()
                .Where(i => companyIds.Contains(i.CompanyId) && i.PaidAt != null && i.IssueDate >= DateOnly.FromDateTime(yearAgo.UtcDateTime))
                .Select(i => new { i.CompanyId, i.PaidAt, i.DueDate }).ToListAsync(ct))
            .Where(i => DateOnly.FromDateTime(i.PaidAt!.Value.UtcDateTime) > i.DueDate)
            .GroupBy(i => i.CompanyId).ToDictionary(g => g.Key, g => g.Count());
        var overdueByCompany = overdue.GroupBy(i => i.CompanyId).ToDictionary(g => g.Key, g => g.Count());

        var ranked = overdue
            .Where(i => !pending.Contains(i.Id) && i.Contact?.Email is not null && (i.LastReminderAt is null || i.LastReminderAt < now.AddDays(-7)))
            .Select(i =>
            {
                var days = today.DayNumber - i.DueDate.DayNumber;
                var risk = CollectionsRules.Risk(latePayers.GetValueOrDefault(i.CompanyId), overdueByCompany[i.CompanyId] - 1);
                return (Invoice: i, Days: days, Risk: risk, Score: CollectionsRules.Priority(i.AmountDue, days, risk));
            })
            .OrderByDescending(x => x.Score)
            .ToList();

        var drafted = 0;
        foreach (var (invoice, days, risk, score) in ranked.Take(Math.Clamp(maxDrafts, 1, 25)))
        {
            var tone = CollectionsRules.Tone(days, lastSent.TryGetValue(invoice.Id, out var t) ? t : null);
            var facts = new
            {
                invoice = $"INV-{invoice.Number}", company = invoice.Company, contactFirstName = invoice.Contact!.FirstName,
                amountDue = invoice.AmountDue, currency = invoice.Currency, dueDate = invoice.DueDate, daysOverdue = days,
                tone = tone.ToString(), previousReminders = lastSent.ContainsKey(invoice.Id) ? 1 : 0,
                otherOverdueInvoices = overdueByCompany[invoice.CompanyId] - 1,
            };

            EmailText email;
            try
            {
                email = await DraftAsync(facts, tone, ct);
            }
            catch (AiBudgetExceededException)
            {
                await db.SaveChangesAsync(ct);
                return new CollectionsRunSummary(ranked.Count, drafted, BudgetReached: true);
            }

            db.CollectionDrafts.Add(new CollectionDraft
            {
                InvoiceId = invoice.Id,
                CompanyId = invoice.CompanyId,
                ToEmail = invoice.Contact.Email!,
                ToName = $"{invoice.Contact.FirstName} {invoice.Contact.LastName}",
                Subject = email.Subject,
                Body = email.Body.Contains(CollectionsRules.PaymentLinkPlaceholder) ? email.Body : $"{email.Body}\n\nPay online: {CollectionsRules.PaymentLinkPlaceholder}",
                Tone = tone,
                DaysOverdue = days,
                AmountDue = invoice.AmountDue,
                RiskFactor = risk,
                PriorityScore = score,
                Reasoning = $"{invoice.AmountDue:N2} {invoice.Currency} × {days} days overdue × risk {risk:0.##} (late payments last year: {latePayers.GetValueOrDefault(invoice.CompanyId)}, other overdue: {overdueByCompany[invoice.CompanyId] - 1}).",
                Status = CollectionDraftStatus.Pending,
            });
            drafted++;
        }

        await db.SaveChangesAsync(ct);
        logger.LogInformation("Collections run: {Ranked} overdue invoices ranked, {Drafted} drafts queued for approval", ranked.Count, drafted);
        return new CollectionsRunSummary(ranked.Count, drafted, false);
    }

    private async Task<EmailText> DraftAsync(object facts, DunningTone tone, CancellationToken ct)
    {
        var guidance = tone switch
        {
            DunningTone.Friendly => "Friendly reminder: assume it slipped through, offer help.",
            DunningTone.Firm => "Firm but polite: state the amount and days overdue, ask for payment or a date this week.",
            _ => "Final notice: courteous and clear; say the account may be paused if not settled within 7 days and offer a call.",
        };
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, $$"""
                You write accounts-receivable emails for a B2B software company. Tone: {{tone}}. {{guidance}}
                Use only the facts given. Include the exact placeholder {{CollectionsRules.PaymentLinkPlaceholder}} once where the payment link goes.
                Sign as "Accounts receivable". At most 140 words. Reply with JSON only: {"subject":"...","body":"..."}
                """),
            new(ChatRole.User, JsonSerializer.Serialize(facts, AgentLabels.Json)),
        };
        var options = AiCallContext.ChatOptions(AgentKind.Collections);
        options.ResponseFormat = ChatResponseFormat.Json;
        var response = await chat.GetResponseAsync(messages, options, ct);
        return EmailText.Parse(response.Text) ?? EmailText.Fallback(facts, tone);
    }
}

public sealed record EmailText(string Subject, string Body)
{
    public static EmailText? Parse(string text)
    {
        try
        {
            var start = text.IndexOf('{');
            var end = text.LastIndexOf('}');
            if (start < 0 || end <= start) return null;
            using var doc = JsonDocument.Parse(text[start..(end + 1)]);
            var subject = doc.RootElement.GetProperty("subject").GetString();
            var body = doc.RootElement.GetProperty("body").GetString();
            return string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(body) ? null : new EmailText(subject.Trim()[..Math.Min(subject.Trim().Length, 300)], body.Trim());
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public static EmailText Fallback(object facts, DunningTone tone)
    {
        var f = JsonSerializer.SerializeToElement(facts, AgentLabels.Json);
        var invoice = f.GetProperty("invoice").GetString();
        return new EmailText($"{(tone == DunningTone.Final ? "Final notice" : "Reminder")}: {invoice} is overdue",
            $"Hello {f.GetProperty("contactFirstName").GetString()},\n\n{invoice} for {f.GetProperty("amountDue")} {f.GetProperty("currency").GetString()} is {f.GetProperty("daysOverdue")} days overdue. Please pay here: {CollectionsRules.PaymentLinkPlaceholder}\n\nAccounts receivable");
    }
}

/// <summary>
/// Agent 5 — Renewal &amp; Expansion Signals. Nightly: flags accounts with a renewal inside 90 days, seat growth or
/// payment issues, then writes a one-paragraph brief and a suggested next action for the owner.
/// </summary>
public sealed class RenewalSignalsAgent(IAppDbContext db, IChatClient chat, TimeProvider clock, ILogger<RenewalSignalsAgent> logger)
{
    public async Task<SignalsRunSummary> RunAsync(int maxBriefs, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var contracts = await db.Contracts.AsNoTracking().Where(c => c.Status == ContractStatus.Active)
            .Select(c => new { c.Id, c.CompanyId, Company = c.Company!.Name, c.OwnerId, c.EndDate, c.RenewalType, c.AnnualRecurringValue, c.Currency, c.Number })
            .ToListAsync(ct);
        var growth = (await db.SubscriptionChanges.AsNoTracking()
                .Where(c => c.Kind == SubscriptionChangeKind.QuantityChange && c.NewQuantity > c.OldQuantity && c.EffectiveDate >= today.AddDays(-120))
                .Join(db.Subscriptions, c => c.SubscriptionId, s => s.Id, (c, s) => new { s.CompanyId, c.ItemName, c.OldQuantity, c.NewQuantity, c.EffectiveDate })
                .ToListAsync(ct))
            .GroupBy(g => g.CompanyId).ToDictionary(g => g.Key, g => g.ToList());
        var overdue = (await db.Invoices.AsNoTracking().Where(i => i.Status == InvoiceStatus.Overdue && i.AmountDue > 0)
                .Select(i => new { i.CompanyId, i.AmountDue, i.DueDate }).ToListAsync(ct))
            .GroupBy(i => i.CompanyId).ToDictionary(g => g.Key, g => (Count: g.Count(), Amount: g.Sum(i => i.AmountDue), MaxDays: g.Max(i => today.DayNumber - i.DueDate.DayNumber)));

        var candidates = new List<(Guid CompanyId, Guid? ContractId, Guid? OwnerId, AccountSignalKind Kinds, int Score, object Facts)>();
        foreach (var c in contracts.GroupBy(c => c.CompanyId).Select(g => g.OrderBy(c => c.EndDate).First()))
        {
            var kinds = AccountSignalKind.None;
            var score = 0;
            var daysLeft = c.EndDate.DayNumber - today.DayNumber;
            if (daysLeft is >= 0 and <= 90) { kinds |= AccountSignalKind.RenewalSoon; score += 40 + (90 - daysLeft) / 3; }
            if (growth.TryGetValue(c.CompanyId, out var g)) { kinds |= AccountSignalKind.SeatGrowth; score += 25; }
            if (overdue.TryGetValue(c.CompanyId, out var o)) { kinds |= AccountSignalKind.PaymentIssues; score += 30 + (int)Math.Min(30, o.Amount / 1000); }
            if (kinds == AccountSignalKind.None) continue;

            candidates.Add((c.CompanyId, c.Id, c.OwnerId, kinds, score, new
            {
                company = c.Company, contract = $"C-{c.Number}", contractEnds = c.EndDate, daysToRenewal = daysLeft, renewalType = c.RenewalType.ToString(),
                arr = c.AnnualRecurringValue, c.Currency,
                seatGrowth = g?.Select(x => new { x.ItemName, from = x.OldQuantity, to = x.NewQuantity, on = x.EffectiveDate }),
                overdue = o == default ? null : new { invoices = o.Count, amount = o.Amount, oldestDaysOverdue = o.MaxDays },
            }));
        }

        var briefed = 0;
        var keep = new HashSet<Guid>();
        foreach (var candidate in candidates.OrderByDescending(c => c.Score).Take(Math.Clamp(maxBriefs, 1, 50)))
        {
            (string Brief, string NextAction) text;
            try
            {
                text = await BriefAsync(candidate.Facts, ct);
            }
            catch (AiBudgetExceededException)
            {
                await db.SaveChangesAsync(ct);
                return new SignalsRunSummary(candidates.Count, briefed, BudgetReached: true);
            }

            var signal = await db.AccountSignals.FirstOrDefaultAsync(s => s.CompanyId == candidate.CompanyId && s.Status == AccountSignalStatus.Open, ct);
            if (signal is null)
            {
                signal = new AccountSignal { CompanyId = candidate.CompanyId, Facts = "", Brief = "", NextAction = "" };
                db.AccountSignals.Add(signal);
            }

            signal.ContractId = candidate.ContractId;
            signal.OwnerId = candidate.OwnerId;
            signal.Kinds = candidate.Kinds;
            signal.Score = candidate.Score;
            signal.Facts = Truncate(JsonSerializer.Serialize(candidate.Facts, AgentLabels.Json), 2000);
            signal.Brief = Truncate(text.Brief, 2000);
            signal.NextAction = Truncate(text.NextAction, 500);
            signal.GeneratedAt = now;
            keep.Add(candidate.CompanyId);
            briefed++;
        }

        // Accounts no longer flagged drop off the list.
        await db.AccountSignals.Where(s => s.Status == AccountSignalStatus.Open && !keep.Contains(s.CompanyId)).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Renewal signals: {Accounts} accounts flagged, {Briefed} briefs written", candidates.Count, briefed);
        return new SignalsRunSummary(candidates.Count, briefed, false);
    }

    private async Task<(string Brief, string NextAction)> BriefAsync(object facts, CancellationToken ct)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, """
                You are a revenue operations analyst. From the account facts, write a one-paragraph brief (at most 70 words) for the
                account owner covering renewal timing, expansion and payment risk, and one concrete next action (at most 20 words).
                Use only the facts. Reply with JSON only: {"brief":"...","nextAction":"..."}
                """),
            new(ChatRole.User, JsonSerializer.Serialize(facts, AgentLabels.Json)),
        };
        var options = AiCallContext.ChatOptions(AgentKind.RenewalSignals);
        options.ResponseFormat = ChatResponseFormat.Json;
        var response = await chat.GetResponseAsync(messages, options, ct);
        try
        {
            var text = response.Text;
            using var doc = JsonDocument.Parse(text[text.IndexOf('{')..(text.LastIndexOf('}') + 1)]);
            return (doc.RootElement.GetProperty("brief").GetString() ?? "", doc.RootElement.GetProperty("nextAction").GetString() ?? "");
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or ArgumentOutOfRangeException)
        {
            return (response.Text.Trim(), "Review the account and contact the customer.");
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
