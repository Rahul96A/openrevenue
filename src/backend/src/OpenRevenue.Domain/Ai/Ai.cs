using OpenRevenue.Domain.Common;

namespace OpenRevenue.Domain.Ai;

/// <summary>The six agents. Each is a system prompt plus typed tools over Application services.</summary>
public enum AgentKind
{
    QuoteCopilot = 1,
    ClosingAgent = 2,
    BillingAgent = 3,
    Collections = 4,
    RenewalSignals = 5,
    DataQa = 6,

    /// <summary>Embeddings for retrieval (knowledge base, semantic note search).</summary>
    Embeddings = 99,
}

public enum AiOperation
{
    Chat = 0,
    Embedding = 1,
}

/// <summary>
/// One model call, priced with the configured per-model rates. Budget caps are global (one Azure OpenAI deployment
/// pays for every workspace), so this table is deliberately not tenant-filtered; <see cref="TenantId"/> is attribution.
/// </summary>
public sealed class AiUsage : Entity
{
    public Guid? TenantId { get; set; }
    public Guid? UserId { get; set; }
    public AgentKind Agent { get; set; }
    public AiOperation Operation { get; set; }
    public required string Model { get; set; }
    public int InputTokens { get; set; }
    public int OutputTokens { get; set; }
    public decimal CostUsd { get; set; }

    /// <summary>Answered from the 24h prompt cache: no model call, no cost.</summary>
    public bool Cached { get; set; }

    /// <summary>Token counts were estimated because the provider did not report usage.</summary>
    public bool Estimated { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Identical-prompt cache (24h by default). The key hashes tenant, model, messages, tools and options.</summary>
public sealed class AiCacheEntry : Entity
{
    public required string Key { get; set; }
    public required string Model { get; set; }
    public required string ResponseJson { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>A chat with an agent. Public (anonymous) chats are keyed by <see cref="SubjectKey"/>, e.g. the quote.</summary>
public sealed class AiConversation : TenantEntity
{
    public AgentKind Agent { get; set; }
    public Guid? UserId { get; set; }
    public string? SubjectKey { get; set; }
    public required string Title { get; set; }
    public List<AiMessage> Messages { get; set; } = [];
}

public sealed class AiMessage : TenantOwnedEntity
{
    public Guid ConversationId { get; set; }
    public required string Role { get; set; }
    public required string Content { get; set; }

    /// <summary>JSON array of the tools called while producing this reply (name, arguments summary, outcome).</summary>
    public string? ToolCallsJson { get; set; }

    /// <summary>JSON of structured output shown with the reply (proposal, report table + chart spec).</summary>
    public string? AttachmentJson { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

public enum KnowledgeSource
{
    Article = 0,
    Note = 1,
}

/// <summary>FAQ and terms the Closing Agent may cite. Hand-written seed content; editable by admins.</summary>
public sealed class KnowledgeArticle : TenantEntity
{
    public required string Title { get; set; }
    public required string Body { get; set; }
    public string Category { get; set; } = "General";
    public bool IsPublished { get; set; } = true;
}

/// <summary>
/// A retrievable text chunk. The embedding lives in a pgvector column (<c>embedding vector(1536)</c>) managed with SQL,
/// outside the EF model, and is searched by cosine distance.
/// </summary>
public sealed class KnowledgeChunk : TenantOwnedEntity
{
    public KnowledgeSource Source { get; set; }
    public Guid SourceId { get; set; }
    public required string Title { get; set; }
    public required string Content { get; set; }
    public required string ContentHash { get; set; }
    public Guid? CompanyId { get; set; }
    public Guid? DealId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public enum DunningTone
{
    Friendly = 0,
    Firm = 1,
    Final = 2,
}

public enum CollectionDraftStatus
{
    Pending = 0,
    Sent = 1,
    Dismissed = 2,
}

/// <summary>An AI-drafted dunning email waiting in the Collections inbox. Nothing is sent until a person approves it.</summary>
public sealed class CollectionDraft : TenantEntity
{
    public Guid InvoiceId { get; set; }
    public Guid CompanyId { get; set; }
    public required string ToEmail { get; set; }
    public string? ToName { get; set; }
    public required string Subject { get; set; }
    public required string Body { get; set; }
    public DunningTone Tone { get; set; }
    public int DaysOverdue { get; set; }
    public decimal AmountDue { get; set; }
    public decimal RiskFactor { get; set; }
    public decimal PriorityScore { get; set; }
    public required string Reasoning { get; set; }
    public CollectionDraftStatus Status { get; set; }
    public bool EditedByReviewer { get; set; }
    public Guid? ReviewedById { get; set; }
    public string? ReviewedByName { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
}

[Flags]
public enum AccountSignalKind
{
    None = 0,
    RenewalSoon = 1,
    SeatGrowth = 2,
    PaymentIssues = 4,
}

public enum AccountSignalStatus
{
    Open = 0,
    Dismissed = 1,
}

/// <summary>Nightly renewal &amp; expansion signal for an account, with an AI-written brief and a suggested next action.</summary>
public sealed class AccountSignal : TenantEntity
{
    public Guid CompanyId { get; set; }
    public Guid? ContractId { get; set; }
    public Guid? OwnerId { get; set; }
    public AccountSignalKind Kinds { get; set; }
    public required string Facts { get; set; }
    public required string Brief { get; set; }
    public required string NextAction { get; set; }
    public int Score { get; set; }
    public AccountSignalStatus Status { get; set; }
    public DateTimeOffset GeneratedAt { get; set; }
}
