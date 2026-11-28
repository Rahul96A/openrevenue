using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Ai;

namespace OpenRevenue.Infrastructure.Ai;

/// <summary>
/// Zero-cost, deterministic stand-in for Azure OpenAI (default in Development). It reads the user's message with
/// simple rules, issues the same tool calls a real model would — so tools, authorisation, logging, proposals and
/// charts all run for real — and writes the reply from the tool results. Replies are marked "(mock)".
/// </summary>
public sealed partial class MockChatClient(TimeProvider clock) : IChatClient
{
    private static readonly JsonSerializerOptions Json = AIJsonUtilities.DefaultOptions;
    private DateOnly Today => DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var turn = Turn.From(list);
        var agent = AiCallContext.AgentOf(options?.AdditionalProperties, AgentKind.QuoteCopilot);
        var tools = (options?.Tools ?? []).Select(t => t.Name).ToHashSet();

        var step = agent switch
        {
            AgentKind.QuoteCopilot => QuoteCopilot(turn),
            AgentKind.DataQa => DataQa(turn),
            AgentKind.BillingAgent => Billing(turn),
            AgentKind.ClosingAgent => Closing(turn),
            AgentKind.Collections => Step.Say(CollectionsEmail(turn.UserText)),
            AgentKind.RenewalSignals => Step.Say(RenewalBrief(turn.UserText)),
            _ => Step.Say("(mock) I can't help with that yet."),
        };

        // Never call a tool the agent wasn't given (defensive: mirrors a real model's constraint).
        var calls = step.Calls.Where(c => tools.Contains(c.Name)).ToList();
        var message = calls.Count > 0
            ? new ChatMessage(ChatRole.Assistant, calls.Select(c => (AIContent)new FunctionCallContent($"mock_{Guid.NewGuid():N}"[..20], c.Name, c.Args)).ToList())
            : new ChatMessage(ChatRole.Assistant, step.Text ?? "(mock) Done.");

