using AgenticIam.PlatformCore;
using Xunit;

namespace AgenticIam.PlatformCore.Tests;

/// <summary>In-memory policy RAG store: whole-policy retrieval over chunked BM25 scoring.
/// Retrieval must return the entire ingested policy, never the best chunk fragment —
/// chunks exist only to rank documents.</summary>
public class PolicyRagTests
{
    private static string LongPolicy(int clauses = 60) =>
        string.Join(" ", Enumerable.Range(0, clauses).Select(i =>
            $"Clause {i} describes routine payroll reading for analysts in department {i}."))
        + " Warehouse journal posting requires dual control and iam-admin approval.";

    [Fact]
    public void Retrieve_returns_entire_policy_not_best_chunk()
    {
        var text = LongPolicy();
        var store = new InMemoryPolicyRagStore();
        store.Ingest(new PolicyDocument("POL-LONG-01", text, ["warehouse", "journal"]));

        Assert.True(store.ChunkCount > 1, "fixture policy must span multiple scoring chunks");
        var hit = Assert.Single(store.Retrieve("warehouse journal posting dual control"));
        Assert.Equal("POL-LONG-01", hit.Id);
        Assert.Equal(text, hit.Text); // whole policy, first clause through last
    }

    [Fact]
    public void Retrieve_ranks_matching_policy_first_among_many()
    {
        var store = new InMemoryPolicyRagStore();
        for (var i = 0; i < 60; i++)
            store.Ingest(new PolicyDocument($"POL-FILL-{i:000}",
                $"Filler policy {i} covers canteen menus and office parking permits for floor {i}.", ["facilities"]));
        store.Ingest(new PolicyDocument("POL-WH-01",
            "Warehouse journal posting requires dual control and iam-admin approval.", ["warehouse", "journal"]));

        var hits = store.Retrieve("who can post warehouse journals");
        Assert.NotEmpty(hits);
        Assert.Equal("POL-WH-01", hits[0].Id);
    }

    [Fact]
    public void Tags_are_indexed_as_metadata()
    {
        var store = new InMemoryPolicyRagStore();
        store.Ingest(new PolicyDocument("POL-BG-01",
            "Emergency elevation requires an incident ticket and a time-boxed grant.", ["break-glass"]));
        store.Ingest(new PolicyDocument("POL-FILL-01",
            "Office parking permits are issued by facilities management.", ["facilities"]));

        var hit = Assert.Single(store.Retrieve("break-glass elevation"));
        Assert.Equal("POL-BG-01", hit.Id);
    }

    [Fact]
    public void CamelCase_query_terms_match_policy_tags()
    {
        var store = new InMemoryPolicyRagStore();
        store.Ingest(new PolicyDocument("POL-LC-01",
            "New starters receive baseline entitlements on day one.", ["joiner", "lifecycle"]));

        var hit = Assert.Single(store.Retrieve("JoinerLifecycle onboarding"));
        Assert.Equal("POL-LC-01", hit.Id);
    }

    [Fact]
    public void TopK_is_honored_and_each_policy_returned_once()
    {
        // One long warehouse policy (many matching chunks) plus two shorter matches.
        var store = new InMemoryPolicyRagStore();
        store.Ingest(new PolicyDocument("POL-WH-LONG", LongPolicy(), ["warehouse"]));
        store.Ingest(new PolicyDocument("POL-WH-02", "Warehouse reads are low risk.", ["warehouse"]));
        store.Ingest(new PolicyDocument("POL-WH-03", "Warehouse exports need owner review.", ["warehouse"]));

        var hits = store.Retrieve("warehouse payroll", topK: 2);
        Assert.Equal(2, hits.Count);
        Assert.Equal(2, hits.Select(h => h.Id).Distinct().Count());
        Assert.Contains("POL-WH-LONG", hits.Select(h => h.Id));
    }

