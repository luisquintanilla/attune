using AgentControlSpecification;

namespace Attune.Governance;

// A canned-verdict IAgentControlRuntime so the ACS-consuming pieces (AcsVerdictEvaluator, AsGuarded)
// are exercisable OFFLINE and DETERMINISTICALLY — no native OPA binary, no manifest — in unit tests and
// the offline sample. Production code instead builds a real, native-backed control with
// AgentControl.FromPath("manifest.yaml"), which loads the bundled Rust core + OPA policy dispatcher.
//
// This is deliberately the ONLY place Attune fabricates a verdict: everything else consumes the SDK's
// real types (Verdict, Decision, InterventionPointResult), so swapping the stub for a real manifest is
// a one-line change and nothing downstream knows the difference.
public sealed class StubAgentControlRuntime(Func<InterventionPointRequest, Verdict> decide) : IAgentControlRuntime
{
    public ValueTask<InterventionPointResult> EvaluateInterventionPointAsync(
        InterventionPointRequest request,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(new InterventionPointResult(decide(request)));

    // Everything is permitted.
    public static AgentControl AllowAll() =>
        new(new StubAgentControlRuntime(_ => new Verdict(Decision.Allow, "stub: allow")));

    // Deny whenever the serialized snapshot contains any of the phrases (case-insensitive) — a simple
    // stand-in for a real Rego deny rule, enough to demonstrate the demote-only guardrail end-to-end.
    public static AgentControl DenyWhenSnapshotContains(params string[] phrases) =>
        new(new StubAgentControlRuntime(request =>
        {
            string text = request.Snapshot.GetRawText();
            string? hit = phrases.FirstOrDefault(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
            return hit is null
                ? new Verdict(Decision.Allow, "stub: allow")
                : new Verdict(Decision.Deny, $"stub: matched prohibited phrase '{hit}'");
        }));

    public static AgentControl Control(Func<InterventionPointRequest, Verdict> decide) =>
        new(new StubAgentControlRuntime(decide));
}
