using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using OpenRevenue.Application.Abstractions;
using OpenRevenue.Domain.Ai;
using OpenRevenue.Domain.Crm;

namespace OpenRevenue.Application.Features.Ai;

/// <summary>
/// Retrieval for the Closing Agent (FAQ/terms articles) and semantic note search: chunks text, embeds it through the
/// cost-guarded generator, and stores vectors in pgvector. Re-embeds only chunks whose content changed.
/// </summary>
public sealed class KnowledgeService(
    IAppDbContext db, IEmbeddingGenerator<string, Embedding<float>> embeddings, IVectorStore vectors, TimeProvider clock, ILogger<KnowledgeService> logger)
{
    private const int ChunkChars = 900;
    private const int BatchSize = 32;

    public async Task<int> IndexArticlesAsync(CancellationToken ct)
    {
        var articles = await db.KnowledgeArticles.AsNoTracking().Where(a => a.IsPublished).ToListAsync(ct);
        var wanted = articles.SelectMany(a => Chunk(a.Body).Select(text => (a.Id, a.Title, Text: text))).ToList();
        var existing = await db.KnowledgeChunks.Where(c => c.Source == KnowledgeSource.Article).ToListAsync(ct);

        var wantedHashes = wanted.Select(w => Hash(w.Title + "\n" + w.Text)).ToHashSet();
        db.KnowledgeChunks.RemoveRange(existing.Where(c => !wantedHashes.Contains(c.ContentHash)));
        var known = existing.Select(c => c.ContentHash).ToHashSet();
        var fresh = wanted.Where(w => !known.Contains(Hash(w.Title + "\n" + w.Text)))
            .Select(w => new KnowledgeChunk { Source = KnowledgeSource.Article, SourceId = w.Id, Title = w.Title, Content = w.Text, ContentHash = Hash(w.Title + "\n" + w.Text), CreatedAt = clock.GetUtcNow() })
            .ToList();
        await EmbedAndStoreAsync(fresh, ct);
        return fresh.Count;
    }

    /// <summary>Indexes timeline notes, emails, calls and meetings that are not indexed yet (newest first).</summary>
    public async Task<int> IndexNotesAsync(int max, CancellationToken ct)
    {
        var indexed = db.KnowledgeChunks.Where(c => c.Source == KnowledgeSource.Note).Select(c => c.SourceId);
        var notes = await db.Activities.AsNoTracking()
            .Where(a => (a.Kind == ActivityKind.Note || a.Kind == ActivityKind.Email || a.Kind == ActivityKind.Call || a.Kind == ActivityKind.Meeting)
                        && a.Body != null && a.Body.Length >= 30 && !indexed.Contains(a.Id))
            .OrderByDescending(a => a.OccurredAt).Take(max)
            .Select(a => new { a.Id, a.Subject, a.Body, a.CompanyId, a.DealId })
            .ToListAsync(ct);
        var chunks = notes.Select(n => new KnowledgeChunk
        {
            Source = KnowledgeSource.Note, SourceId = n.Id, Title = n.Subject, Content = n.Body!.Length > ChunkChars ? n.Body[..ChunkChars] : n.Body,
            ContentHash = Hash(n.Subject + "\n" + n.Body), CompanyId = n.CompanyId, DealId = n.DealId, CreatedAt = clock.GetUtcNow(),
        }).ToList();
        await EmbedAndStoreAsync(chunks, ct);
        return chunks.Count;
    }

    public async Task<IReadOnlyList<VectorMatch>> SearchAsync(KnowledgeSource source, string query, int take, AgentKind agent, CancellationToken ct)
    {
        var vector = await embeddings.GenerateVectorAsync(query, AiCallContext.EmbeddingOptions(agent), ct);
        return await vectors.SearchAsync(source, vector, take, ct);
    }

    private async Task EmbedAndStoreAsync(List<KnowledgeChunk> chunks, CancellationToken ct)
    {
        if (chunks.Count == 0)
        {
            await db.SaveChangesAsync(ct);
            return;
        }

        db.KnowledgeChunks.AddRange(chunks);
        await db.SaveChangesAsync(ct);
        foreach (var batch in chunks.Chunk(BatchSize))
        {
            var generated = await embeddings.GenerateAsync(batch.Select(c => $"{c.Title}\n{c.Content}"), AiCallContext.EmbeddingOptions(), ct);
            for (var i = 0; i < batch.Length; i++)
            {
                await vectors.SetEmbeddingAsync(batch[i].Id, generated[i].Vector, ct);
            }
        }

        logger.LogInformation("Embedded {Count} {Source} chunks", chunks.Count, chunks[0].Source);
    }

    /// <summary>Splits on paragraphs, packing them into chunks of about <see cref="ChunkChars"/> characters.</summary>
    public static IReadOnlyList<string> Chunk(string text)
    {
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (var paragraph in text.Split(["\r\n\r\n", "\n\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (current.Length > 0 && current.Length + paragraph.Length > ChunkChars)
            {
                chunks.Add(current.ToString());
                current.Clear();
            }

            current.Append(current.Length > 0 ? "\n\n" : string.Empty).Append(paragraph.Length > ChunkChars * 2 ? paragraph[..(ChunkChars * 2)] : paragraph);
        }

        if (current.Length > 0) chunks.Add(current.ToString());
        return chunks;
    }

    private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
