using AgenticIam.PlatformCore;
using Xunit;

namespace AgenticIam.PlatformCore.Tests;

public class RouterAndContextTests
{
    private static JourneyRequest Req(string? eventType, string? text, bool privileged = false) =>
        new(eventType, text, "jane.doe", ["payroll.read"], privileged, false, new CallerIdentity("u1"));

    [Theory]
    [InlineData("hr.leaver", JourneyPath.LeaverDeprovisioning, true)]
    [InlineData("hr.joiner", JourneyPath.JoinerLifecycle, true)]
    [InlineData("certification.campaign.started", JourneyPath.CertificationCampaign, true)]
    [InlineData("access.privileged.requested", JourneyPath.PrivilegedAccessRequest, true)]
    [InlineData("risk.alert.raised", JourneyPath.RiskTriage, true)]
    public void Typed_events_route_deterministically_without_a_model(string eventType, JourneyPath expected, bool bypass)
    {
        var routed = IntentRouter.Route(Req(eventType, "anything"));
        Assert.Equal(expected, routed.Path);
        Assert.Equal(bypass, routed.DeterministicBypass);
    }

    [Theory]
    [InlineData("please run the certification campaign", JourneyPath.CertificationCampaign)]
    [InlineData("new hire onboarding for jane", JourneyPath.JoinerLifecycle)]
    [InlineData("I need access to the payroll role", JourneyPath.AccessRequest)]
    [InlineData("suspicious anomaly on an account", JourneyPath.RiskTriage)]
    public void Free_text_routes_through_the_cheap_classifier(string text, JourneyPath expected)
    {
        var routed = IntentRouter.Route(Req(null, text));
        Assert.Equal(expected, routed.Path);
        Assert.False(routed.DeterministicBypass);
    }

    [Fact]
    public void Unknown_input_is_unroutable()
    {
        Assert.Throws<UnroutableJourneyException>(() => IntentRouter.Route(Req("mystery.event", "hello there")));
    }

    [Fact]
    public void Context_builder_scopes_the_slice_and_cites_policy()
    {
        var state = new JourneyState
        {
            Path = JourneyPath.JoinerLifecycle,
            IdentityId = "jane.doe",
            RequestedEntitlements = ["payroll.read"],
            CallerUserId = "caller-secret-user",
        };
        var builder = new ContextBuilder();
        var pkg = builder.Build(SpecialistKind.Lifecycle, state, "new hire needs payroll access");

        Assert.Contains("POL-APPR-01", pkg.Citations);
        // RAG retrieval injects the entire policy text into the stable prefix, not a fragment.
        Assert.Contains(
            "Approvals are single-use, bound to the simulated plan hash, target identity and approver role, and expire; stale plans are re-simulated and re-approved.",
            pkg.StablePrefix);
        Assert.Contains("jane.doe", pkg.DynamicSuffix);
        Assert.DoesNotContain("caller-secret-user", pkg.DynamicSuffix);
        Assert.DoesNotContain("campaignItems", pkg.DynamicSuffix);
        Assert.Equal(Hashing.Sha256Hex(pkg.StablePrefix), pkg.PrefixHash);
    }

    [Fact]
    public void Stable_prefix_is_identical_across_journeys_for_the_same_specialist_and_path()
    {
        var builder = new ContextBuilder();
        var a = builder.Build(SpecialistKind.Lifecycle, new JourneyState { Path = JourneyPath.JoinerLifecycle, IdentityId = "a" }, "joiner");
        var b = builder.Build(SpecialistKind.Lifecycle, new JourneyState { Path = JourneyPath.JoinerLifecycle, IdentityId = "someone-else" }, "joiner");
        Assert.Equal(a.PrefixHash, b.PrefixHash);
        Assert.Equal(a.StablePrefix, b.StablePrefix);
    }
}
