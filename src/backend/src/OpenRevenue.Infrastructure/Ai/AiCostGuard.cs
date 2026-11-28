using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Ai;

/// <summary>
/// Spend accounting shared by the chat and embedding guards: budget checks with in-flight reservations, usage rows
/// and the prompt cache. Writes go through their own DbContext scope so a model call never flushes business changes.
/// </summary>
public sealed class AiSpendLedger(IServiceScopeFactory scopes, IOptions<AiOptions> options, TimeProvider clock, ILogger<AiSpendLedger> logger) : IAiBudget
{
    private static readonly object Gate = new();
    private static decimal _reservedUsd;

    private AiOptions Options => options.Value;

    public async Task<AiBudgetStatus> GetStatusAsync(CancellationToken cancellationToken)
    {
        var dayStart = DayStart();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var total = await db.AiUsages.SumAsync(u => u.CostUsd, cancellationToken);
        var today = await db.AiUsages.Where(u => u.CreatedAt >= dayStart)
            .GroupBy(_ => 1)
            .Select(g => new { Cost = g.Sum(u => u.CostUsd), Calls = g.Count(), Cached = g.Count(u => u.Cached) })
            .SingleOrDefaultAsync(cancellationToken);
        return new AiBudgetStatus(Options.Mode.ToString(), Options.EffectiveChatModel, today?.Cost ?? 0, total, Options.DailyCapUsd, Options.TotalCapUsd, today?.Calls ?? 0, today?.Cached ?? 0);
    }

    /// <summary>Reserves the worst-case cost of a call, or throws when it could break a cap.</summary>
    public async Task<IDisposable> ReserveAsync(decimal worstCaseUsd, CancellationToken ct)
    {
        var status = await GetStatusAsync(ct);
        lock (Gate)
        {
            if (status.SpentTodayUsd + _reservedUsd + worstCaseUsd > Options.DailyCapUsd || status.SpentTotalUsd + _reservedUsd + worstCaseUsd > Options.TotalCapUsd)
            {
                logger.LogWarning("AI call refused by AiCostGuard: today {Today:0.0000} / {Daily}, total {Total:0.0000} / {TotalCap}, call worst case {Worst:0.0000}",
                    status.SpentTodayUsd, Options.DailyCapUsd, status.SpentTotalUsd, Options.TotalCapUsd, worstCaseUsd);
                throw new AiBudgetExceededException(AiBudgetExceededException.FriendlyMessage);
            }

            _reservedUsd += worstCaseUsd;
        }

        return new Reservation(worstCaseUsd);
    }

    public async Task RecordAsync(AiUsage usage, CancellationToken ct)
    {
        usage.CreatedAt = clock.GetUtcNow();
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.AiUsages.Add(usage);
        await db.SaveChangesAsync(CancellationToken.None); // spend is recorded even if the caller cancels
        if (usage.CostUsd > 0)
        {
            logger.LogInformation("AI {Agent} {Operation} {Model}: {In}+{Out} tokens, ${Cost:0.000000}", usage.Agent, usage.Operation, usage.Model, usage.InputTokens, usage.OutputTokens, usage.CostUsd);
        }
    }

    public async Task<string?> GetCachedAsync(string key, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = clock.GetUtcNow();
        return await db.AiCacheEntries.AsNoTracking().Where(c => c.Key == key && c.ExpiresAt > now).Select(c => c.ResponseJson).FirstOrDefaultAsync(ct);
    }

    public async Task SetCachedAsync(string key, string model, string json, CancellationToken ct)
    {
        if (Options.CacheHours <= 0)
        {
            return;
        }

        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var now = clock.GetUtcNow();
            await db.AiCacheEntries.Where(c => c.Key == key || c.ExpiresAt < now).ExecuteDeleteAsync(ct);
            db.AiCacheEntries.Add(new AiCacheEntry { Key = key, Model = model, ResponseJson = json, CreatedAt = now, ExpiresAt = now.AddHours(Options.CacheHours) });
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            logger.LogDebug(ex, "AI cache write skipped (concurrent write of the same key)");
        }
    }

    private DateTimeOffset DayStart()
    {
        var now = clock.GetUtcNow();
        return new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
    }

    private sealed class Reservation(decimal amount) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
            {
                lock (Gate)
                {
                    _reservedUsd -= amount;
                }
            }
        }
    }

    /// <summary>~4 characters per token: deliberately simple, used only when the provider reports no usage.</summary>
    public static int EstimateTokens(string text) => Math.Max(1, (int)Math.Ceiling(text.Length / 4.0));
}

