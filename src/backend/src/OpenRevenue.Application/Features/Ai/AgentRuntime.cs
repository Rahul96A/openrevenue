using FluentValidation;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Ai;

/// <summary>Server-sent events for the chat panels. <see cref="Type"/> is the SSE event name.</summary>
public sealed record AgentEvent(string Type, object Data)
{
    public static AgentEvent Conversation(Guid id) => new("conversation", new { id });
    public static AgentEvent Delta(string text) => new("delta", new { text });
    public static AgentEvent Tool(string name, string label, string status, string? summary = null) => new("tool", new { name, label, status, summary });
    public static AgentEvent Attachment(AgentAttachment attachment) => new("attachment", attachment);
    public static AgentEvent Error(string message, string code) => new("error", new { message, code });
    public static AgentEvent Done(Guid messageId) => new("done", new { messageId });
}

/// <summary>
/// Structured output shown with a reply. Proposals are suggestions only: the UI shows them with an
/// "AI suggestion — review before …" label and a button that calls the regular, authorised API.
/// </summary>
public sealed record AgentAttachment(string Kind, object Payload);

public sealed record ToolCallRecord(string Name, string Label, string Status, string? Summary, long DurationMs);

/// <summary>Who is asking and about what. Subject ids scope the tools (a deal page, a quote link, a portal company).</summary>
public sealed record AgentContext(
    AgentKind Kind,
    Guid TenantId,
    Guid? UserId,
    string ActorName,
    IReadOnlyList<string> Roles,
    Guid? DealId = null,
    Guid? QuoteId = null,
    Guid? CompanyId = null,
    string? SubjectKey = null);

public sealed record AgentRequest(AgentContext Context, Guid? ConversationId, string Message);

/// <summary>An agent: a system prompt plus typed tools that call Application services.</summary>
public interface IAgent
{
    AgentKind Kind { get; }

    /// <summary>Roles allowed to use the agent (empty = the public quote-link chat).</summary>
    IReadOnlyList<string> AllowedRoles { get; }

    Task<string> BuildSystemPromptAsync(AgentContext context, CancellationToken ct);

    IReadOnlyList<AIFunction> BuildTools(AgentContext context, AgentToolRecorder recorder);
}

/// <summary>
/// Per-run tool bookkeeping: every call is checked against the agent's roles, timed, logged to the
/// <see cref="ActivityLog"/> as an <see cref="ActivityKind.AiAction"/>, and reported to the chat UI.
/// </summary>
public sealed class AgentToolRecorder(AgentContext context, IReadOnlyList<string> allowedRoles, IAppDbContext db, TimeProvider clock, ILogger logger)
{
    private readonly Channel<AgentEvent> _events = Channel.CreateUnbounded<AgentEvent>();
    private readonly List<ToolCallRecord> _calls = [];
    private readonly List<AgentAttachment> _attachments = [];

    public IReadOnlyList<ToolCallRecord> Calls => _calls;
    public IReadOnlyList<AgentAttachment> Attachments => _attachments;
    internal ChannelReader<AgentEvent> Events => _events.Reader;

    public void Attach(string kind, object payload)
    {
        var attachment = new AgentAttachment(kind, payload);
        _attachments.Add(attachment);
        _events.Writer.TryWrite(AgentEvent.Attachment(attachment));
    }

    /// <summary>Wraps a tool so it is authorised, logged and reported. Failures are returned to the model as an error message.</summary>
    public AIFunction Wrap(AIFunction tool, string label, Func<IDictionary<string, object?>, (Guid? CompanyId, Guid? DealId)>? scope = null) =>
        new LoggedFunction(tool, label, this, scope);

