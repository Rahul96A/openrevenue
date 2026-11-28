using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Billing;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Infrastructure.Persistence.Configurations;

internal sealed class AiUsageConfiguration : IEntityTypeConfiguration<AiUsage>
{
    public void Configure(EntityTypeBuilder<AiUsage> builder)
    {
        builder.ToTable("ai_usage");
        builder.Property(u => u.Agent).HasConversion<string>().HasMaxLength(30);
        builder.Property(u => u.Operation).HasConversion<string>().HasMaxLength(20);
        builder.Property(u => u.Model).HasMaxLength(100);
        builder.Property(u => u.CostUsd).HasPrecision(18, 6);
        builder.HasIndex(u => u.CreatedAt);
    }
}

internal sealed class AiCacheEntryConfiguration : IEntityTypeConfiguration<AiCacheEntry>
{
    public void Configure(EntityTypeBuilder<AiCacheEntry> builder)
    {
        builder.ToTable("ai_cache");
        builder.Property(c => c.Key).HasMaxLength(64);
        builder.Property(c => c.Model).HasMaxLength(100);
        builder.HasIndex(c => c.Key).IsUnique();
        builder.HasIndex(c => c.ExpiresAt);
    }
}

internal sealed class AiConversationConfiguration : IEntityTypeConfiguration<AiConversation>
{
    public void Configure(EntityTypeBuilder<AiConversation> builder)
    {
        builder.Property(c => c.Agent).HasConversion<string>().HasMaxLength(30);
        builder.Property(c => c.SubjectKey).HasMaxLength(200);
        builder.Property(c => c.Title).HasMaxLength(200);
        builder.HasIndex(c => new { c.TenantId, c.Agent, c.UserId });
        builder.HasIndex(c => new { c.TenantId, c.Agent, c.SubjectKey });
        builder.HasMany(c => c.Messages).WithOne().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AiMessageConfiguration : IEntityTypeConfiguration<AiMessage>
{
    public void Configure(EntityTypeBuilder<AiMessage> builder)
    {
        builder.Property(m => m.Role).HasMaxLength(20);
        builder.Property(m => m.ToolCallsJson).HasColumnType("jsonb");
        builder.Property(m => m.AttachmentJson).HasColumnType("jsonb");
        builder.HasIndex(m => new { m.ConversationId, m.CreatedAt });
    }
}

internal sealed class KnowledgeArticleConfiguration : IEntityTypeConfiguration<KnowledgeArticle>
{
    public void Configure(EntityTypeBuilder<KnowledgeArticle> builder)
    {
        builder.Property(a => a.Title).HasMaxLength(200);
        builder.Property(a => a.Category).HasMaxLength(60);
        builder.Property(a => a.Body).HasMaxLength(8000);
    }
}

internal sealed class KnowledgeChunkConfiguration : IEntityTypeConfiguration<KnowledgeChunk>
{
    public void Configure(EntityTypeBuilder<KnowledgeChunk> builder)
    {
        builder.Property(c => c.Source).HasConversion<string>().HasMaxLength(20);
        builder.Property(c => c.Title).HasMaxLength(200);
        builder.Property(c => c.ContentHash).HasMaxLength(64);
        builder.HasIndex(c => new { c.TenantId, c.Source, c.SourceId });
        // The `embedding vector(1536)` column and its HNSW index are added in the migration (pgvector, outside EF).
    }
}

internal sealed class CollectionDraftConfiguration : IEntityTypeConfiguration<CollectionDraft>
{
    public void Configure(EntityTypeBuilder<CollectionDraft> builder)
    {
        builder.Property(d => d.Tone).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(d => d.ToEmail).HasMaxLength(256);
        builder.Property(d => d.ToName).HasMaxLength(200);
        builder.Property(d => d.Subject).HasMaxLength(300);
        builder.Property(d => d.Body).HasMaxLength(8000);
        builder.Property(d => d.Reasoning).HasMaxLength(1000);
        builder.Property(d => d.ReviewedByName).HasMaxLength(200);
        builder.Property(d => d.RiskFactor).HasPrecision(9, 2);
        builder.Property(d => d.PriorityScore).HasPrecision(18, 2);
        builder.HasIndex(d => new { d.TenantId, d.Status, d.PriorityScore });
        builder.HasIndex(d => d.InvoiceId);
        builder.HasOne<Invoice>().WithMany().HasForeignKey(d => d.InvoiceId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<Company>().WithMany().HasForeignKey(d => d.CompanyId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AccountSignalConfiguration : IEntityTypeConfiguration<AccountSignal>
{
    public void Configure(EntityTypeBuilder<AccountSignal> builder)
    {
        builder.Property(s => s.Kinds).HasConversion<int>();
        builder.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
        builder.Property(s => s.Facts).HasMaxLength(2000);
        builder.Property(s => s.Brief).HasMaxLength(2000);
        builder.Property(s => s.NextAction).HasMaxLength(500);
        builder.HasIndex(s => new { s.TenantId, s.Status, s.Score });
        builder.HasIndex(s => s.CompanyId);
        builder.HasOne<Company>().WithMany().HasForeignKey(s => s.CompanyId).OnDelete(DeleteBehavior.Cascade);
    }
}
