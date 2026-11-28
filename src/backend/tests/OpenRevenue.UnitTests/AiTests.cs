using Microsoft.Extensions.AI;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Features.Ai;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Infrastructure.Ai;

namespace OpenRevenue.UnitTests;

public sealed class AiTests
{
    [Fact]
    public void Cost_uses_per_model_rates_per_million_tokens()
    {
        var options = new AiOptions { Rates = { ["gpt-4o-mini"] = new ModelRate { InputPerMillionUsd = 0.15m, OutputPerMillionUsd = 0.60m } } };
        Assert.Equal(0.000750m, options.Cost("gpt-4o-mini", 1000, 1000));
        Assert.Equal(0.00042m, options.Cost("gpt-4o-mini", 2000, 200));
        Assert.Equal(0m, options.Cost(AiOptions.MockChatModel, 100_000, 100_000)); // Mock is free unless a rate is set
        Assert.Throws<InvalidOperationException>(() => options.Cost("unpriced-model", 1, 1));
    }

    [Fact]
    public void Budget_status_is_exhausted_at_either_cap()
    {
        Assert.False(new AiBudgetStatus("Azure", "m", 0.10m, 1.00m, 0.75m, 8m, 3, 0).IsExhausted);
        Assert.True(new AiBudgetStatus("Azure", "m", 0.75m, 1.00m, 0.75m, 8m, 3, 0).IsExhausted);
        Assert.True(new AiBudgetStatus("Azure", "m", 0.01m, 8.00m, 0.75m, 8m, 3, 0).IsExhausted);
    }

    [Theory]
    [InlineData(0, 0, 1.0)]
    [InlineData(2, 1, 1.75)]
    [InlineData(20, 5, 3.0)]
    public void Collections_risk_grows_with_late_history_and_is_capped(int late, int otherOverdue, double expected) =>
        Assert.Equal((decimal)expected, CollectionsRules.Risk(late, otherOverdue));

    [Fact]
    public void Collections_priority_is_amount_times_days_times_risk()
    {
        Assert.Equal(300m, CollectionsRules.Priority(1000m, 30, 1m));
        Assert.True(CollectionsRules.Priority(5000m, 10, 1m) > CollectionsRules.Priority(1000m, 30, 1m));
        Assert.True(CollectionsRules.Priority(1000m, 30, 2m) > CollectionsRules.Priority(1000m, 30, 1m));
    }

    [Theory]
    [InlineData(5, null, DunningTone.Friendly)]
    [InlineData(20, null, DunningTone.Firm)]
    [InlineData(60, null, DunningTone.Final)]
    [InlineData(5, DunningTone.Friendly, DunningTone.Firm)]
    [InlineData(20, DunningTone.Firm, DunningTone.Final)]
    [InlineData(60, DunningTone.Final, DunningTone.Final)]
    [InlineData(60, DunningTone.Friendly, DunningTone.Final)]
    public void Dunning_tone_escalates_and_never_softens(int days, DunningTone? last, DunningTone expected) =>
        Assert.Equal(expected, CollectionsRules.Tone(days, last));

    [Fact]
    public void Email_json_is_parsed_from_model_output_with_a_template_fallback()
    {
        var parsed = EmailText.Parse("Sure! {\"subject\":\"Reminder: INV-1\",\"body\":\"Hi Pat, please pay.\"} Thanks");
        Assert.Equal(("Reminder: INV-1", "Hi Pat, please pay."), (parsed!.Subject, parsed.Body));
        Assert.Null(EmailText.Parse("no json here"));
        Assert.Null(EmailText.Parse("{\"subject\":\"\",\"body\":\"x\"}"));

        var fallback = EmailText.Fallback(new { invoice = "INV-7", contactFirstName = "Ana", amountDue = 120m, currency = "USD", daysOverdue = 40 }, DunningTone.Firm);
        Assert.Contains("INV-7", fallback.Subject);
        Assert.Contains(CollectionsRules.PaymentLinkPlaceholder, fallback.Body);
    }

    [Fact]
    public void Knowledge_chunks_pack_paragraphs_without_splitting_them()
    {
        var paragraph = new string('a', 500);
        var chunks = KnowledgeService.Chunk($"{paragraph}\n\n{paragraph}\n\nshort");
        Assert.Equal(2, chunks.Count);
        Assert.Equal(paragraph, chunks[0]);
        Assert.Equal($"{paragraph}\n\nshort", chunks[1]);
        Assert.Single(KnowledgeService.Chunk("one\n\ntwo"));
    }

    [Fact]
    public void Mock_embeddings_are_normalised_deterministic_and_lexically_meaningful()
    {
        var a = MockEmbeddingGenerator.Embed("Is customer data encrypted at rest?");
        Assert.Equal(AiCallContext.EmbeddingDimensions, a.Length);
        Assert.Equal(1.0, Math.Sqrt(a.Sum(x => (double)x * x)), 3);
        Assert.Equal(a, MockEmbeddingGenerator.Embed("Is customer data encrypted at rest?"));

        var security = MockEmbeddingGenerator.Embed("All customer data is encrypted in transit and at rest with AES-256.");
        var refunds = MockEmbeddingGenerator.Embed("We don't offer refunds for partial billing periods.");
        Assert.True(Cosine(a, security) > Cosine(a, refunds));
    }

    [Fact]
    public async Task Mock_quote_copilot_calls_tools_like_a_model_would()
    {
        var mock = new MockChatClient(TimeProvider.System);
        var tools = new List<AITool>
        {
            AIFunctionFactory.Create((string companyName) => "[]", "find_deals"),
            AIFunctionFactory.Create((Guid dealId, ProposedLine[] lines) => "{}", "propose_quote"),
        };
        var options = AiCallContext.ChatOptions(AgentKind.QuoteCopilot, tools);

        var first = await mock.GetResponseAsync([new ChatMessage(ChatRole.User, "Create a quote for Acme: 25 Pro seats annual, 20% discount, add onboarding")], options);
        var call = Assert.Single(first.Messages[0].Contents.OfType<FunctionCallContent>());
        Assert.Equal(("find_deals", "Acme"), (call.Name, call.Arguments!["companyName"]?.ToString()));

        var dealId = Guid.NewGuid();
        var withDeal = new List<ChatMessage>
        {
            new(ChatRole.System, $"Current deal id: {dealId} — \"Pro seats expansion\" for Acme Corporation."),
            new(ChatRole.User, "25 pro seats, 20% off, plus onboarding"),
        };
        var second = await mock.GetResponseAsync(withDeal, options);
        var propose = Assert.Single(second.Messages[0].Contents.OfType<FunctionCallContent>());
        Assert.Equal("propose_quote", propose.Name);
        var lines = Assert.IsType<List<Dictionary<string, object?>>>(propose.Arguments!["lines"]);
        Assert.Equal(["OR-PRO", "OR-ONBOARD"], lines.Select(l => l["sku"]));
        Assert.Equal(20m, lines[0]["discountPercent"]);
        Assert.Equal(0m, lines[1]["discountPercent"]); // one-time services aren't discounted by default
    }

    private static double Cosine(float[] x, float[] y) => x.Zip(y).Sum(p => (double)p.First * p.Second);
}