    internal async ValueTask<object?> InvokeAsync(AIFunction inner, string label, AIFunctionArguments arguments,
        Func<IDictionary<string, object?>, (Guid? CompanyId, Guid? DealId)>? scope, CancellationToken ct)
    {
        _events.Writer.TryWrite(AgentEvent.Tool(inner.Name, label, "started"));
        var watch = Stopwatch.StartNew();
        string status = "done", summary;
        object? result;
        try
        {
            if (allowedRoles.Count > 0 && !allowedRoles.Any(context.Roles.Contains))
            {
                throw new ForbiddenException("This assistant isn't available for your role.");
            }

            result = await inner.InvokeAsync(arguments, ct);
            summary = Summarise(result);
        }
        catch (Exception ex) when (ex is BusinessRuleException or NotFoundException or ForbiddenException or ValidationException or ArgumentException or JsonException)
        {
            status = "failed";
            summary = ex.Message;
            result = new { error = ex.Message };
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not AiBudgetExceededException)
        {
            logger.LogError(ex, "AI tool {Tool} failed", inner.Name);
            status = "failed";
            summary = "The tool failed unexpectedly.";
            result = new { error = summary };
        }

        watch.Stop();
        _calls.Add(new ToolCallRecord(inner.Name, label, status, summary, watch.ElapsedMilliseconds));
        _events.Writer.TryWrite(AgentEvent.Tool(inner.Name, label, status, summary));

        var (companyId, dealId) = scope?.Invoke(arguments) ?? (context.CompanyId, context.DealId);
        db.Activities.Add(new ActivityLog
        {
            Kind = ActivityKind.AiAction,
            Subject = $"{AgentLabels.Name(context.Kind)} used {label}",
            Body = $"{inner.Name}({ArgumentsSummary(arguments)}) → {status}: {summary}",
            CompanyId = companyId ?? context.CompanyId,
            DealId = dealId ?? context.DealId,
            ActorId = context.UserId,
            ActorName = context.ActorName,
            OccurredAt = clock.GetUtcNow(),
        });
        return result;
    }

    internal void Complete() => _events.Writer.TryComplete();

    private static string Summarise(object? result)
    {
        var json = result is string s ? s : JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions);
        return json.Length <= 160 ? json : json[..157] + "…";
    }

    private static string ArgumentsSummary(AIFunctionArguments arguments)
    {
        var text = string.Join(", ", arguments.Select(a => $"{a.Key}: {Convert.ToString(a.Value) ?? "null"}"));
        return text.Length <= 300 ? text : text[..297] + "…";
    }

    private sealed class LoggedFunction(AIFunction inner, string label, AgentToolRecorder recorder,
        Func<IDictionary<string, object?>, (Guid? CompanyId, Guid? DealId)>? scope) : DelegatingAIFunction(inner)
    {
        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            recorder.InvokeAsync(InnerFunction, label, arguments, scope, cancellationToken);
    }
}

public static class AgentLabels
{
    public static string Name(AgentKind kind) => kind switch
    {
        AgentKind.QuoteCopilot => "Quote Copilot",
        AgentKind.ClosingAgent => "Closing Agent",
        AgentKind.BillingAgent => "Billing Agent",
        AgentKind.Collections => "Collections Agent",
        AgentKind.RenewalSignals => "Renewal Signals",
        AgentKind.DataQa => "Data Q&A",
        _ => kind.ToString(),
    };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static string Cadence(Domain.Catalog.BillingPeriod? period) => period switch
    {
        Domain.Catalog.BillingPeriod.Monthly => "per month",
        Domain.Catalog.BillingPeriod.Quarterly => "per quarter",
        _ => "per year",
    };
}

