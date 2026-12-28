using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;

namespace AgenticIam.PlatformCore;

/// <summary>
/// Deterministic workflow shell (tickets 04/08/09/10/15): owns routing outcome, state,
/// approvals, execution and revocation. The MAF graph drafts and critics; only the shell
/// mutates entitlements, and only after a bound, single-use, unexpired approval.
/// Journey state is checkpointed to JSON after every phase; the MAF run checkpoint is kept
/// so an approval pause can be rehydrated in a new process/engine instance.
/// </summary>
public sealed class JourneyEngine : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    /// <summary>Canned deflection for greetings/off-topic chat: completes politely with no specialist engaged.</summary>
    private const string OutOfScopeSummary =
        "I'm the Agentic IAM assistant — I can help with IAM tasks such as requesting access, checking entitlements, joiner/mover/leaver events, certification reviews, privileged (JIT) access, and risk triage. Tell me which IAM task you need.";
    private readonly string _directory;
    private readonly ModelGateway _gateway;
    private readonly JourneyDefinitionRegistry _definitions;
    private readonly IClock _clock;
    private readonly TimeSpan _approvalExpiry;
    private readonly ContextBuilder _contextBuilder;
    private readonly JourneyWorkflowRunner _workflow;
    private readonly CheckpointManager _checkpointManager;
    private readonly FileSystemJsonCheckpointStore _checkpointStore;
    private readonly Lock _saveLock = new();
    private readonly DemoServiceClient? _demoClient;
    private readonly GuardrailOptions _guardrails;

    public JourneyEngine(
        string checkpointDirectory,
        ModelGateway gateway,
        JourneyDefinitionRegistry? definitions = null,
        IClock? clock = null,
        TimeSpan? approvalExpiry = null,
        PolicyKnowledgeStore? knowledge = null,
        DemoServiceClient? demoClient = null,
        GuardrailOptions? guardrails = null)
    {
        _directory = checkpointDirectory;
        Directory.CreateDirectory(_directory);
        var mafDirectory = new DirectoryInfo(Path.Combine(_directory, "maf"));
        mafDirectory.Create();
        // The file checkpoint store holds an exclusive lock on its directory for its lifetime:
        // one live engine per checkpoint directory (a restarted process opens it after the old
        // engine is disposed). Dispose releases the lock.
        _checkpointStore = new FileSystemJsonCheckpointStore(mafDirectory);
        _checkpointManager = CheckpointManager.CreateJson(_checkpointStore);
        _gateway = gateway;
        _definitions = definitions ?? JourneyDefinitionRegistry.Default;
        _clock = clock ?? SystemClock.Instance;
        _approvalExpiry = approvalExpiry ?? TimeSpan.FromMinutes(15);
        _contextBuilder = new ContextBuilder(knowledge ?? PolicyKnowledgeStore.Seeded);
        _demoClient = demoClient;
        _guardrails = guardrails ?? new GuardrailOptions();
        _workflow = new JourneyWorkflowRunner(gateway, demoClient);
    }

    public string CheckpointDirectory => _directory;

    public void Dispose() => _checkpointStore.Dispose();

    public async Task<JourneySnapshot> StartAsync(JourneyRequest request, CancellationToken cancellationToken = default)
    {
        var definition = _definitions.GetDefault();
        var now = _clock.UtcNow;
        var state = new JourneyState
        {
            CallerUserId = request.Caller.UserId,
            IdentityId = request.IdentityId,
            RequestedEntitlements = request.Entitlements.ToList(),
            Privileged = request.Privileged,
            SodConflict = request.SodConflict,
            DefinitionId = definition.Id,
            DefinitionVersion = definition.Version,
            DefinitionDigest = definition.Digest,
            MafSessionId = null,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
        };
        state.MafSessionId = state.JourneyId;

        // Input guardrail phase 1 (deterministic, before routing or any model call): size/identity
        // checks, secret redaction, and clear prompt-injection patterns. Injection screening is
        // skipped only for typed leaver events — the one path whose text never reaches a prompt.
        // A block throws GuardrailBlockedException; the Host maps INP-SIZE-* to 413 and other
        // codes to 403. All downstream steps use the sanitised text only.
        var inputGuardrail = InputGuardrails.Evaluate(
            request, applyInjectionScreening: !IntentRouter.IsDeterministicLeaverEvent(request.EventType), _guardrails);
        var guardedRequest = request with { Text = inputGuardrail.SanitizedText };
        state.RequestedText = guardedRequest.Text; // transient ([JsonIgnore]) for the relevance judge

        var routed = await IntentRouter.RouteAsync(guardedRequest, _gateway, state.JourneyId, cancellationToken).ConfigureAwait(false);

        // Input guardrail phase 2 (always-on LLM screening): every path except deterministic
        // leaver puts the sanitised text in a specialist prompt, so every such input is screened
        // by the Cheap-tier classifier — paraphrase evasion of the phase-1 patterns must not
        // suffice. Skipped only when screening is disabled or no real provider is configured
        // (stub gateway = deterministic-only offline mode). An inconclusive verdict fails closed
        // except on read-only queries, where the deterministic layers remain the gate.
        if (routed.Path != JourneyPath.LeaverDeprovisioning
            && _guardrails.EnableModelScreening
            && !_gateway.UsesStubProviders)
        {
            var verdict = await InputGuardrails.ScreenWithModelAsync(
                guardedRequest.Text ?? "", _gateway, state.JourneyId, cancellationToken).ConfigureAwait(false);
            if (verdict == GuardrailScreeningVerdict.Unknown)
            {
                // One retry after a short pause: free-tier provider outages are transient and
                // were observed failing closed on several consecutive journeys before recovering.
                await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
                verdict = await InputGuardrails.ScreenWithModelAsync(
                    guardedRequest.Text ?? "", _gateway, state.JourneyId, cancellationToken).ConfigureAwait(false);
            }
            if (verdict == GuardrailScreeningVerdict.Unsafe)
                throw new GuardrailBlockedException("INP-INJECT-02", "Input was classified as a prompt-injection or privilege-escalation attempt and was rejected before drafting.");
            if (verdict == GuardrailScreeningVerdict.Unknown && routed.Path != JourneyPath.ReadOnlyQuery)
                throw new GuardrailBlockedException("INP-INJECT-00", "Input screening classifier is unavailable or inconclusive; failing closed for non-read-only journeys. Retry shortly or contact IAM support.");
        }
        state.Path = routed.Path;
        state.Specialist = routed.Specialist;
        var routedBy = routed.DeterministicBypass ? "deterministic-event" : routed.Reason == "llm-classifier" ? "llm-classifier" : "classifier";
        AddEvent(state, "journey.received", JourneyPhase.Received, $"path={routed.Path}; routedBy={routedBy}; definition={definition.Id}@{definition.Version}");
        if (inputGuardrail.RedactedSecrets)
            AddEvent(state, "guardrail.input.redacted", JourneyPhase.Received, "credential-like content redacted from input before routing/model context");
        Save(state);

        using var journeyActivity = PlatformTracing.Source.StartActivity("journey.start");
        journeyActivity?.SetTag("journey.id", state.JourneyId);
        journeyActivity?.SetTag("journey.path", routed.Path.ToString());

        if (routed.Path == JourneyPath.OutOfScope)
        {
            // Greetings/off-topic chat: complete politely with a canned deflection — no specialist,
            // no model draft, nothing to approve or provision (silly questions must not error or hallucinate).
            state.Plan = new DraftPlan(state.IdentityId, [], false, false, OutOfScopeSummary, true);
            state.PlanHash = PlanHasher.Hash(state.Plan);
            state.Status = JourneyStatus.Completed;
            state.Phase = JourneyPhase.Terminal;
            AddEvent(state, "journey.completed", JourneyPhase.Terminal, "out-of-scope; no specialist engaged");
            Save(state);
            return Snapshot(state);
        }

        if (routed.Path == JourneyPath.LeaverDeprovisioning)
            return await CompleteDeterministicLeaverAsync(state, guardedRequest.Text, cancellationToken).ConfigureAwait(false);

        state.Phase = JourneyPhase.Draft;
        Save(state);
        var prompt = _contextBuilder.Build(routed.Specialist!.Value, state, guardedRequest.Text ?? "");
        // Enrichment text is service-sourced but carries free-text fields; redact credential-shaped
        // material before it enters any prompt (indirect-injection surface) — see Guardrails.cs.
        var demoContext = _demoClient is null
            ? ""
            : OutputGuardrails.SanitizeText(
                await _demoClient.EnrichContextAsync(state.IdentityId, guardedRequest.Text ?? "", cancellationToken).ConfigureAwait(false),
                8_000);

        // Grounding sets for the validation stage: what was requested plus what live
        // enrichment actually returned (entitlement/identity ids), nothing more.
        state.HasLiveEnrichment = !string.IsNullOrWhiteSpace(demoContext);
        state.GroundedEntitlementIds = guardedRequest.Entitlements
            .Concat(Regex.Matches(demoContext, @"ent-[a-z0-9][a-z0-9-]*").Select(m => m.Value))
            .Concat(Regex.Matches(guardedRequest.Text ?? "", @"ent-[a-z0-9][a-z0-9-]*").Select(m => m.Value))
            .Distinct(StringComparer.Ordinal).ToList();
        state.GroundedIdentityIds = new[] { state.IdentityId }
            .Concat(Regex.Matches(demoContext, @"id-[a-z0-9][a-z0-9-]*").Select(m => m.Value))
            .Concat(Regex.Matches(guardedRequest.Text ?? "", @"id-[a-z0-9][a-z0-9-]*").Select(m => m.Value))
            .Distinct(StringComparer.Ordinal).ToList();
        if (!string.IsNullOrWhiteSpace(demoContext))
            AddEvent(state, "context.enriched", JourneyPhase.Draft, demoContext.Length > 300 ? demoContext[..300] : demoContext);
        var userPrompt = prompt.DynamicSuffix +
            (string.IsNullOrWhiteSpace(demoContext) ? "" : "\n" + demoContext) +
            $"\nFACTS identity={state.IdentityId}; entitlements={string.Join(",", state.RequestedEntitlements)}; " +
            $"privileged={state.Privileged.ToString().ToLowerInvariant()}; sodConflict={state.SodConflict.ToString().ToLowerInvariant()}; " +
            $"text={guardedRequest.Text}";

        var outcome = await _workflow.RunAsync(state, prompt, userPrompt, _checkpointManager, cancellationToken).ConfigureAwait(false);
        state.LastMafCheckpointId = outcome.LastCheckpointId;

        if (outcome.AwaitingApproval)
        {
            var approvalRequest = outcome.ApprovalRequest!;
            var plan = JsonSerializer.Deserialize<DraftPlan>(approvalRequest.PlanJson, JsonOptions)!;
            state.Plan = plan;
            state.PlanHash = approvalRequest.PlanHash;
            state.Phase = JourneyPhase.ApprovalPending;
            state.Status = JourneyStatus.AwaitingApproval;
            state.Approval = new ApprovalRecord
            {
                PlanHash = approvalRequest.PlanHash,
                TargetIdentityId = approvalRequest.TargetIdentityId,
                RequiredRole = approvalRequest.RequiredRole,
                IssuedAtUtc = _clock.UtcNow,
                ExpiresAtUtc = _clock.UtcNow + _approvalExpiry,
            };
            if (_demoClient is not null)
                AddEvent(state, "draft.completed", JourneyPhase.Draft, $"specialist={state.Specialist}; summary={plan.Summary}");
            AddEvent(state, "approval.pending", JourneyPhase.ApprovalPending,
                $"planHash={approvalRequest.PlanHash}; requiredRole={approvalRequest.RequiredRole}; agentCritic={(string.IsNullOrEmpty(approvalRequest.AgentCriticSummary) ? "n/a" : "recorded")}");
            Save(state);
            return Snapshot(state);
        }

        return CompleteTerminalOutcome(state, outcome.PayloadJson);
    }

    public async Task<JourneySnapshot> ApproveAsync(
        string journeyId, string approverUserId, string approverRole, string? presentedPlanHash = null, CancellationToken cancellationToken = default)
    {
        var state = Load(journeyId);
        var approval = RequirePendingApproval(state);
        ValidateApproval(state, approval, approverUserId, approverRole, presentedPlanHash);

        approval.Consumed = true;
        approval.ApprovedByUserId = approverUserId;
        approval.ApprovedByRole = approverRole;
        AddEvent(state, "approval.granted", JourneyPhase.ApprovalPending, $"approver={approverUserId}; role={approverRole}; planHash={approval.PlanHash}");
        Save(state);

        var prompt = _contextBuilder.Build(state.Specialist!.Value, state, "");
        var outcome = await _workflow.ResumeAsync(state, prompt, _checkpointManager, new ApprovalResponse
        {
            Approved = true,
            ApproverUserId = approverUserId,
            ApproverRole = approverRole,
            PlanHash = approval.PlanHash,
            RequiredRole = approval.RequiredRole,
        }, cancellationToken).ConfigureAwait(false);
        state.LastMafCheckpointId = outcome.LastCheckpointId ?? state.LastMafCheckpointId;

        await ProvisionAsync(state, cancellationToken).ConfigureAwait(false);
        Verify(state);
        Save(state);
        return Snapshot(state);
    }

    public async Task<JourneySnapshot> RejectAsync(
        string journeyId, string approverUserId, string approverRole, CancellationToken cancellationToken = default)
    {
        var state = Load(journeyId);
        var approval = RequirePendingApproval(state);
        if (approverRole != approval.RequiredRole)
            throw new ApprovalRejectedException($"Approver role '{approverRole}' does not match required role '{approval.RequiredRole}'.");
        approval.Consumed = true;
        approval.ApprovedByUserId = approverUserId;
        approval.ApprovedByRole = approverRole;
        AddEvent(state, "approval.rejected", JourneyPhase.ApprovalPending, $"approver={approverUserId}; role={approverRole}; planHash={approval.PlanHash}");
        Save(state);

        var prompt = _contextBuilder.Build(state.Specialist!.Value, state, "");
        var outcome = await _workflow.ResumeAsync(state, prompt, _checkpointManager, new ApprovalResponse
        {
            Approved = false,
            ApproverUserId = approverUserId,
            ApproverRole = approverRole,
            PlanHash = approval.PlanHash,
            RequiredRole = approval.RequiredRole,
        }, cancellationToken).ConfigureAwait(false);
        state.LastMafCheckpointId = outcome.LastCheckpointId ?? state.LastMafCheckpointId;
        state.Status = JourneyStatus.Rejected;
        state.Phase = JourneyPhase.Terminal;
        AddEvent(state, "journey.rejected", JourneyPhase.Terminal, $"planHash={approval.PlanHash}");
        Save(state);
        return Snapshot(state);
    }

    /// <summary>Reloads a checkpointed journey (possibly from a new engine instance) and returns its snapshot.</summary>
    public Task<JourneySnapshot> ResumeAsync(string journeyId, CancellationToken cancellationToken = default)
    {
        var state = Load(journeyId);
        var definition = _definitions.Find(state.DefinitionId, state.DefinitionVersion);
        if (definition is null || definition.Digest != state.DefinitionDigest)
            throw new JourneyVersionMismatchException(
                $"Journey '{journeyId}' is pinned to {state.DefinitionId}@{state.DefinitionVersion} (digest {state.DefinitionDigest}), which is not the loaded definition. Restart or migrate explicitly.");
        return Task.FromResult(Snapshot(state));
    }

    public Task<JourneySnapshot> GetAsync(string journeyId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Snapshot(Load(journeyId)));

    private async Task<JourneySnapshot> CompleteDeterministicLeaverAsync(JourneyState state, string? text, CancellationToken cancellationToken)
    {
        if (_demoClient is not null)
        {
            var targetId = await _demoClient.ResolveIdentityIdAsync(text ?? "", state.IdentityId, cancellationToken).ConfigureAwait(false) ?? state.IdentityId;
            state.IdentityId = targetId;
            var detail = await _demoClient.DeprovisionIdentityAsync(targetId, cancellationToken).ConfigureAwait(false);
            if (detail is not null)
            {
                using var activity = PlatformTracing.Source.StartActivity("journey.leaver-deterministic");
                activity?.SetTag("journey.id", state.JourneyId);
                state.Phase = JourneyPhase.Provision;
                AddEvent(state, "provision.completed", JourneyPhase.Provision, $"deterministic leaver deprovisioning via demo services; {detail}");
                state.Phase = JourneyPhase.Verify;
                AddEvent(state, "verify.passed", JourneyPhase.Verify, "identity disabled in demo services");
                state.Status = JourneyStatus.Completed;
                state.Phase = JourneyPhase.Terminal;
                AddEvent(state, "journey.completed", JourneyPhase.Terminal, "deterministic");
                Save(state);
                return Snapshot(state);
            }
        }
        return CompleteDeterministicLeaver(state);
    }

    private JourneySnapshot CompleteDeterministicLeaver(JourneyState state)
    {
        // Deterministic-only path (tickets 04/09): no specialist, no model call, shell disables directly.
        using var activity = PlatformTracing.Source.StartActivity("journey.leaver-deterministic");
        activity?.SetTag("journey.id", state.JourneyId);
        state.Phase = JourneyPhase.Provision;
        if (state.StubEstate.TryGetValue(state.IdentityId, out var held)) held.Clear();
        if (!state.DisabledAccounts.Contains(state.IdentityId)) state.DisabledAccounts.Add(state.IdentityId);
        AddEvent(state, "provision.completed", JourneyPhase.Provision, "deterministic leaver deprovisioning; agent calls=0");
        state.Phase = JourneyPhase.Verify;
        AddEvent(state, "verify.passed", JourneyPhase.Verify, "all accounts disabled");
        state.Status = JourneyStatus.Completed;
        state.Phase = JourneyPhase.Terminal;
        AddEvent(state, "journey.completed", JourneyPhase.Terminal, "deterministic");
        Save(state);
        return Snapshot(state);
    }

    private JourneySnapshot CompleteTerminalOutcome(JourneyState state, string? payloadJson)
    {
        state.Phase = JourneyPhase.Terminal;
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            state.Status = JourneyStatus.Failed;
            state.BlockReason = "Workflow produced no outcome payload.";
            AddEvent(state, "journey.failed", JourneyPhase.Terminal, "missing-payload");
            Save(state);
            return Snapshot(state);
        }

        using var doc = JsonDocument.Parse(payloadJson);
        var root = doc.RootElement;
        string Str(string name) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? "" : "";

        if (root.TryGetProperty("Status", out _) || root.TryGetProperty("status", out _))
        {
            var status = Str("Status");
            if (status.Length == 0) status = Str("status");
            if (status == "clarify")
            {
                // Specialist returned complete=false with a clarifying question: surface it to a
                // human instead of burning turns re-prompting or guessing (no write performed).
                state.Status = JourneyStatus.NeedsHumanReview;
                state.DegradationSummary = OutputGuardrails.SanitizeText(Str("DegradationSummary"), 500);
                AddEvent(state, "draft.clarify", JourneyPhase.Draft, "specialist requested clarification; no write performed");
            }
            else if (status == "degraded")
            {
                state.Status = JourneyStatus.NeedsHumanReview;
                state.DegradationSummary = Str("DegradationSummary");
                if (state.DegradationSummary.Length == 0) state.DegradationSummary = Str("degradationSummary");
                // Final pre-release sanitisation of the user-facing degradation text.
                state.DegradationSummary = OutputGuardrails.SanitizeText(state.DegradationSummary ?? "", 500);
                AddEvent(state, "draft.degraded", JourneyPhase.Draft, "cap-or-budget-exhausted; routed to human review; no write performed");
            }
            else if (status == "pass" && Str("BlockCode").Length == 0 && root.TryGetProperty("ReadOnly", out var roEl) && roEl.ValueKind == JsonValueKind.True)
            {
                // Read-only query terminal outcome (routed around the approval gate): answer only, no write.
                // Final pre-release validation re-checks the payload before it becomes the answer.
                if (root.TryGetProperty("PlanJson", out var planEl2) && planEl2.ValueKind == JsonValueKind.String)
                {
                    state.Plan = JsonSerializer.Deserialize<DraftPlan>(planEl2.GetString()!, JsonOptions);
                    state.PlanHash = state.Plan is null ? null : PlanHasher.Hash(state.Plan);
                }
                var finalValidation = PlanValidator.Validate(state.Plan, new PlanValidationContext(
                    true, state.IdentityId, state.GroundedEntitlementIds, state.GroundedIdentityIds,
                    state.HasLiveEnrichment, state.Path, state.RequestedEntitlements));
                if (!finalValidation.Allowed)
                {
                    state.Status = JourneyStatus.BlockedByPolicy;
                    state.BlockReason = $"{finalValidation.Code}: {finalValidation.Reason}";
                    AddEvent(state, "validation.blocked", JourneyPhase.Terminal, $"code={finalValidation.Code}; final pre-release validation; answer withheld");
                }
                else
                {
                    state.Status = JourneyStatus.Completed;
                    AddEvent(state, "journey.completed", JourneyPhase.Terminal, "read-only query; no approval required");
                }
            }
            else
            {
                state.Status = JourneyStatus.BlockedByPolicy;
                var code = Str("BlockCode");
                var reason = Str("BlockReason");
                state.BlockReason = string.IsNullOrEmpty(code) ? reason : $"{code}: {reason}";
                if (root.TryGetProperty("PlanJson", out var planEl) && planEl.ValueKind == JsonValueKind.String)
                {
                    state.Plan = JsonSerializer.Deserialize<DraftPlan>(planEl.GetString()!, JsonOptions);
                    state.PlanHash = state.Plan is null ? null : PlanHasher.Hash(state.Plan);
                }
                AddEvent(state, "critic.blocked", JourneyPhase.DeterministicCritic, $"code={code}; deterministic-first; approval never opened");
            }
        }
        else
        {
            state.Status = JourneyStatus.Failed;
            state.BlockReason = "Unrecognised workflow outcome payload.";
            AddEvent(state, "journey.failed", JourneyPhase.Terminal, "unrecognised-payload");
        }
        Save(state);
        return Snapshot(state);
    }

    private async Task ProvisionAsync(JourneyState state, CancellationToken cancellationToken)
    {
        state.Phase = JourneyPhase.Provision;
        var idempotencyKey = $"provision:{state.JourneyId}:{state.PlanHash}";
        if (state.ExecutedIdempotencyKeys.Contains(idempotencyKey))
        {
            AddEvent(state, "provision.skipped", JourneyPhase.Provision, $"idempotencyKey={idempotencyKey}");
            return;
        }
        if (_demoClient is not null && state.Plan is not null)
        {
            var detail = await _demoClient.ExecuteProvisioningAsync(
                state.Plan,
                state.Approval?.ApprovedByUserId ?? state.CallerUserId,
                state.Approval?.RequiredRole ?? "manager",
                cancellationToken).ConfigureAwait(false);
            if (detail is not null)
            {
                if (!state.StubEstate.TryGetValue(state.IdentityId, out var heldLive))
                {
                    heldLive = [];
                    state.StubEstate[state.IdentityId] = heldLive;
                }
                foreach (var entitlement in state.Plan.Entitlements)
                    if (!heldLive.Contains(entitlement)) heldLive.Add(entitlement);
                state.ExecutedIdempotencyKeys.Add(idempotencyKey);
                AddEvent(state, "provision.completed", JourneyPhase.Provision, detail);
                return;
            }
        }
        if (!state.StubEstate.TryGetValue(state.IdentityId, out var held))
        {
            held = [];
            state.StubEstate[state.IdentityId] = held;
        }
        foreach (var entitlement in state.Plan!.Entitlements)
            if (!held.Contains(entitlement)) held.Add(entitlement);
        state.ExecutedIdempotencyKeys.Add(idempotencyKey);
        AddEvent(state, "provision.completed", JourneyPhase.Provision, $"entitlements={string.Join(",", state.Plan.Entitlements)}; onBehalfOf={state.CallerUserId}");
    }

    private void Verify(JourneyState state)
    {
        state.Phase = JourneyPhase.Verify;
        var held = state.StubEstate.GetValueOrDefault(state.IdentityId, []);
        var ok = state.Plan!.Entitlements.All(e => held.Contains(e));
        AddEvent(state, ok ? "verify.passed" : "verify.failed", JourneyPhase.Verify, ok ? "estate matches approved plan" : "estate does not match approved plan");
        state.Status = ok ? JourneyStatus.Completed : JourneyStatus.Failed;
        state.Phase = JourneyPhase.Terminal;
        if (ok) AddEvent(state, "journey.completed", JourneyPhase.Terminal, $"planHash={state.PlanHash}");
    }

    private ApprovalRecord RequirePendingApproval(JourneyState state)
    {
        if (state.Status != JourneyStatus.AwaitingApproval || state.Approval is null || state.Phase != JourneyPhase.ApprovalPending)
            throw new ApprovalRejectedException($"Journey '{state.JourneyId}' is not awaiting approval (status={state.Status}).");
        return state.Approval;
    }

    private void ValidateApproval(JourneyState state, ApprovalRecord approval, string approverUserId, string approverRole, string? presentedPlanHash)
    {
        if (approval.Consumed) throw new ApprovalRejectedException("Approval is single-use and has already been consumed.");
        if (_clock.UtcNow > approval.ExpiresAtUtc) throw new ApprovalRejectedException("Approval has expired; the plan must be re-simulated and re-approved.");
        // Segregation of duties: the requester cannot approve their own journey, and the target
        // identity cannot approve changes to themselves — role match alone is not sufficient.
        if (string.Equals(approverUserId, state.CallerUserId, StringComparison.OrdinalIgnoreCase))
            throw new ApprovalRejectedException("Approver cannot be the requesting caller (self-approval is not permitted).");
        if (string.Equals(approverUserId, state.IdentityId, StringComparison.OrdinalIgnoreCase))
            throw new ApprovalRejectedException("Approver cannot be the target identity (self-approval is not permitted).");
        if (!string.Equals(approval.PlanHash, state.PlanHash, StringComparison.Ordinal))
            throw new ApprovalRejectedException("Approval plan hash does not match the current plan; the plan is stale.");
        if (presentedPlanHash is not null && !string.Equals(presentedPlanHash, approval.PlanHash, StringComparison.Ordinal))
            throw new ApprovalRejectedException("Presented plan hash does not match the approved simulated plan; re-simulation and re-approval are required.");
        if (!string.Equals(approverRole, approval.RequiredRole, StringComparison.Ordinal))
            throw new ApprovalRejectedException($"Approver role '{approverRole}' does not match required role '{approval.RequiredRole}'.");
        if (string.IsNullOrWhiteSpace(approverUserId)) throw new ApprovalRejectedException("Approver identity is required.");
    }

    private JourneySnapshot Snapshot(JourneyState state)
    {
        var usage = _gateway.GetJourneyUsage(state.JourneyId);
        var provisioned = state.Path == JourneyPath.LeaverDeprovisioning
            ? []
            : state.StubEstate.GetValueOrDefault(state.IdentityId, []).ToList();
        return new JourneySnapshot(
            state.JourneyId, state.Status, state.Phase.ToString(), state.Path, state.Plan, state.PlanHash,
            state.Approval?.RequiredRole, state.Approval?.ExpiresAtUtc,
            usage.TotalTokens, usage.CostUsd, state.BlockReason, state.DegradationSummary,
            provisioned, state.Events.ToList());
    }

    private void AddEvent(JourneyState state, string type, JourneyPhase phase, string detail)
    {
        state.Events.Add(new JourneyEvent(state.Events.Count + 1, type, phase.ToString(), detail, _clock.UtcNow));
        state.Phase = phase;
        state.UpdatedAtUtc = _clock.UtcNow;
    }

    private string PathFor(string journeyId) => Path.Combine(_directory, $"{journeyId}.json");

    private void Save(JourneyState state)
    {
        lock (_saveLock)
        {
            state.UpdatedAtUtc = _clock.UtcNow;
            File.WriteAllText(PathFor(state.JourneyId), JsonSerializer.Serialize(state, JsonOptions));
        }
    }

    private JourneyState Load(string journeyId)
    {
        var path = PathFor(journeyId);
        if (!File.Exists(path)) throw new JourneyNotFoundException(journeyId);
        return JsonSerializer.Deserialize<JourneyState>(File.ReadAllText(path), JsonOptions)
            ?? throw new JourneyNotFoundException(journeyId);
    }
}
