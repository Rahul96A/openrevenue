using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using OpenRevenue.Application.Abstractions;

namespace OpenRevenue.Infrastructure.Ai;

/// <summary>
/// Deterministic, free embeddings for Mock mode: hashed word unigrams and bigrams (feature hashing) in the same
/// 1536 dimensions as text-embedding-3-small, L2-normalised. Captures lexical overlap — enough for a realistic demo.
/// </summary>
public sealed partial class MockEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private static readonly HashSet<string> StopWords =
    [
        "a", "an", "the", "and", "or", "of", "to", "in", "on", "for", "is", "are", "be", "do", "does", "you", "your", "we", "our", "us", "it",
        "this", "that", "with", "can", "will", "what", "how", "i", "my", "me", "at", "by", "as", "if", "any", "there", "have", "has", "from",
    ];

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        var result = new GeneratedEmbeddings<Embedding<float>>(values.Select(v => new Embedding<float>(Embed(v)) { ModelId = AiOptions.MockEmbeddingModel }));
        return Task.FromResult(result);
    }

    public static float[] Embed(string text)
    {
        var vector = new float[AiCallContext.EmbeddingDimensions];
        var words = Words(text);
        for (var i = 0; i < words.Count; i++)
        {
            Add(vector, words[i], 1f);
            if (i + 1 < words.Count) Add(vector, words[i] + " " + words[i + 1], 0.5f);
        }

        var norm = MathF.Sqrt(vector.Sum(v => v * v));
        if (norm > 0)
        {
            for (var i = 0; i < vector.Length; i++) vector[i] /= norm;
        }

        return vector;
    }

    private static List<string> Words(string text) =>
        WordPattern().Matches(text.ToLowerInvariant()).Select(m => Stem(m.Value)).Where(w => w.Length > 1 && !StopWords.Contains(w)).ToList();

    private static string Stem(string word) =>
        word.Length > 5 && word.EndsWith("ing") ? word[..^3]
        : word.Length > 4 && word.EndsWith("ed") ? word[..^2]
        : word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss") ? word[..^1]
        : word;

    private static void Add(float[] vector, string feature, float weight)
    {
        var hash = Fnv1a(feature);
        vector[(int)(hash % (uint)vector.Length)] += (hash & 0x8000_0000) == 0 ? weight : -weight;
    }

    private static uint Fnv1a(string value)
    {
        var hash = 2166136261u;
        foreach (var c in value)
        {
            hash ^= c;
            hash *= 16777619u;
        }

        return hash;
    }

    [GeneratedRegex(@"[a-z0-9]+(?:[-'][a-z0-9]+)*")]
    private static partial Regex WordPattern();

    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}