/// <summary>
/// Runs one user turn: loads the conversation, streams the model's reply through the cost-guarded client (which
/// executes tool calls), and persists both messages with the tools used and any attachments.
/// </summary>
public sealed class AgentRunner(
    IEnumerable<IAgent> agents, IChatClient chat, IAppDbContext db, TimeProvider clock, ILogger<AgentRunner> logger)
{
    private const int HistoryMessages = 10;

    public async IAsyncEnumerable<AgentEvent> StreamAsync(AgentRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var agent = agents.Single(a => a.Kind == request.Context.Kind);
        if (agent.AllowedRoles.Count > 0 && !agent.AllowedRoles.Any(request.Context.Roles.Contains))
        {
            throw new ForbiddenException("This assistant isn't available for your role.");
        }

        var conversation = await LoadConversationAsync(request, ct);
        yield return AgentEvent.Conversation(conversation.Id);

        var recorder = new AgentToolRecorder(request.Context, agent.AllowedRoles, db, clock, logger);
        var output = Channel.CreateUnbounded<AgentEvent>();
        var producer = ProduceAsync(agent, request, conversation, recorder, output.Writer, ct);

        await foreach (var e in output.Reader.ReadAllAsync(ct))
        {
            yield return e;
        }

        await producer;
    }

    private async Task ProduceAsync(IAgent agent, AgentRequest request, AiConversation conversation, AgentToolRecorder recorder, ChannelWriter<AgentEvent> output, CancellationToken ct)
    {
        var reply = new System.Text.StringBuilder();
        var now = clock.GetUtcNow();
        try
        {
            var history = await db.AiMessages.AsNoTracking()
                .Where(m => m.ConversationId == conversation.Id)
                .OrderByDescending(m => m.CreatedAt).Take(HistoryMessages)
                .ToListAsync(ct);
            var messages = new List<ChatMessage> { new(ChatRole.System, await agent.BuildSystemPromptAsync(request.Context, ct)) };
            messages.AddRange(history.OrderBy(m => m.CreatedAt).Select(m => new ChatMessage(m.Role == "user" ? ChatRole.User : ChatRole.Assistant, m.Content)));
            messages.Add(new ChatMessage(ChatRole.User, request.Message));

            var options = AiCallContext.ChatOptions(agent.Kind, [.. agent.BuildTools(request.Context, recorder)]);
            await foreach (var update in chat.GetStreamingResponseAsync(messages, options, ct))
            {
                while (recorder.Events.TryRead(out var toolEvent))
                {
                    await output.WriteAsync(toolEvent, ct);
                }

                if (!string.IsNullOrEmpty(update.Text))
                {
                    reply.Append(update.Text);
                    await output.WriteAsync(AgentEvent.Delta(update.Text), ct);
                }
            }

            recorder.Complete();
            while (recorder.Events.TryRead(out var toolEvent))
            {
                await output.WriteAsync(toolEvent, ct);
            }
        }
        catch (AiBudgetExceededException ex)
        {
            await output.WriteAsync(AgentEvent.Error(ex.Message, "ai_budget_reached"), ct);
            if (reply.Length == 0) reply.Append(ex.Message);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "{Agent} failed", agent.Kind);
            const string message = "Sorry — the assistant ran into a problem. Please try again.";
            await output.WriteAsync(AgentEvent.Error(message, "ai_error"), CancellationToken.None);
            if (reply.Length == 0) reply.Append(message);
        }
        finally
        {
            var userMessage = new AiMessage { ConversationId = conversation.Id, Role = "user", Content = request.Message, CreatedAt = now };
            var assistantMessage = new AiMessage
            {
                ConversationId = conversation.Id,
                Role = "assistant",
                Content = reply.Length > 0 ? reply.ToString() : "(no reply)",
                ToolCallsJson = recorder.Calls.Count > 0 ? JsonSerializer.Serialize(recorder.Calls, AgentLabels.Json) : null,
                AttachmentJson = recorder.Attachments.Count > 0 ? JsonSerializer.Serialize(recorder.Attachments, AgentLabels.Json) : null,
                CreatedAt = clock.GetUtcNow(),
            };
            db.AiMessages.AddRange(userMessage, assistantMessage);
            await db.SaveChangesAsync(CancellationToken.None); // keep the transcript and the tool-call audit trail
            await output.WriteAsync(AgentEvent.Done(assistantMessage.Id), CancellationToken.None);
            output.TryComplete();
        }
    }

    private async Task<AiConversation> LoadConversationAsync(AgentRequest request, CancellationToken ct)
    {
        var c = request.Context;
        if (request.ConversationId is { } id)
        {
            var existing = await db.AiConversations.SingleOrDefaultAsync(x => x.Id == id && x.Agent == c.Kind, ct);
            // A conversation belongs to its user (staff, portal) or to its subject (anonymous quote-link chat).
            if (existing is not null && existing.UserId == c.UserId && existing.SubjectKey == c.SubjectKey)
            {
                return existing;
            }
        }

        var conversation = new AiConversation
        {
            Agent = c.Kind,
            UserId = c.UserId,
            SubjectKey = c.SubjectKey,
            Title = request.Message.Length <= 80 ? request.Message : request.Message[..77] + "…",
        };
        db.AiConversations.Add(conversation);
        await db.SaveChangesAsync(ct);
        return conversation;
    }
}