        var input = AiSpendLedger.EstimateTokens(string.Concat(list.Select(m => m.Text)));
        return Task.FromResult(new ChatResponse(message)
        {
            ModelId = AiOptions.MockChatModel,
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = AiSpendLedger.EstimateTokens(message.Text ?? JsonSerializer.Serialize(step.Calls, Json)) },
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        var message = response.Messages[0];
        if (message.Contents.OfType<FunctionCallContent>().Any())
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, message.Contents) { ModelId = response.ModelId };
        }
        else
        {
            // Stream a few words at a time so the UI behaves as it does with Azure.
            foreach (var chunk in Regex.Split(message.Text, @"(?<=\s)").Chunk(3))
            {
                await Task.Delay(12, cancellationToken);
                yield return new ChatResponseUpdate(ChatRole.Assistant, string.Concat(chunk)) { ModelId = response.ModelId };
            }
        }

        yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(response.Usage!)]) { ModelId = response.ModelId };
    }

    // ---- Agent 1: Quote Copilot ------------------------------------------------------------------------------------

    private Step QuoteCopilot(Turn turn)
    {
        var text = turn.UserText;
        var lower = text.ToLowerInvariant();
        var contextDeal = DealIdPattern().Match(turn.System) is { Success: true } m ? m.Groups[1].Value : null;
        var company = CompanyPattern().Match(text) is { Success: true } c ? c.Groups[1].Value.Trim() : null;

        var deals = turn.Result("find_deals");
        string? dealId = deals is { ValueKind: JsonValueKind.Array } arr && arr.GetArrayLength() > 0 ? Str(arr[0], "dealId") : null;
        if (deals is { ValueKind: JsonValueKind.Array } empty && empty.GetArrayLength() == 0)
        {
            return Step.Say($"(mock) I couldn't find an open deal for “{company}”. Open the deal first, or check the company name.");
        }

        // Use the current deal unless the message names a different company.
        dealId ??= company is not null && !turn.System.Contains(company, StringComparison.OrdinalIgnoreCase) ? null : contextDeal;
        if (dealId is null && company is not null && deals is null)
        {
            return Step.Call("find_deals", new() { ["companyName"] = company });
        }

        if (lower.Contains("summar") || lower.Contains("history") || lower.Contains("catch me up"))
        {
            if (turn.Result("summarize_deal") is { } s) return Step.Say(DealSummary(s));
            return dealId is null ? Step.Say("(mock) Which deal? Open a deal or name the company.") : Step.Call("summarize_deal", new() { ["dealId"] = dealId });
        }

        if (lower.Contains("email") || lower.Contains("cover"))
        {
            if (turn.Result("propose_cover_email") is { } sent)
            {
                return Step.Say(Str(sent, "error") is { } e ? $"(mock) {e}" : "(mock) I drafted a cover email — review it below, edit it if you like, and send it with the quote. Nothing has been sent.");
            }

            if (turn.Result("get_latest_quote") is { } q)
            {
                if (Str(q, "error") is { } e) return Step.Say($"(mock) {e}");
                var first = Str(q, "contact")?.Split(' ')[0] ?? "there";
                var body = $"Hi {first},\n\nThanks for your time this week. As promised, here is our quote {Str(q, "number")} for {Str(q, "company")}: " +
                           $"{Money(Num(q, "total"), Str(q, "currency"))} for the first year, valid until {DateText(Str(q, "validUntil"))}.\n\n" +
                           "You can review every line, ask questions and accept it online from the link below. Happy to walk through it on a quick call.\n\nBest regards";
                return Step.Call("propose_cover_email", new() { ["quoteId"] = Str(q, "quoteId"), ["subject"] = $"Your quote {Str(q, "number")} — {Str(q, "title")}", ["body"] = body });
            }

            return dealId is null ? Step.Say("(mock) Which deal's quote? Open a deal first.") : Step.Call("get_latest_quote", new() { ["dealId"] = dealId });
        }

        var lines = ParseLines(lower);
        if (lines.Count > 0 || lower.Contains("quote"))
        {
            if (turn.Result("propose_quote") is { } p) return Step.Say(QuoteSummary(p));
            if (lines.Count == 0) return Step.Say("(mock) Tell me the products and quantities, e.g. “25 Pro seats, 10% discount, add onboarding”.");
            return dealId is null
                ? Step.Say("(mock) Which company is this quote for? Say “for Acme …” or open the deal first.")
                : Step.Call("propose_quote", new() { ["dealId"] = dealId, ["lines"] = lines });
        }

        return Step.Say("(mock) I can draft a quote (“25 Pro seats for Acme, 10% off, add onboarding”), summarise this deal, or write a cover email for its latest quote.");
    }

    private static readonly (string Pattern, string Sku)[] AddOns =
    [
        ("onboarding", "OR-ONBOARD"), ("analytics", "OR-ANALYTICS"), ("ai agent", "OR-AI"), ("api", "OR-API"), ("sso", "OR-SSO"),
        ("support", "OR-SUPPORT"), ("sandbox", "OR-SANDBOX"), ("migration", "OR-MIGRATE"), ("training", "OR-TRAIN"),
        ("integration", "OR-INTEGRATE"), ("health check", "OR-HEALTH"), ("storage", "OR-STORAGE"),
    ];

    private static List<Dictionary<string, object?>> ParseLines(string lower)
    {
        var discount = DiscountPattern().Match(lower) is { Success: true } d
            ? decimal.Parse(d.Groups[1].Success ? d.Groups[1].Value : d.Groups[2].Value, CultureInfo.InvariantCulture)
            : 0m;
        var lines = new List<Dictionary<string, object?>>();
        foreach (Match seat in SeatPattern().Matches(lower))
        {
            var sku = seat.Groups[2].Value switch { "enterprise" => "OR-ENT", "starter" => "OR-STARTER", _ => "OR-PRO" };
            lines.Add(new() { ["sku"] = sku, ["quantity"] = int.Parse(seat.Groups[1].Value, CultureInfo.InvariantCulture), ["discountPercent"] = discount });
        }

        foreach (var (pattern, sku) in AddOns.Where(a => Regex.IsMatch(lower, $@"\b{a.Pattern}")))
        {
            var oneTime = sku is "OR-ONBOARD" or "OR-MIGRATE" or "OR-TRAIN" or "OR-INTEGRATE" or "OR-HEALTH";
            lines.Add(new() { ["sku"] = sku, ["quantity"] = 1, ["discountPercent"] = oneTime ? 0m : discount });
        }

        return lines;
    }

    private static string QuoteSummary(JsonElement p)
    {
        if (Str(p, "error") is { } error) return $"(mock) I couldn't price that: {error}";
        var currency = Str(p, "currency");
        var sb = new StringBuilder($"(mock) Here's a draft quote for {Str(p, "companyName")} — {Money(Num(p, "total"), currency)} first-year value");
        sb.Append(Num(p, "oneTime") > 0 ? $" ({Money(Num(p, "firstYearRecurring"), currency)} recurring + {Money(Num(p, "oneTime"), currency)} one-time). " : ". ");
        if (Bool(p, "blocked")) sb.Append("It breaks a guardrail and can't be sent as is: ").Append(Join(p, "blockReasons")).Append(". ");
        else if (Bool(p, "needsApproval")) sb.Append("It needs approval — ").Append(Join(p, "approvals")).Append(". ");
        else sb.Append("It's within guardrails, so no approval is needed. ");
        sb.Append("Review it below and click Create draft quote to save it.");
        return sb.ToString();
    }

    private static string DealSummary(JsonElement s)
    {
        if (Str(s, "error") is { } error) return $"(mock) {error}";
        var sb = new StringBuilder($"(mock) {Str(s, "deal")} ({Str(s, "company")}) is in {Str(s, "stage")} at {Money(Num(s, "amount"), null)}");
        sb.Append(Str(s, "closeDate") is { } close ? $", expected to close {DateText(close)}. " : ". ");
        if (s.TryGetProperty("quotes", out var quotes) && quotes.GetArrayLength() > 0)
        {
            var q = quotes[0];
            sb.Append($"Latest quote: {Str(q, "number")} v{Num(q, "version"):0} ({Str(q, "status")}, {Money(Num(q, "total"), null)}). ");
        }

        if (s.TryGetProperty("activities", out var acts))
        {
            var recent = acts.EnumerateArray().Take(3).Select(a => $"{DateText(Str(a, "date"))}: {Str(a, "subject")}").ToList();
            if (recent.Count > 0) sb.Append("Recent activity — ").Append(string.Join("; ", recent)).Append('.');
            var open = acts.EnumerateArray().Count(a => Str(a, "kind") == "Task" && !Bool(a, "done"));
            if (open > 0) sb.Append($" {open} open task{(open == 1 ? "" : "s")}.");
        }

        return sb.ToString();
    }

    // ---- Agent 6: Data Q&A -----------------------------------------------------------------------------------------

    private Step DataQa(Turn turn)
    {
        if (turn.Result("run_report") is { } r)
        {
            return Step.Say(Str(r, "error") is { } e ? $"(mock) {e}" : ReportInsight(r, turn.UserText));
        }

        var lower = turn.UserText.ToLowerInvariant();
        var (report, metric) =
            lower.Contains("mrr") || lower.Contains("recurring") ? ("Trend", "mrr")
            : lower.Contains("aging") || lower.Contains("overdue") || lower.Contains("receivable") ? ("ArAging", null)
            : lower.Contains("pipeline") || lower.Contains("stage") ? ("Pipeline", null)
            : lower.Contains("win") ? ("WinRate", null)
            : lower.Contains("customer") ? ("TopCustomers", null)
            : lower.Contains("product") ? ("Products", lower.Contains("collect") ? "collected" : "billed")
            : lower.Contains("collect") ? ("Trend", "collected")
            : lower.Contains("billed") || lower.Contains("invoiced") ? ("Trend", "billed")
            : lower.Contains("quoted") || lower.Contains("quotes") ? ("Trend", "quoted")
            : lower.Contains("trend") || lower.Contains("month") ? ("Trend", (string?)null)
            : ("Summary", (string?)null);
        var (from, to) = ParseRange(lower);
        var args = new Dictionary<string, object?> { ["report"] = report, ["from"] = from?.ToString("yyyy-MM-dd"), ["to"] = to?.ToString("yyyy-MM-dd"), ["metric"] = metric };
        if (RepPattern().Match(turn.UserText) is { Success: true } rep) args["rep"] = rep.Groups[1].Value;
        return Step.Call("run_report", args);
    }

    private (DateOnly? From, DateOnly? To) ParseRange(string lower)
    {
        var monthStart = new DateOnly(Today.Year, Today.Month, 1);
        if (LastMonthsPattern().Match(lower) is { Success: true } m)
        {
            var n = Math.Clamp(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), 1, 36);
            return (monthStart.AddMonths(-(n - 1)), Today);
        }

        if (QuarterPattern().Match(lower) is { Success: true } q)
        {
            var quarter = int.Parse(q.Groups[1].Value, CultureInfo.InvariantCulture);
            var year = q.Groups[2].Success ? int.Parse(q.Groups[2].Value, CultureInfo.InvariantCulture) : Today.Year;
            var start = new DateOnly(year, (quarter - 1) * 3 + 1, 1);
            if (!q.Groups[2].Success && start > Today) start = start.AddYears(-1);
            return (start, start.AddMonths(3).AddDays(-1));
        }

        if (lower.Contains("last month")) return (monthStart.AddMonths(-1), monthStart.AddDays(-1));
        if (lower.Contains("this month")) return (monthStart, Today);
        if (lower.Contains("last year")) return (new DateOnly(Today.Year - 1, 1, 1), new DateOnly(Today.Year - 1, 12, 31));
        if (lower.Contains("this year") || lower.Contains("ytd")) return (new DateOnly(Today.Year, 1, 1), Today);
        return (null, null);
    }

    private static string ReportInsight(JsonElement r, string question)
    {
        var title = Str(r, "title");
        var currency = Str(r, "currency");
        var period = $"{DateText(Str(r, "from"))} – {DateText(Str(r, "to"))}";
        var columns = r.GetProperty("columns").EnumerateArray().Select(c => c.GetString() ?? "").ToList();
        var rows = r.GetProperty("rows").EnumerateArray().Select(row => row.EnumerateArray().ToList()).ToList();
        if (rows.Count == 0) return $"(mock) {title} for {period}: there's no data in that range.";

        var mrrIndex = columns.IndexOf("MRR");
        if (question.Contains("mrr", StringComparison.OrdinalIgnoreCase) && mrrIndex >= 0 && rows.Count > 1)
        {
            var first = rows[0][mrrIndex].GetDecimal();
            var last = rows[^1][mrrIndex].GetDecimal();
            var change = first == 0 ? 0 : (last - first) / first * 100;
            return $"(mock) MRR went from {Money(first, currency)} to {Money(last, currency)} over {period} ({(change >= 0 ? "+" : "")}{change:0}%). The chart shows each month-end.";
        }

        var top = rows[0];
        var lead = string.Join(", ", columns.Skip(1).Zip(top.Skip(1)).Take(2).Select(p => $"{p.First} {Cell(p.Second, currency)}"));
        return $"(mock) {title} for {period}. {Cell(top[0], currency)} leads with {lead}. The table and chart below have the full breakdown.";
    }

    // ---- Agent 3: Billing Agent ------------------------------------------------------------------------------------

    private Step Billing(Turn turn)
    {
        var lower = turn.UserText.ToLowerInvariant();
        var number = InvoicePattern().Match(turn.UserText) is { Success: true } n ? $"INV-{n.Groups[1].Value}" : null;

        if (turn.Result("propose_payment") is { } paid)
        {
            return Step.Say(Str(paid, "error") is { } e ? $"(mock) {e}" : Bool(paid, "proposed")
                ? $"(mock) Ready when you are — click Pay {Str(paid, "invoice")} below to pay {Money(Num(paid, "amountDue"), null)} by card. Nothing has been charged yet."
                : $"(mock) {Str(paid, "reason")}");
        }

        if (turn.Result("propose_email_invoice") is { } sent)
        {
            return Step.Say(Str(sent, "error") is { } e ? $"(mock) {e}" : $"(mock) Click Email it to me below and I'll send {Str(sent, "invoice")} to your sign-in email.");
        }

        if (lower.Contains("pay"))
        {
            if (number is not null) return Step.Call("propose_payment", new() { ["invoiceNumber"] = number });
            if (turn.Result("get_account_summary") is { } s)
            {
                var oldest = s.GetProperty("unpaid").EnumerateArray().OrderBy(i => Str(i, "dueDate")).FirstOrDefault();
                return oldest.ValueKind == JsonValueKind.Undefined ? Step.Say("(mock) You have nothing to pay right now — you're all paid up.") : Step.Call("propose_payment", new() { ["invoiceNumber"] = Str(oldest, "number") });
            }

            return Step.Call("get_account_summary", []);
        }

        if ((lower.Contains("send") || lower.Contains("email")) && lower.Contains("invoice"))
        {
            if (number is not null) return Step.Call("propose_email_invoice", new() { ["invoiceNumber"] = number });
            if (turn.Result("list_invoices") is { } list)
            {
                var first = list.EnumerateArray().FirstOrDefault();
                return first.ValueKind == JsonValueKind.Undefined ? Step.Say("(mock) I couldn't find an invoice for that month.") : Step.Call("propose_email_invoice", new() { ["invoiceNumber"] = Str(first, "number") });
            }

            var month = lower.Contains("last month") ? Today.AddMonths(-1).ToString("yyyy-MM") : null;
            return Step.Call("list_invoices", new() { ["month"] = month });
        }

        if (lower.Contains("owe") || lower.Contains("balance") || lower.Contains("due") || lower.Contains("outstanding"))
        {
            if (turn.Result("get_account_summary") is not { } s) return Step.Call("get_account_summary", []);
            var unpaid = s.GetProperty("unpaid").EnumerateArray().ToList();
            var currency = Str(s, "currency");
            return Step.Say(unpaid.Count == 0
                ? "(mock) You don't owe anything right now — every invoice is paid. Thank you!"
                : $"(mock) You owe {Money(Num(s, "balanceDue"), currency)} across {unpaid.Count} invoice{(unpaid.Count == 1 ? "" : "s")}" +
                  (Num(s, "overdue") > 0 ? $", of which {Money(Num(s, "overdue"), currency)} is overdue" : "") +
                  $". The next one due is {Str(unpaid.OrderBy(i => Str(i, "dueDate")).First(), "number")}. Say “pay it” and I'll set up a card payment.");
        }

        if (lower.Contains("invoice"))
        {
            if (turn.Result("list_invoices") is not { } list) return Step.Call("list_invoices", new() { ["month"] = null });
            var items = list.EnumerateArray().Take(5).Select(i => $"{Str(i, "number")} ({Str(i, "status")}, {Money(Num(i, "total"), null)})").ToList();
            return Step.Say(items.Count == 0 ? "(mock) You don't have any invoices yet." : $"(mock) Your latest invoices: {string.Join("; ", items)}.");
        }

        return Step.Say("(mock) I can tell you what you owe, email you an invoice (“send me last month's invoice”) or set up a card payment (“pay INV-1042”).");
    }

    // ---- Agent 2: Closing Agent ------------------------------------------------------------------------------------

    private const double MockAnswerSimilarity = 0.12;

    private static Step Closing(Turn turn)
    {
        var lower = turn.UserText.ToLowerInvariant();
        var wantsQuote = Regex.IsMatch(lower, @"\b(price|pric|total|cost|seat|line|include|valid|expir|term|discount|onboard|year|month|annual|pay)");
        var negotiating = Regex.IsMatch(lower, @"\b(discount|cheaper|lower|better price|negotiat|reduce|match|deal on)");

        if (turn.Result("escalate_to_rep") is { } esc)
        {
            return Step.Say($"(mock) Good question — I've passed it to {Str(esc, "accountManager") ?? "your account manager"}, who will follow up shortly. Anything else I can help with on this quote?");
        }

        var kb = turn.Result("search_knowledge_base");
        var quote = turn.Result("get_quote");
        if (kb is null)
        {
            var calls = new List<(string, Dictionary<string, object?>)> { ("search_knowledge_base", new() { ["question"] = turn.UserText }) };
            if (wantsQuote) calls.Add(("get_quote", []));
            return new Step(null, calls);
        }

        if (negotiating)
        {
            return Step.Call("escalate_to_rep", new() { ["question"] = turn.UserText, ["reason"] = "Pricing or terms change requested — the agent can't negotiate." });
        }

        var best = kb.Value.ValueKind == JsonValueKind.Array ? kb.Value.EnumerateArray().FirstOrDefault() : default;
        var similarity = best.ValueKind == JsonValueKind.Object ? Num(best, "similarity") : 0;
        var quoteFacts = quote is { } q && Str(q, "error") is null ? QuoteFacts(q, lower) : null;

        if (similarity >= (decimal)MockAnswerSimilarity && (!wantsQuote || quoteFacts is null || similarity >= 0.35m))
        {
            var content = Str(best, "content") ?? "";
            var sentences = Regex.Split(content, @"(?<=[.!?])\s+").Take(2);
            return Step.Say($"(mock) {string.Join(" ", sentences)}{(quoteFacts is null ? "" : " " + quoteFacts)} (Source: {Str(best, "title")}.)");
        }

        if (quoteFacts is not null) return Step.Say($"(mock) {quoteFacts}");

        return Step.Call("escalate_to_rep", new() { ["question"] = turn.UserText, ["reason"] = "No confident answer in the quote or the knowledge base." });
    }

    private static string? QuoteFacts(JsonElement q, string lower)
    {
        var currency = Str(q, "currency");
        if (lower.Contains("valid") || lower.Contains("expir")) return $"This quote ({Str(q, "number")}) is valid until {DateText(Str(q, "validUntil"))}.";
        if (lower.Contains("include") || lower.Contains("line") || lower.Contains("onboard"))
        {
            var lines = q.GetProperty("lines").EnumerateArray().Select(l => $"{Num(l, "quantity"):0} × {Str(l, "name")} ({Str(l, "cadence")})");
            return $"The quote includes {string.Join(", ", lines)}.";
        }

        if (Regex.IsMatch(lower, @"\b(price|total|cost|year|annual|month|pay)"))
        {
            return $"The first-year total is {Money(Num(q, "total"), currency)}: {Money(Num(q, "firstYearRecurring"), currency)} recurring" +
                   (Num(q, "oneTime") > 0 ? $" plus {Money(Num(q, "oneTime"), currency)} one-time" : "") + ", before any tax.";
        }

        return null;
    }

    // ---- Agents 4 & 5: JSON writers ------------------------------------------------------------------------------

    private static string CollectionsEmail(string factsJson)
    {
        var f = Parse(factsJson);
        var name = Str(f, "contactFirstName") ?? "there";
        var invoice = Str(f, "invoice");
        var amount = Money(Num(f, "amountDue"), Str(f, "currency"));
        var days = Num(f, "daysOverdue");
        var (subject, body) = Str(f, "tone") switch
        {
            "Final" => ($"Final notice: {invoice} is {days:0} days overdue",
                $"Hello {name},\n\n{(Num(f, "previousReminders") > 0 ? "Despite our earlier reminder, " : "")}{invoice} for {amount} remains unpaid, now {days:0} days past its due date. " +
                "To avoid a pause in service, please settle it within 7 days using the secure link below, or reply to arrange a call.\n\n{{payment_link}}\n\nAccounts receivable"),
            "Firm" => ($"{invoice} is {days:0} days overdue — {amount}",
                $"Hello {name},\n\nOur records show {invoice} for {amount} is now {days:0} days overdue. Please arrange payment this week " +
                "using the link below, or let us know the date we can expect it.\n\n{{payment_link}}\n\nThank you,\nAccounts receivable"),
            _ => ($"Friendly reminder: {invoice}",
                $"Hi {name},\n\nJust a quick note that {invoice} for {amount} was due {days:0} days ago — it may simply have slipped through. " +
                "You can pay in a minute with the link below. If anything on the invoice looks off, reply and we'll sort it out.\n\n{{payment_link}}\n\nBest,\nAccounts receivable"),
        };
        return JsonSerializer.Serialize(new { subject, body }, Json);
    }

    private static string RenewalBrief(string factsJson)
    {
        var f = Parse(factsJson);
        var parts = new List<string>();
        var days = Num(f, "daysToRenewal");
        if (days is >= 0 and <= 90) parts.Add($"{Str(f, "contract")} renews in {days:0} days ({Str(f, "renewalType")}, ARR {Money(Num(f, "arr"), Str(f, "currency"))})");
        if (f.TryGetProperty("seatGrowth", out var g) && g.ValueKind == JsonValueKind.Array && g.GetArrayLength() > 0)
        {
            var x = g[0];
            parts.Add($"seats grew from {Num(x, "from"):0} to {Num(x, "to"):0} ({Str(x, "itemName")}) — an expansion signal");
        }

        if (f.TryGetProperty("overdue", out var o) && o.ValueKind == JsonValueKind.Object)
        {
            parts.Add($"{Num(o, "invoices"):0} overdue invoice(s) totalling {Money(Num(o, "amount"), Str(f, "currency"))}, oldest {Num(o, "oldestDaysOverdue"):0} days");
        }

        var next = o.ValueKind == JsonValueKind.Object ? "Resolve the overdue balance with finance before the renewal conversation."
            : days is >= 0 and <= 90 ? "Book a renewal review and propose a multi-year option."
            : "Reach out about an expansion package for the extra seats.";
        return JsonSerializer.Serialize(new { brief = $"(mock) {Str(f, "company")}: {string.Join("; ", parts)}.", nextAction = next }, Json);
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private sealed record Step(string? Text, List<(string Name, Dictionary<string, object?> Args)> Calls)
    {
        public static Step Say(string text) => new(text, []);
        public static Step Call(string name, Dictionary<string, object?> args) => new(null, [(name, args)]);
    }

    /// <summary>The current user turn: the last user message plus tool results that followed it.</summary>
    private sealed class Turn
    {
        public string System { get; private init; } = "";
        public string UserText { get; private init; } = "";
        private Dictionary<string, JsonElement> Results { get; init; } = [];

        public JsonElement? Result(string tool) => Results.TryGetValue(tool, out var r) ? r : null;

        public static Turn From(List<ChatMessage> messages)
        {
            var lastUser = messages.FindLastIndex(m => m.Role == ChatRole.User);
            var names = new Dictionary<string, string>();
            var results = new Dictionary<string, JsonElement>();
            foreach (var content in messages.Skip(lastUser + 1).SelectMany(m => m.Contents))
            {
                if (content is FunctionCallContent call) names[call.CallId] = call.Name;
                if (content is FunctionResultContent result && names.TryGetValue(result.CallId, out var name))
                {
                    results[name] = result.Result is JsonElement e ? e : JsonSerializer.SerializeToElement(result.Result, Json);
                }
            }

            return new Turn
            {
                System = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text)),
                UserText = lastUser >= 0 ? messages[lastUser].Text : "",
                Results = results,
            };
        }
    }

    private static JsonElement Parse(string json)
    {
        try { return JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { return JsonDocument.Parse("{}").RootElement; }
    }

    private static bool TryProp(JsonElement e, string name, out JsonElement value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object) return false;
        foreach (var p in e.EnumerateObject())
        {
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        }

        return false;
    }

    private static string? Str(JsonElement e, string name) =>
        TryProp(e, name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Null or JsonValueKind.Undefined => null, _ => v.ToString() } : null;

    private static decimal Num(JsonElement e, string name) =>
        TryProp(e, name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal()
        : TryProp(e, name, out v) && v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), CultureInfo.InvariantCulture, out var d) ? d : 0;

    private static bool Bool(JsonElement e, string name) => TryProp(e, name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string Join(JsonElement e, string name) =>
        TryProp(e, name, out var v) && v.ValueKind == JsonValueKind.Array ? string.Join("; ", v.EnumerateArray().Select(x => x.GetString())) : "";

    private static string Cell(JsonElement value, string? currency) => value.ValueKind == JsonValueKind.Number ? Money(value.GetDecimal(), currency) : value.ToString();

    private static string Money(decimal amount, string? currency) =>
        (currency ?? "USD") == "USD" ? amount.ToString("$#,##0", CultureInfo.InvariantCulture) : $"{amount.ToString("#,##0", CultureInfo.InvariantCulture)} {currency}";

    private static string DateText(string? iso) =>
        DateTime.TryParse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d.ToString("MMM d, yyyy", CultureInfo.InvariantCulture) : iso ?? "";

    [GeneratedRegex(@"Current deal id: ([0-9a-fA-F-]{36})")]
    private static partial Regex DealIdPattern();

    [GeneratedRegex(@"\bfor ([A-Z][\w&.'-]*(?: [A-Z][\w&.'-]*)*)")]
    private static partial Regex CompanyPattern();

    [GeneratedRegex(@"(\d+)\s*(?:x\s*)?(pro|enterprise|starter)\b")]
    private static partial Regex SeatPattern();

    [GeneratedRegex(@"(\d+(?:\.\d+)?)\s*%\s*(?:discount|off)|discount of (\d+(?:\.\d+)?)\s*%")]
    private static partial Regex DiscountPattern();

    [GeneratedRegex(@"last (\d+) months?")]
    private static partial Regex LastMonthsPattern();

    [GeneratedRegex(@"\bq([1-4])(?:\s+(\d{4}))?\b")]
    private static partial Regex QuarterPattern();

    [GeneratedRegex(@"\b(?:for|by) ([A-Z][a-z]+(?: [A-Z][a-z]+)?)")]
    private static partial Regex RepPattern();

    [GeneratedRegex(@"INV-?(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex InvoicePattern();

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
