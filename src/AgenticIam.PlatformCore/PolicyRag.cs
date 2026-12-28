using System.Text;
using System.Text.RegularExpressions;

namespace AgenticIam.PlatformCore;

/// <summary>One policy document ingested into the in-memory RAG store. <see cref="Tags"/> are
/// indexed as boosted metadata (the former snippet keywords), so a query matching a tag ranks
/// the document even when the tag word does not appear in the body text. Retrieval always
/// returns the entire document text, never a chunk fragment.</summary>
public sealed record PolicyDocument(string Id, string Text, IReadOnlyList<string>? Tags = null);

/// <summary>Tuning for <see cref="InMemoryPolicyRagStore"/>: how many policies a query returns
/// and the maximum size of one internal scoring chunk (chunking is for ranking only;
/// callers always receive whole policies).</summary>
public sealed record PolicyRagOptions(int TopK = 3, int MaxChunkCharacters = 400)
{
    public static PolicyRagOptions Default { get; } = new();
}

/// <summary>
/// In-memory RAG store for IAM policies: documents are split into sentence chunks and indexed
/// with BM25 over body terms plus boosted tag terms for ranking, but retrieval returns the
/// entire matching policy document(s), ranked by their best chunk's score. Purely in-process
/// and deterministic (no embedding model, no network), so it behaves identically with the
/// stub provider and works offline; swaps restart-empty, exactly like the demo services.
/// Retrieved policies are prompt context only — enforcement stays in the deterministic
/// critic / Policy service, never in retrieved text.
/// </summary>
public sealed class InMemoryPolicyRagStore
{
    private const double K1 = 1.2;
    private const double B = 0.75;
    private const int TagBoost = 3;

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "and", "or", "of", "to", "by", "is", "are", "be", "for", "on", "in",
        "at", "as", "it", "its", "this", "that", "with",
    };

    private readonly PolicyRagOptions _options;
    private readonly List<PolicyDocument> _documents = [];
    private readonly Lock _gate = new();
    private volatile Snapshot _snapshot = Snapshot.Empty;

    public InMemoryPolicyRagStore(PolicyRagOptions? options = null)
    {
        _options = options ?? PolicyRagOptions.Default;
        if (_options.TopK < 1) throw new ArgumentOutOfRangeException(nameof(options), "TopK must be at least 1.");
        if (_options.MaxChunkCharacters < 50) throw new ArgumentOutOfRangeException(nameof(options), "MaxChunkCharacters must be at least 50.");
    }

    public int DocumentCount => _snapshot.DocumentCount;
    public int ChunkCount => _snapshot.Chunks.Count;

    public void Ingest(PolicyDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        lock (_gate)
        {
            _documents.Add(Normalize(document));
            _snapshot = Build(_documents, _options.MaxChunkCharacters);
        }
    }

    public void IngestRange(IEnumerable<PolicyDocument> documents)
    {
        ArgumentNullException.ThrowIfNull(documents);
        var incoming = documents.Select(Normalize).ToList();
        if (incoming.Count == 0) return;
        lock (_gate)
        {
            _documents.AddRange(incoming);
            _snapshot = Build(_documents, _options.MaxChunkCharacters);
        }
    }

    public IReadOnlyList<PolicySnippet> Retrieve(string query) => Retrieve(query, _options.TopK);

    /// <summary>Returns the entire text of the top-k matching policies, ranked by each
    /// policy's best chunk score (ties broken by document id, so results are deterministic).
    /// Internal chunks exist only for ranking; the returned <see cref="PolicySnippet.Text"/>
    /// is always the full ingested policy. An empty list means nothing matches.</summary>
    public IReadOnlyList<PolicySnippet> Retrieve(string query, int topK)
    {
        if (topK < 1) throw new ArgumentOutOfRangeException(nameof(topK), "topK must be at least 1.");
        var snapshot = _snapshot;
        if (snapshot.Chunks.Count == 0) return [];

        var terms = Tokenize(query).Distinct(StringComparer.Ordinal).ToList();
        if (terms.Count == 0) return [];

        var bestByDocument = new Dictionary<string, (double Score, PolicyDocument Document)>(StringComparer.Ordinal);
        foreach (var chunk in snapshot.Chunks)
        {
            var score = 0.0;
            foreach (var term in terms)
            {
                if (!chunk.Frequencies.TryGetValue(term, out var freq)) continue;
                var idf = snapshot.Idf.GetValueOrDefault(term);
                var denom = freq + K1 * (1 - B + B * chunk.Length / snapshot.AverageLength);
                score += idf * (freq * (K1 + 1) / denom);
            }
            if (score <= 0) continue;
            if (!bestByDocument.TryGetValue(chunk.Document.Id, out var best) || score > best.Score)
                bestByDocument[chunk.Document.Id] = (score, chunk.Document);
        }

        return bestByDocument.Values
            .OrderByDescending(best => best.Score)
            .ThenBy(best => best.Document.Id, StringComparer.Ordinal)
            .Take(topK)
            .Select(best => new PolicySnippet(best.Document.Id, best.Document.Text, best.Document.Tags ?? []))
            .ToList();
    }

    private static PolicyDocument Normalize(PolicyDocument document) =>
        document with { Tags = document.Tags ?? [] };

    private sealed record Chunk(PolicyDocument Document, IReadOnlyDictionary<string, int> Frequencies, int Length);

    private sealed record Snapshot(IReadOnlyList<Chunk> Chunks, IReadOnlyDictionary<string, double> Idf, double AverageLength, int DocumentCount)
    {
        public static readonly Snapshot Empty = new([], new Dictionary<string, double>(), 1, 0);
    }

    private static Snapshot Build(IReadOnlyList<PolicyDocument> documents, int maxChunkCharacters)
    {
        var chunks = new List<Chunk>();
        foreach (var doc in documents)
        {
            var tagTokens = Tokenize(string.Join(" ", doc.Tags ?? []));
            foreach (var piece in ChunkText(doc.Text, maxChunkCharacters))
            {
                var frequencies = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var term in Tokenize(piece))
                    frequencies[term] = frequencies.GetValueOrDefault(term) + 1;
                foreach (var term in tagTokens)
                    frequencies[term] = frequencies.GetValueOrDefault(term) + TagBoost;

                var length = frequencies.Values.Sum();
                chunks.Add(new Chunk(doc, frequencies, length));
            }
        }

        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var chunk in chunks)
            foreach (var term in chunk.Frequencies.Keys)
                df[term] = df.GetValueOrDefault(term) + 1;

        var idf = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var (term, count) in df)
            idf[term] = Math.Log(1 + (chunks.Count - count + 0.5) / (count + 0.5));

        var averageLength = chunks.Count == 0 ? 1 : Math.Max(1, chunks.Average(c => c.Length));
        return new Snapshot(chunks, idf, averageLength, documents.Count);
    }

    /// <summary>Splits on sentence terminators and packs sentences into scoring chunks of at
    /// most <paramref name="maxChunkCharacters"/>; a single over-long sentence is hard-split.
    /// Chunk boundaries never affect what retrieval returns — whole policies only.</summary>
    private static IReadOnlyList<string> ChunkText(string text, int maxChunkCharacters)
    {
        var pieces = new List<string>();
        var current = "";
        void Flush()
        {
            if (current.Trim().Length > 0) pieces.Add(current.Trim());
            current = "";
        }

        foreach (var raw in SplitSentences(text))
        {
            var sentence = raw.Trim();
            if (sentence.Length == 0) continue;
            if (sentence.Length > maxChunkCharacters)
            {
                Flush();
                var rest = sentence;
                while (rest.Length > maxChunkCharacters)
                {
                    var cut = rest.LastIndexOf(' ', maxChunkCharacters);
                    if (cut <= 0) cut = maxChunkCharacters;
                    pieces.Add(rest[..cut].Trim());
                    rest = rest[cut..].TrimStart();
                }
                current = rest;
                continue;
            }
            if (current.Length == 0) current = sentence;
            else if (current.Length + 1 + sentence.Length <= maxChunkCharacters) current += " " + sentence;
            else { Flush(); current = sentence; }
        }
        Flush();
        return pieces;
    }

    private static IEnumerable<string> SplitSentences(string text)
    {
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '.' or '!' or '?' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
            {
                yield return text[start..(i + 1)];
                start = i + 1;
            }
        }
        if (start < text.Length) yield return text[start..];
    }

    /// <summary>Lowercases, splits camelCase compound terms (e.g. "JoinerLifecycle" →
    /// "joiner", "lifecycle") and hyphenated ids, drops stopwords and single characters.</summary>
    private static IReadOnlyList<string> Tokenize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var tokens = new List<string>();
        foreach (Match match in Regex.Matches(text, "[A-Za-z0-9]+"))
        {
            var raw = match.Value;
            var current = new StringBuilder();
            void Flush()
            {
                if (current.Length == 0) return;
                var token = current.ToString().ToLowerInvariant();
                current.Clear();
                if (token.Length >= 2 && !StopWords.Contains(token)) tokens.Add(token);
            }

            for (var i = 0; i < raw.Length; i++)
            {
                var c = raw[i];
                var boundary = i > 0 && char.IsUpper(c) &&
                    (char.IsLower(raw[i - 1]) || char.IsDigit(raw[i - 1]) ||
                     (char.IsUpper(raw[i - 1]) && i + 1 < raw.Length && char.IsLower(raw[i + 1])));
                if (boundary) Flush();
                current.Append(c);
            }
            Flush();
        }
        return tokens;
    }
}