    [Fact]
    public void No_match_returns_empty_instead_of_a_fallback_policy()
    {
        // Pins the retired keyword-match fallback (which injected POL-SOD-01
        // into unrelated prompts, evals-video-review §4.10).
        var store = new InMemoryPolicyRagStore();
        store.Ingest(new PolicyDocument("POL-WH-01", "Warehouse posting rules.", ["warehouse"]));

        Assert.Empty(store.Retrieve("zzzqqq unmatched gibberish"));
        Assert.Empty(PolicyKnowledgeStore.Seeded.Retrieve("zzzqqq unmatched gibberish"));
    }

    [Fact]
    public void Retrieval_is_deterministic_across_calls()
    {
        var a = PolicyKnowledgeStore.Seeded.Retrieve("privileged admin break-glass warehouse payroll approval");
        var b = PolicyKnowledgeStore.Seeded.Retrieve("privileged admin break-glass warehouse payroll approval");

        Assert.Equal(a.Select(s => s.Id), b.Select(s => s.Id));
        Assert.Equal(a.Select(s => s.Text), b.Select(s => s.Text));
    }

    [Fact]
    public void Seeded_privileged_policy_is_retrieved_whole()
    {
        var hits = PolicyKnowledgeStore.Seeded.Retrieve("privileged admin break-glass");
        Assert.Contains(hits, h => h.Id == "POL-PRIV-01"
            && h.Text == "Privileged access requires human approval by an iam-admin and mandatory expiry; agents never decide privileged grants.");
    }

    [Fact]
    public void Knowledge_store_ingests_many_documents_and_later_additions()
    {
        var knowledge = PolicyKnowledgeStore.FromDocuments(
        [
            new PolicyDocument("POL-A-01", "Alpha policy about payroll readers.", ["payroll"]),
            new PolicyDocument("POL-B-01", "Beta policy about parking permits.", ["facilities"]),
        ]);
        Assert.Equal(2, knowledge.Store.DocumentCount);
        Assert.Equal("POL-A-01", Assert.Single(knowledge.Retrieve("payroll readers")).Id);

        knowledge.AddDocument(new PolicyDocument("POL-C-01",
            "Gamma policy about warehouse journal dual control.", ["warehouse"]));
        Assert.Equal(3, knowledge.Store.DocumentCount);
        var added = Assert.Single(knowledge.Retrieve("warehouse journal dual control"));
        Assert.Equal("POL-C-01", added.Id);
        Assert.Equal("Gamma policy about warehouse journal dual control.", added.Text);

        knowledge.AddSnippet(new PolicySnippet("POL-D-01", "Delta snippet about certification evidence.", ["certification"]));
        Assert.Equal("POL-D-01", Assert.Single(knowledge.Retrieve("certification evidence")).Id);
    }

    [Fact]
    public void Context_builder_cites_and_injects_the_entire_retrieved_policy()
    {
        var text = LongPolicy();
        var knowledge = PolicyKnowledgeStore.FromDocuments(
        [
            new PolicyDocument("POL-CUSTOM-WH-01", text, ["warehouse", "journal"]),
            new PolicyDocument("POL-FILL-01", "Canteen menus rotate weekly.", ["facilities"]),
        ]);
        var builder = new ContextBuilder(knowledge);
        var state = new JourneyState { Path = JourneyPath.AccessRequest, IdentityId = "jane.doe" };

        var pkg = builder.Build(SpecialistKind.AccessRequest, state, "warehouse journal access");

        Assert.Contains("POL-CUSTOM-WH-01", pkg.Citations);
        Assert.Contains(text, pkg.StablePrefix); // entire policy, not a chunk
        Assert.DoesNotContain("Canteen menus rotate weekly", pkg.StablePrefix);
        Assert.Equal(Hashing.Sha256Hex(pkg.StablePrefix), pkg.PrefixHash);
    }

    [Fact]
    public void Invalid_options_are_rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryPolicyRagStore(new PolicyRagOptions(TopK: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryPolicyRagStore(new PolicyRagOptions(MaxChunkCharacters: 10)));
        var store = new InMemoryPolicyRagStore();
        Assert.Throws<ArgumentOutOfRangeException>(() => store.Retrieve("anything", topK: 0));
    }
}
