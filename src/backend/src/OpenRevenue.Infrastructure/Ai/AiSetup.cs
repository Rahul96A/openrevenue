using System.ClientModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenAI;
using OpenRevenue.Application.Abstractions;

using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Ai;

public static class AiSetup
{
    /// <summary>
    /// Model access: Azure OpenAI (one chat + one embeddings deployment) or the free Mock. Either way every call goes
    /// through AiCostGuard; the chat pipeline is function invocation (tool loop) → AiCostGuard → model, so each
    /// round trip of a tool loop is budget-checked, capped and priced.
    /// </summary>
    public static IServiceCollection AddAi(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AiOptions>()
            .Bind(configuration.GetSection(AiOptions.SectionName))
            .Validate(o => o.MaxOutputTokens is > 0 and <= 4000, "AI:MaxOutputTokens must be between 1 and 4000.")
            .Validate(o => o.DailyCapUsd >= 0 && o.TotalCapUsd >= 0, "AI caps can't be negative.")
            .Validate(o => o.Mode != AiMode.Azure || (Uri.TryCreate(o.Endpoint, UriKind.Absolute, out _) && !string.IsNullOrWhiteSpace(o.ApiKey)
                                                       && !string.IsNullOrWhiteSpace(o.ChatDeployment) && !string.IsNullOrWhiteSpace(o.EmbeddingDeployment)),
                "AI:Mode is Azure but AI:Endpoint, AI:ApiKey, AI:ChatDeployment or AI:EmbeddingDeployment is missing.")
            .Validate(o => o.Mode != AiMode.Azure || (o.Rates.ContainsKey(o.ChatModel) && o.Rates.ContainsKey(o.EmbeddingModel)),
                "AI:Rates must include the chat and embedding models so every call is priced.")
            .ValidateOnStart();

        services.AddSingleton<AiSpendLedger>();
        services.AddSingleton<IAiBudget>(sp => sp.GetRequiredService<AiSpendLedger>());
        services.AddScoped<PgVectorStore>();
        services.AddScoped<SqlServerVectorStore>();
        services.AddScoped<IVectorStore>(sp => DatabaseSetup.GetProvider(sp.GetRequiredService<IConfiguration>()) == DatabaseProvider.SqlServer
            ? sp.GetRequiredService<SqlServerVectorStore>()
            : sp.GetRequiredService<PgVectorStore>());

        services.AddSingleton<OpenAIClient>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<AiOptions>>().Value;
            // Azure OpenAI's v1 API is OpenAI-compatible: the deployment name is passed as the model.
            return new OpenAIClient(new ApiKeyCredential(o.ApiKey ?? "not-configured"), new OpenAIClientOptions
            {
                Endpoint = new Uri($"{(o.Endpoint ?? "https://localhost").TrimEnd('/')}/openai/v1/"),
                NetworkTimeout = TimeSpan.FromSeconds(60),
            });
        });

        services.AddChatClient(sp =>
            {
                var o = sp.GetRequiredService<IOptions<AiOptions>>().Value;
                return o.Mode == AiMode.Azure
                    ? sp.GetRequiredService<OpenAIClient>().GetChatClient(o.ChatDeployment).AsIChatClient()
                    : new MockChatClient(sp.GetRequiredService<TimeProvider>());
            }, ServiceLifetime.Scoped)
            .UseFunctionInvocation(configure: f =>
            {
                f.MaximumIterationsPerRequest = configuration.GetValue("AI:MaxToolRounds", 4);
                f.AllowConcurrentInvocation = false;
                f.IncludeDetailedErrors = false;
            })
            .Use((inner, sp) => new AiCostGuardChatClient(inner, sp.GetRequiredService<AiSpendLedger>(), sp.GetRequiredService<IOptions<AiOptions>>(),
                sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<ICurrentUser>()));

        services.AddEmbeddingGenerator<string, Embedding<float>>(sp =>
            {
                var o = sp.GetRequiredService<IOptions<AiOptions>>().Value;
                return o.Mode == AiMode.Azure
                    ? sp.GetRequiredService<OpenAIClient>().GetEmbeddingClient(o.EmbeddingDeployment).AsIEmbeddingGenerator()
                    : new MockEmbeddingGenerator();
            }, ServiceLifetime.Scoped)
            .Use((inner, sp) => new AiCostGuardEmbeddingGenerator(inner, sp.GetRequiredService<AiSpendLedger>(), sp.GetRequiredService<IOptions<AiOptions>>(),
                sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<ICurrentUser>()));

        return services;
    }

    public static void LogAiMode(this IServiceProvider services)
    {
        var o = services.GetRequiredService<IOptions<AiOptions>>().Value;
        services.GetRequiredService<ILoggerFactory>().CreateLogger("OpenRevenue.Ai").LogInformation(
            "AI mode {Mode} ({Model}); caps ${Daily}/day, ${Total} total; max {Tokens} output tokens per call",
            o.Mode, o.EffectiveChatModel, o.DailyCapUsd, o.TotalCapUsd, o.MaxOutputTokens);
    }
}
