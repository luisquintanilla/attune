using Attune.Core;
using AgentControlSpecification;
using AgentControlSpecification.AI;
using Microsoft.Extensions.AI;

namespace Attune.Governance;

// The CONTROL plane at SERVING time — the HARD, fail-closed half of the composition.
//
// Attune optimizes an overlay (soft/probabilistic: "make it better"); ACS enforces a manifest
// (hard/deterministic: "is it allowed?"). Those are different questions, so they compose as different
// wrappers over the SAME IChatClient rather than being folded into one another:
//
//   inner IChatClient                      (the raw model)
//     -> OverlayChatClient(optimizedOverlay)   Attune: apply the optimized instructions/tools/skills
//       -> .AsGuarded(control, Enforce)         ACS:    veto anything the policy forbids, fail-closed
//
// The order matters and is deliberate: optimization happens INSIDE the guard, so the guard sees exactly
// what the model will actually be asked to do (post-overlay) and has the FINAL say. A denied turn throws
// AgentControlBlockedException — enforcement is not a score to trade off, it is a wall. That is the whole
// reason we CONSUME ACS instead of teaching the optimizer to "avoid bad outputs": a probabilistic loss
// can be regressed against; a deterministic, audited manifest cannot be prompted away.
//
// This is the crisp counterpart to AcsVerdictEvaluator, which runs the SAME control in EvaluateOnly to
// produce demote-only signals offline. Same manifest, two surfaces: measure (soft) vs. enforce (hard).
public static class GuardedOverlay
{
    // Wrap an already-composed client (e.g. an OverlayChatClient serving the optimized overlay) with ACS
    // enforcement. Default EnforcementMode.Enforce = hard/fail-closed: a Deny verdict throws
    // AgentControlBlockedException; an Escalate that needs approval throws AgentControlSuspendedException.
    public static IChatClient Wrap(
        IChatClient optimizedClient,
        AgentControl control,
        EnforcementMode mode = EnforcementMode.Enforce,
        ApprovalResolver? approvalResolver = null) =>
        optimizedClient.AsGuarded(control, mode, approvalResolver);

    // Convenience: compose the optimized overlay onto a raw client AND guard it, in the correct order
    // (optimize inside, enforce outside). This is the serving-time factory a host would call once.
    public static IChatClient Create(
        IChatClient innerClient,
        ChatOptionsOverlay overlay,
        AgentControl control,
        ToolRegistry? registry = null,
        SkillComposer? composer = null,
        EnforcementMode mode = EnforcementMode.Enforce,
        ApprovalResolver? approvalResolver = null)
    {
        var optimized = new OverlayChatClient(innerClient, overlay, registry, composer);
        return Wrap(optimized, control, mode, approvalResolver);
    }
}