/// <summary>
/// AiCostGuard for chat. Sits inside the function-invocation loop, so every model round trip is checked: caps the
/// output tokens, serves identical prompts from the cache, refuses calls that could break a cap, and records the
/// priced usage of each call.
/// </summary>
public sealed class AiCostGuardChatClient(
    IChatClient inner, AiSpendLedger ledger, IOptions<AiOptions> options, ITenantContext tenant, ICurrentUser user) : DelegatingChatClient(inner)
{
    private static readonly JsonSerializerOptions Json = AIJsonUtilities.DefaultOptions;

    private AiOptions Options => options.Value;

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var prepared = Prepare(chatOptions);
        var (agent, model, key, promptTokens) = Describe(list, prepared);

        if (await ledger.GetCachedAsync(key, cancellationToken) is { } cached && JsonSerializer.Deserialize<ChatResponse>(cached, Json) is { } hit)
        {
            await Record(agent, model, promptTokens, 0, cached: true, estimated: true, cancellationToken);
            return hit;
        }

        using var _ = await ledger.ReserveAsync(Options.Cost(model, promptTokens, prepared.MaxOutputTokens!.Value), cancellationToken);
        var response = await base.GetResponseAsync(list, prepared, cancellationToken);
        var (input, output, estimated) = Tokens(response.Usage, promptTokens, response.Text);
        await Record(agent, model, input, output, cached: false, estimated, cancellationToken);
        await ledger.SetCachedAsync(key, model, JsonSerializer.Serialize(response, Json), cancellationToken);
        return response;
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages, ChatOptions? chatOptions = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        var prepared = Prepare(chatOptions);
        var (agent, model, key, promptTokens) = Describe(list, prepared);

        if (await ledger.GetCachedAsync(key, cancellationToken) is { } cached && JsonSerializer.Deserialize<ChatResponse>(cached, Json) is { } hit)
        {
            await Record(agent, model, promptTokens, 0, cached: true, estimated: true, cancellationToken);
            foreach (var update in hit.ToChatResponseUpdates())
            {
                yield return update;
            }

            yield break;
        }

        var updates = new List<ChatResponseUpdate>();
        using (await ledger.ReserveAsync(Options.Cost(model, promptTokens, prepared.MaxOutputTokens!.Value), cancellationToken))
        {
            await foreach (var update in base.GetStreamingResponseAsync(list, prepared, cancellationToken))
            {
                updates.Add(update);
                yield return update;
            }

            var response = updates.ToChatResponse();
            var (input, output, estimated) = Tokens(response.Usage, promptTokens, response.Text);
            await Record(agent, model, input, output, cached: false, estimated, cancellationToken);
            await ledger.SetCachedAsync(key, model, JsonSerializer.Serialize(response, Json), cancellationToken);
        }
    }

    private ChatOptions Prepare(ChatOptions? chatOptions)
    {
        var prepared = chatOptions?.Clone() ?? new ChatOptions();
        // Every call gets an output cap (default 600), never higher than configured.
        prepared.MaxOutputTokens = Math.Min(prepared.MaxOutputTokens ?? Options.MaxOutputTokens, Options.MaxOutputTokens);
        return prepared;
    }

    private (AgentKind Agent, string Model, string Key, int PromptTokens) Describe(List<ChatMessage> messages, ChatOptions prepared)
    {
        var agent = AiCallContext.AgentOf(prepared.AdditionalProperties, AgentKind.QuoteCopilot);
        var model = Options.EffectiveChatModel;
        var prompt = JsonSerializer.Serialize(messages, Json);
        var tools = string.Join('|', (prepared.Tools ?? []).Select(t => $"{t.Name}:{t.Description}:{(t as AIFunction)?.JsonSchema}"));
        var material = $"{tenant.TenantId}\n{model}\n{agent}\n{prepared.MaxOutputTokens}\n{prepared.ResponseFormat?.GetType().Name}\n{tools}\n{prompt}";
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(material)));
        return (agent, model, key, AiSpendLedger.EstimateTokens(prompt + tools));
    }

    private static (int Input, int Output, bool Estimated) Tokens(UsageDetails? usage, int promptEstimate, string text) =>
        usage is { InputTokenCount: { } i, OutputTokenCount: { } o }
            ? ((int)i, (int)o, false)
            : (promptEstimate, AiSpendLedger.EstimateTokens(text), true);

    private Task Record(AgentKind agent, string model, int input, int output, bool cached, bool estimated, CancellationToken ct) =>
        ledger.RecordAsync(new AiUsage
        {
            TenantId = tenant.TenantId,
            UserId = user.UserId,
            Agent = agent,
            Operation = AiOperation.Chat,
            Model = model,
            InputTokens = input,
            OutputTokens = output,
            CostUsd = cached ? 0 : Options.Cost(model, input, output),
            Cached = cached,
            Estimated = estimated,
        }, ct);
}

/// <summary>AiCostGuard for embeddings: same caps, pricing and usage rows (no output tokens).</summary>
public sealed class AiCostGuardEmbeddingGenerator(
    IEmbeddingGenerator<string, Embedding<float>> inner, AiSpendLedger ledger, IOptions<AiOptions> options, ITenantContext tenant, ICurrentUser user)
    : DelegatingEmbeddingGenerator<string, Embedding<float>>(inner)
{
    public override async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values, EmbeddingGenerationOptions? embeddingOptions = null, CancellationToken cancellationToken = default)
    {
        var inputs = values.ToList();
        var model = options.Value.EffectiveEmbeddingModel;
        var estimate = inputs.Sum(AiSpendLedger.EstimateTokens);
        var prepared = embeddingOptions?.Clone() ?? AiCallContext.EmbeddingOptions();
        prepared.Dimensions = AiCallContext.EmbeddingDimensions;

        using var _ = await ledger.ReserveAsync(options.Value.Cost(model, estimate, 0), cancellationToken);
        var result = await base.GenerateAsync(inputs, prepared, cancellationToken);
        var input = (int?)result.Usage?.InputTokenCount ?? estimate;
        await ledger.RecordAsync(new AiUsage
        {
            TenantId = tenant.TenantId,
            UserId = user.UserId,
            Agent = AiCallContext.AgentOf(prepared.AdditionalProperties, AgentKind.Embeddings),
            Operation = AiOperation.Embedding,
            Model = model,
            InputTokens = input,
            CostUsd = options.Value.Cost(model, input, 0),
            Estimated = result.Usage?.InputTokenCount is null,
        }, cancellationToken);
        return result;
    }
}
