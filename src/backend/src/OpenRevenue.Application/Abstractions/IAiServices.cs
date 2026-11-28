using Microsoft.Extensions.AI;
using OpenRevenue.Domain.Ai;

namespace OpenRevenue.Application.Abstractions;

/// <summary>Spend against the hard caps (global: one Azure OpenAI deployment pays for every workspace).</summary>
public sealed record AiBudgetStatus(
    string Mode,
    string ChatModel,
    decimal SpentTodayUsd,
    decimal SpentTotalUsd,
    decimal DailyCapUsd,
    decimal TotalCapUsd,
    int CallsToday,
    int CacheHitsToday)
{
    public bool IsExhausted => SpentTodayUsd >= DailyCapUsd || SpentTotalUsd >= TotalCapUsd;
}

public interface IAiBudget
{
    Task<AiBudgetStatus> GetStatusAsync(CancellationToken cancellationToken);
}

/// <summary>Raised before a model call that could take spend past the daily or total cap. Nothing is sent to the model.</summary>
public sealed class AiBudgetExceededException(string message) : Exception(message)
{
    public const string FriendlyMessage = "AI budget reached. The assistant is paused until the budget resets — everything else keeps working.";
}

public sealed record VectorMatch(Guid ChunkId, Guid SourceId, string Title, string Content, double Similarity, Guid? CompanyId, Guid? DealId);

/// <summary>pgvector-backed similarity search over <see cref="KnowledgeChunk"/> embeddings (cosine distance).</summary>
public interface IVectorStore
{
    Task SetEmbeddingAsync(Guid chunkId, ReadOnlyMemory<float> embedding, CancellationToken cancellationToken);

    Task<IReadOnlyList<VectorMatch>> SearchAsync(KnowledgeSource source, ReadOnlyMemory<float> query, int take, CancellationToken cancellationToken);
}

/// <summary>Tags each model call with the agent that made it (attribution in <c>AiUsage</c>, Mock-mode behaviour).</summary>
public static class AiCallContext
{
    public const string AgentKey = "openrevenue.agent";
    public const int EmbeddingDimensions = 1536;

    public static ChatOptions ChatOptions(AgentKind agent, IList<AITool>? tools = null) => new()
    {
        Tools = tools,
        AdditionalProperties = new AdditionalPropertiesDictionary { [AgentKey] = agent.ToString() },
    };

    public static EmbeddingGenerationOptions EmbeddingOptions(AgentKind agent = AgentKind.Embeddings) => new()
    {
        Dimensions = EmbeddingDimensions,
        AdditionalProperties = new AdditionalPropertiesDictionary { [AgentKey] = agent.ToString() },
    };

    public static AgentKind AgentOf(AdditionalPropertiesDictionary? properties, AgentKind fallback) =>
        properties?.TryGetValue(AgentKey, out var value) == true && Enum.TryParse<AgentKind>(value?.ToString(), out var agent) ? agent : fallback;
}
