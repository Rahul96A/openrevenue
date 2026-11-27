using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Cpq;

public enum GuardrailMetric
{
    /// <summary>Highest line discount on the quote, in percent.</summary>
    DiscountPercent = 0,

    /// <summary>First-year quote total in the quote currency.</summary>
    QuoteTotal = 1,
}

public enum GuardrailAction
{
    RequireApproval = 0,

    /// <summary>Hard limit: the quote can't be submitted or sent.</summary>
    Block = 1,
}

/// <summary>
/// A discount guardrail, e.g. "discount above 15% needs Finance approval" or "maximum discount 30%".
/// A rule triggers when the metric is strictly greater than <see cref="Threshold"/>.
/// </summary>
public sealed class DiscountRule : TenantEntity
{
    public required string Name { get; set; }
    public GuardrailMetric Metric { get; set; }
    public decimal Threshold { get; set; }
    public GuardrailAction Action { get; set; }

    /// <summary>Role that must approve (RequireApproval only).</summary>
    public string? ApproverRole { get; set; }

    /// <summary>Approval step; lower steps are decided first. Rules sharing a step and role merge into one approval.</summary>
    public int Step { get; set; } = 1;

    public bool IsActive { get; set; } = true;
}

public sealed record GuardrailViolation(string RuleName, string Message);

public sealed record RequiredApproval(int Step, string ApproverRole, IReadOnlyList<string> Reasons);

public sealed record GuardrailResult(IReadOnlyList<GuardrailViolation> Violations, IReadOnlyList<RequiredApproval> RequiredApprovals)
{
    public bool IsBlocked => Violations.Count > 0;
    public bool NeedsApproval => RequiredApprovals.Count > 0;
}

public static class Guardrails
{
    public static GuardrailResult Evaluate(IEnumerable<DiscountRule> rules, decimal maxDiscountPercent, decimal quoteTotal, string currency)
    {
        var violations = new List<GuardrailViolation>();
        var approvals = new List<(int Step, string Role, string Reason)>();

        foreach (var rule in rules.Where(r => r.IsActive))
        {
            var value = rule.Metric == GuardrailMetric.DiscountPercent ? maxDiscountPercent : quoteTotal;
            if (value <= rule.Threshold)
            {
                continue;
            }

            var describe = rule.Metric == GuardrailMetric.DiscountPercent
                ? $"discount of {value:0.##}% exceeds {rule.Threshold:0.##}%"
                : $"total of {quoteTotal:N0} {currency} exceeds {rule.Threshold:N0} {currency}";

            if (rule.Action == GuardrailAction.Block)
            {
                violations.Add(new GuardrailViolation(rule.Name, $"{rule.Name}: {describe}."));
            }
            else if (!string.IsNullOrWhiteSpace(rule.ApproverRole))
            {
                approvals.Add((rule.Step, rule.ApproverRole, $"{rule.Name} ({describe})"));
            }
        }

        var required = approvals
            .GroupBy(a => (a.Step, a.Role))
            .OrderBy(g => g.Key.Step)
            .Select(g => new RequiredApproval(g.Key.Step, g.Key.Role, g.Select(a => a.Reason).ToList()))
            .ToList();

        return new GuardrailResult(violations, required);
    }
}
