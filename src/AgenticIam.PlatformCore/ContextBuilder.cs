namespace AgenticIam.PlatformCore;

public sealed record PolicySnippet(string Id, string Text, IReadOnlyList<string> Keywords);

/// <summary>Policy context for prompt building, backed by <see cref="InMemoryPolicyRagStore"/>:
/// whole policies are ranked by BM25 over their chunks and tags and the entire matching
/// policy text is injected into the prompt. Build one from many policies with
/// <see cref="FromDocuments"/> (or add them later via <see cref="AddDocument"/>);
/// <see cref="Seeded"/> keeps the six original policies as documents for the demo/offline path.</summary>
public sealed class PolicyKnowledgeStore
{
    private readonly InMemoryPolicyRagStore _store;

    public PolicyKnowledgeStore(IEnumerable<PolicySnippet> snippets, PolicyRagOptions? options = null)
        : this(snippets.Select(s => new PolicyDocument(s.Id, s.Text, s.Keywords)), options)
    {
    }

    private PolicyKnowledgeStore(IEnumerable<PolicyDocument> documents, PolicyRagOptions? options)
    {
        _store = new InMemoryPolicyRagStore(options);
        _store.IngestRange(documents);
    }

    public static PolicyKnowledgeStore FromDocuments(IEnumerable<PolicyDocument> documents, PolicyRagOptions? options = null) =>
        new(documents, options);

    public static PolicyKnowledgeStore Seeded { get; } = new([
        new PolicySnippet("POL-SOD-01", "Hard SoD: a privileged entitlement carrying a segregation-of-duties conflict is blocked deterministically and never reaches an approver.", ["privileged", "sod", "conflict"]),
        new PolicySnippet("POL-PRIV-01", "Privileged access requires human approval by an iam-admin and mandatory expiry; agents never decide privileged grants.", ["privileged", "admin", "break-glass"]),
        new PolicySnippet("POL-APPR-01", "Approvals are single-use, bound to the simulated plan hash, target identity and approver role, and expire; stale plans are re-simulated and re-approved.", ["approval", "approve", "access", "joiner", "entitlement"]),
        new PolicySnippet("POL-LEAVER-01", "Leaver deprovisioning on HR termination is deterministic-only; the shell disables accounts without any agent decision.", ["leaver", "termination", "joiner", "lifecycle"]),
        new PolicySnippet("POL-CERT-01", "Certification is evidence-backed confirmation by managers and owners; unconfirmed access is revoked deterministically.", ["certification", "campaign", "evidence"]),
        new PolicySnippet("POL-RISK-01", "ITDR containment may disable a standard account immediately on high-confidence detection; privileged accounts require human confirmation first.", ["risk", "anomaly", "itdr", "suspicious"]),
    ]);

    /// <summary>The underlying in-memory RAG store, for ingestion and diagnostics.</summary>
    public InMemoryPolicyRagStore Store => _store;

    public void AddDocument(PolicyDocument document) => _store.Ingest(document);

    public void AddSnippet(PolicySnippet snippet) => AddDocument(new PolicyDocument(snippet.Id, snippet.Text, snippet.Keywords));

    /// <summary>Returns the entire text of the top-k policies matching <paramref name="query"/>,
    /// best match first; empty when nothing matches.</summary>
    public IReadOnlyList<PolicySnippet> Retrieve(string query) => _store.Retrieve(query);

    public IReadOnlyList<PolicySnippet> Retrieve(string query, int topK) => _store.Retrieve(query, topK);
}

public sealed record PromptPackage(
    string SpecialistId,
    string StablePrefix,
    string DynamicSuffix,
    IReadOnlyList<string> Citations,
    string PrefixHash);

/// <summary>
/// Per-call context assembly (ticket 15): versioned stable prefix (specialist + cited policy,
/// hashable for prompt caching) plus a specialist-scoped slice of journey state as the dynamic
/// suffix. No cross-journey memory.
/// </summary>
public sealed class ContextBuilder(PolicyKnowledgeStore knowledge)
{
    public ContextBuilder() : this(PolicyKnowledgeStore.Seeded) { }

    public PromptPackage Build(SpecialistKind kind, JourneyState state, string userText)
    {
        var query = $"{kind} {state.Path} {userText} {(state.Privileged ? "privileged" : "")} {(state.SodConflict ? "sod conflict" : "")}";
        var snippets = knowledge.Retrieve(query);
        var citations = snippets.Select(s => s.Id).ToList();

        var stablePrefix =
            $"specialist:{kind}; prompt-version:2; path:{state.Path}; policies:{string.Join(",", citations)}\n" +
            string.Join("\n", snippets.Select(s => $"[{s.Id}] {s.Text}"));

        var suffix = kind switch
        {
            SpecialistKind.Lifecycle => $"identity={state.IdentityId}; entitlements={string.Join(",", state.RequestedEntitlements)}; privileged={state.Privileged.ToString().ToLowerInvariant()}; request={userText}",
            SpecialistKind.AccessRequest => $"identity={state.IdentityId}; entitlements={string.Join(",", state.RequestedEntitlements)}; privileged={state.Privileged.ToString().ToLowerInvariant()}; justification={userText}",
            SpecialistKind.Certification => $"identity={state.IdentityId}; campaignItems={string.Join(",", state.RequestedEntitlements)}; evidenceFor={userText}",
            SpecialistKind.Risk => $"identity={state.IdentityId}; privileged={state.Privileged.ToString().ToLowerInvariant()}; signal={userText}",
            SpecialistKind.IdentityQuery => $"identity={state.IdentityId}; question={userText}",
            SpecialistKind.PolicyCritic => $"identity={state.IdentityId}; entitlements={string.Join(",", state.RequestedEntitlements)}",
            _ => $"identity={state.IdentityId}",
        };

        return new PromptPackage(kind.ToString(), stablePrefix, suffix, citations, Hashing.Sha256Hex(stablePrefix));
    }
}
