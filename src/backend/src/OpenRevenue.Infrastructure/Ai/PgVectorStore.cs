using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Application.Common.Exceptions;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Infrastructure.Persistence;

namespace OpenRevenue.Infrastructure.Ai;

/// <summary>
/// Vector search with pgvector. The embedding column is managed with SQL (outside the EF model), so these raw queries
/// bypass EF's tenant filter — every statement filters by the current tenant explicitly.
/// </summary>
internal sealed class PgVectorStore(AppDbContext db, ITenantContext tenantContext) : IVectorStore
{
    private Guid Tenant => tenantContext.TenantId ?? throw new ForbiddenException("No tenant in context.");

    public async Task SetEmbeddingAsync(Guid chunkId, ReadOnlyMemory<float> embedding, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE knowledge_chunks SET embedding = {Literal(embedding)}::vector WHERE id = {chunkId} AND tenant_id = {Tenant}", cancellationToken);

    public async Task<IReadOnlyList<VectorMatch>> SearchAsync(KnowledgeSource source, ReadOnlyMemory<float> query, int take, CancellationToken cancellationToken)
    {
        var rows = await db.Database.SqlQuery<Row>($"""
                SELECT id AS chunk_id, source_id, title, content,
                       1 - (embedding <=> {Literal(query)}::vector) AS similarity, company_id, deal_id
                FROM knowledge_chunks
                WHERE tenant_id = {Tenant} AND source = {source.ToString()} AND embedding IS NOT NULL
                ORDER BY embedding <=> {Literal(query)}::vector
                LIMIT {Math.Clamp(take, 1, 20)}
                """)
            .ToListAsync(cancellationToken);
        return rows.Select(r => new VectorMatch(r.ChunkId, r.SourceId, r.Title, r.Content, r.Similarity, r.CompanyId, r.DealId)).ToList();
    }

    /// <summary>pgvector text form (also SQL Server's JSON-array vector form), e.g. <c>[0.12,-0.5,…]</c>, passed as a parameter and cast in SQL.</summary>
    internal static string Literal(ReadOnlyMemory<float> vector)
    {
        var sb = new StringBuilder(vector.Length * 10).Append('[');
        var span = vector.Span;
        for (var i = 0; i < span.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(span[i].ToString("G7", CultureInfo.InvariantCulture));
        }

        return sb.Append(']').ToString();
    }

    private sealed record Row(Guid ChunkId, Guid SourceId, string Title, string Content, double Similarity, Guid? CompanyId, Guid? DealId);
}

/// <summary>
/// Vector search with SQL Server 2025 / Azure SQL's native <c>VECTOR(1536)</c> type and <c>VECTOR_DISTANCE</c>
/// (exact cosine search � fine for a tenant's few hundred chunks). Like <see cref="PgVectorStore"/>, the column lives
/// outside the EF model, so every statement filters by the current tenant explicitly.
/// </summary>
internal sealed class SqlServerVectorStore(AppDbContext db, ITenantContext tenantContext) : IVectorStore
{
    private Guid Tenant => tenantContext.TenantId ?? throw new ForbiddenException("No tenant in context.");

    public async Task SetEmbeddingAsync(Guid chunkId, ReadOnlyMemory<float> embedding, CancellationToken cancellationToken) =>
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE knowledge_chunks SET embedding = CAST({PgVectorStore.Literal(embedding)} AS VECTOR(1536)) WHERE id = {chunkId} AND tenant_id = {Tenant}",
            cancellationToken);

    public async Task<IReadOnlyList<VectorMatch>> SearchAsync(KnowledgeSource source, ReadOnlyMemory<float> query, int take, CancellationToken cancellationToken)
    {
        var literal = PgVectorStore.Literal(query);
        var rows = await db.Database.SqlQuery<Row>($"""
                SELECT TOP ({Math.Clamp(take, 1, 20)}) id AS chunk_id, source_id, title, content,
                       1 - VECTOR_DISTANCE('cosine', embedding, CAST({literal} AS VECTOR(1536))) AS similarity, company_id, deal_id
                FROM knowledge_chunks
                WHERE tenant_id = {Tenant} AND source = {source.ToString()} AND embedding IS NOT NULL
                ORDER BY VECTOR_DISTANCE('cosine', embedding, CAST({literal} AS VECTOR(1536)))
                """)
            .ToListAsync(cancellationToken);
        return rows.Select(r => new VectorMatch(r.ChunkId, r.SourceId, r.Title, r.Content, r.Similarity, r.CompanyId, r.DealId)).ToList();
    }

    private sealed record Row(Guid ChunkId, Guid SourceId, string Title, string Content, double Similarity, Guid? CompanyId, Guid? DealId);
}
