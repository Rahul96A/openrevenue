namespace OpenRevenue.Infrastructure.Ai;

public enum AiMode
{
    Mock = 0,
    Azure = 1,
}

public sealed class ModelRate
{
    public decimal InputPerMillionUsd { get; set; }
    public decimal OutputPerMillionUsd { get; set; }
}

/// <summary>
/// Azure OpenAI settings and the hard spend guard. Rates are per model name (not deployment name); a model without a
/// rate is refused at startup in Azure mode so spend can never be unpriced.
/// </summary>
public sealed class AiOptions
{
    public const string SectionName = "AI";

    public AiMode Mode { get; set; } = AiMode.Mock;

    /// <summary>Resource endpoint, e.g. https://my-resource.openai.azure.com (the v1 API path is added).</summary>
    public string? Endpoint { get; set; }

    public string? ApiKey { get; set; }
    public string? ChatDeployment { get; set; }
    public string? EmbeddingDeployment { get; set; }

    /// <summary>Underlying model of the chat deployment, used to look up its rate.</summary>
    public string ChatModel { get; set; } = "gpt-4.1-mini";

    public string EmbeddingModel { get; set; } = "text-embedding-3-small";

    public int MaxOutputTokens { get; set; } = 600;
    public decimal DailyCapUsd { get; set; } = 0.75m;
    public decimal TotalCapUsd { get; set; } = 8.00m;
    public int CacheHours { get; set; } = 24;

    /// <summary>Tool-call rounds allowed per user message (each round is one model call).</summary>
    public int MaxToolRounds { get; set; } = 4;

    public Dictionary<string, ModelRate> Rates { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public const string MockChatModel = "mock-chat";
    public const string MockEmbeddingModel = "mock-embedding";

    public string EffectiveChatModel => Mode == AiMode.Azure ? ChatModel : MockChatModel;
    public string EffectiveEmbeddingModel => Mode == AiMode.Azure ? EmbeddingModel : MockEmbeddingModel;

    /// <summary>Mock models cost nothing unless a rate is configured for them (tests do, to exercise the caps).</summary>
    public ModelRate RateFor(string model) =>
        Rates.TryGetValue(model, out var rate) ? rate
        : model is MockChatModel or MockEmbeddingModel ? new ModelRate()
        : throw new InvalidOperationException($"No AI rate configured for model '{model}'. Add AI:Rates:{model}.");

    public decimal Cost(string model, int inputTokens, int outputTokens)
    {
        var rate = RateFor(model);
        return decimal.Round((inputTokens * rate.InputPerMillionUsd + outputTokens * rate.OutputPerMillionUsd) / 1_000_000m, 6);
    }
}
