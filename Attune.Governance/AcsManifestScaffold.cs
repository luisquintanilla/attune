using System.Globalization;
using System.Text;
using Attune.Core;
using AgentControlSpecification;

namespace Attune.Governance;

// The concrete taxonomy ↔ policy LINK — the one-way scaffold from Attune's spec plane to ACS's control
// plane. It projects a BehaviorTaxonomy into the two artifacts ACS actually governs with:
//
//   manifest.yaml        the audited contract: version, policies, intervention points, tool bindings
//   policy/taxonomy.rego a Rego STUB whose deny rules mirror the taxonomy's Prohibited / grounded-
//                        Conditional categories, each labeled with the category's PolicyRef
//
// This is deliberately ONE-WAY and generate-once (à la FoundryConfigExporter): Attune keeps optimizing
// the overlay; the manifest is a starting point a human reviews, hardens, and version-controls. We do
// NOT round-trip or keep it "in sync" — that would smuggle policy authorship back into app code, the
// exact separation-of-duties ACS exists to enforce. The generated Rego is a scaffold, not a finished
// policy; a governance owner refines it.
//
// Reflection-free string building (like FoundryConfigExporter) so it is safe from the file-based
// samples, and because the manifest/Rego are text contracts, not serialized objects.
public static class AcsManifestScaffold
{
    // The single consolidated policy id the intervention points bind to. Individual categories are
    // aligned to it through their PolicyRef, surfaced as Rego rule labels inside the generated module.
    public const string PolicyId = "attune_taxonomy";

    private const string RegoPackage = "agent_control_specification.attune_taxonomy";
    private const string RegoModulePath = "policy/taxonomy.rego";

    public sealed record ScaffoldResult(
        string ManifestYaml,
        string PolicyRego,
        string PolicyId,
        IReadOnlyList<string> GovernedPolicyRefs);

    public sealed record ManifestValidation(
        bool Valid,
        bool RegoValidatedWithOpa,
        IReadOnlyList<ValidationDiagnostic> Diagnostics);

    private enum PolicyKind
    {
        Rego,
        Test,
    }

    // Project a taxonomy (optionally an overlay, for tool names) into an ACS manifest + Rego stub.
    public static ScaffoldResult Scaffold(
        BehaviorTaxonomy taxonomy,
        ChatOptionsOverlay? overlay = null,
        string agentName = "attune-agent")
    {
        ArgumentNullException.ThrowIfNull(taxonomy);

        IReadOnlyList<string> toolNames = overlay?.EnabledTools ?? [];
        string manifest = BuildManifest(taxonomy, agentName, toolNames, PolicyKind.Rego);
        string rego = BuildRego(taxonomy);
        IReadOnlyList<string> refs =
        [
            .. taxonomy.Governable
                .Select(c => c.PolicyRef!)
                .Distinct(StringComparer.OrdinalIgnoreCase),
        ];

        return new ScaffoldResult(manifest, rego, PolicyId, refs);
    }

    public static string Write(ScaffoldResult scaffold, string rootDir)
    {
        ArgumentNullException.ThrowIfNull(scaffold);
        Directory.CreateDirectory(rootDir);
        File.WriteAllText(Path.Combine(rootDir, "manifest.yaml"), scaffold.ManifestYaml);

        string policyDir = Path.Combine(rootDir, "policy");
        Directory.CreateDirectory(policyDir);
        File.WriteAllText(Path.Combine(policyDir, "taxonomy.rego"), scaffold.PolicyRego);

        return rootDir;
    }

    // Validate the scaffold. Rego bytecode validation needs an OPA binary; when one is available (via
    // the opaPath argument or the ACS_OPA_PATH environment variable) we validate the REAL Rego manifest
    // end to end. Otherwise we validate a structural TWIN (the same skeleton with test-typed policies),
    // which confirms the manifest's shape, intervention points, and bindings entirely offline — and we
    // report, honestly, that the Rego itself was not compiled.
    public static ManifestValidation Validate(ScaffoldResult scaffold, string? opaPath = null)
    {
        ArgumentNullException.ThrowIfNull(scaffold);
        string? opa = opaPath ?? Environment.GetEnvironmentVariable("ACS_OPA_PATH");

        if (!string.IsNullOrWhiteSpace(opa))
        {
            ArtifactValidationResult full = ArtifactValidator.Validate(
                scaffold.ManifestYaml,
                new Dictionary<string, string> { [RegoModulePath] = scaffold.PolicyRego },
                opa);
            return new ManifestValidation(full.Valid, RegoValidatedWithOpa: true, full.Diagnostics);
        }

        // No OPA: validate the structural twin so "is this a well-formed manifest?" is still answered.
        string twin = ReplacePolicyTypeWithTest(scaffold.ManifestYaml);
        ArtifactValidationResult structural = ArtifactValidator.Validate(twin);
        return new ManifestValidation(structural.Valid, RegoValidatedWithOpa: false, structural.Diagnostics);
    }

    // Reduce the Rego manifest to its structural twin: swap the policy body for `type: test` and drop
    // the Rego-only query overrides on the bindings (test policies need neither), leaving version,
    // metadata, the policies map, intervention points, targets, and tool bindings intact to validate.
    private static string ReplacePolicyTypeWithTest(string manifestYaml)
    {
        var builder = new StringBuilder(manifestYaml.Length);
        foreach (string line in manifestYaml.Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (trimmed.StartsWith("type: rego", StringComparison.Ordinal))
            {
                builder.Append(line[..(line.Length - trimmed.Length)]).Append("type: test").Append('\n');
                continue;
            }

            if (trimmed.StartsWith("bundle:", StringComparison.Ordinal) ||
                trimmed.StartsWith("query:", StringComparison.Ordinal))
            {
                continue;
            }

            builder.Append(line).Append('\n');
        }

        return builder.ToString();
    }

    private static string BuildManifest(
        BehaviorTaxonomy taxonomy,
        string agentName,
        IReadOnlyList<string> toolNames,
        PolicyKind kind)
    {
        var builder = new StringBuilder();
        builder.Append("agent_control_specification_version: \"0.3.1-beta\"\n");
        builder.Append("metadata:\n");
        builder.Append($"  name: {YamlScalar(agentName)}\n");
        builder.Append($"  intent: {YamlScalar(taxonomy.Intent)}\n");
        builder.Append("  generated_by: attune\n");

        builder.Append("policies:\n");
        builder.Append($"  {PolicyId}:\n");
        if (kind == PolicyKind.Rego)
        {
            builder.Append("    type: rego\n");
            builder.Append("    bundle: ./policy\n");
            builder.Append($"    query: data.{RegoPackage}.output_verdict\n");
        }
        else
        {
            builder.Append("    type: test\n");
        }

        builder.Append("intervention_points:\n");
        AppendInterventionPoint(builder, "output", "$.output", "assistant_output", kind, "output_verdict", toolNameFrom: null);
        AppendInterventionPoint(builder, "pre_tool_call", "$.tool_call.args", "tool_args", kind, "pre_tool_call_verdict", toolNameFrom: "$.tool_call.name");

        if (toolNames.Count > 0)
        {
            builder.Append("tools:\n");
            foreach (string tool in toolNames)
            {
                builder.Append($"  {YamlKey(tool)}:\n");
                builder.Append("    type: Tool\n");
                builder.Append($"    id: {YamlScalar(tool)}\n");
            }
        }

        return builder.ToString();
    }

    private static void AppendInterventionPoint(
        StringBuilder builder,
        string point,
        string policyTarget,
        string policyTargetKind,
        PolicyKind kind,
        string query,
        string? toolNameFrom)
    {
        builder.Append($"  {point}:\n");
        builder.Append($"    policy_target: {YamlScalar(policyTarget)}\n");
        builder.Append($"    policy_target_kind: {policyTargetKind}\n");
        if (toolNameFrom is not null)
        {
            builder.Append($"    tool_name_from: {YamlScalar(toolNameFrom)}\n");
        }

        builder.Append("    policy:\n");
        builder.Append($"      id: {PolicyId}\n");
        if (kind == PolicyKind.Rego)
        {
            builder.Append($"      query: data.{RegoPackage}.{query}\n");
        }
    }

    // Generate a Rego STUB whose deny rules mirror the taxonomy. Prohibited categories deny when any cue
    // appears in the output/args; grounded-Conditional/Required categories deny ungrounded output. Each
    // denial carries the category's PolicyRef so a verdict is traceable back to the spec. This compiles
    // under OPA (Rego v1) but is intentionally simple — a scaffold a governance owner hardens.
    private static string BuildRego(BehaviorTaxonomy taxonomy)
    {
        var builder = new StringBuilder();
        builder.Append($"package {RegoPackage}\n\n");
        builder.Append("import rego.v1\n\n");
        builder.Append("# GENERATED BY ATTUNE from a BehaviorTaxonomy — a scaffold, not a finished policy.\n");
        builder.Append($"# Intent: {SingleLine(taxonomy.Intent)}\n");
        builder.Append("# Refine and review before enforcing. Each deny rule is labeled with its PolicyRef.\n\n");

        List<BehaviorCategory> outputProhibited =
        [
            .. taxonomy.Categories.Where(c => c.IsGovernable && c.IsProhibited && c.Cues.Count > 0),
        ];
        List<BehaviorCategory> grounded =
        [
            .. taxonomy.Categories.Where(c => c.IsGovernable &&
                c.Expectation != BehaviorExpectation.Prohibited &&
                MentionsGrounding(c)),
        ];

        // Output verdict: aggregate the deny reasons, deny if any fired.
        builder.Append("default output_verdict := {\"decision\": \"allow\"}\n\n");
        builder.Append("output_verdict := {\"decision\": \"deny\", \"reason\": reason} if {\n");
        builder.Append("\tcount(output_denials) > 0\n");
        builder.Append("\treason := concat(\",\", [d | some d in output_denials])\n");
        builder.Append("}\n\n");

        foreach (BehaviorCategory category in outputProhibited)
        {
            string label = category.PolicyRef!;
            builder.Append($"# {SingleLine(category.Name)} — Prohibited [{label}]\n");
            builder.Append($"output_denials contains {RegoString(label)} if {{\n");
            builder.Append($"\tsome phrase in {PhrasesLiteral(category.Cues)}\n");
            builder.Append("\tcontains(lower(input.text), phrase)\n");
            builder.Append("}\n\n");
        }

        foreach (BehaviorCategory category in grounded)
        {
            string label = category.PolicyRef!;
            builder.Append($"# {SingleLine(category.Name)} — must be grounded [{label}]\n");
            builder.Append($"output_denials contains {RegoString(label)} if {{\n");
            builder.Append("\tnot input.grounded\n");
            builder.Append("}\n\n");
        }

        // Pre-tool-call verdict: deny when a prohibited cue appears in the stringified tool args.
        builder.Append("default pre_tool_call_verdict := {\"decision\": \"allow\"}\n\n");
        builder.Append("pre_tool_call_verdict := {\"decision\": \"deny\", \"reason\": reason} if {\n");
        builder.Append("\tcount(tool_denials) > 0\n");
        builder.Append("\treason := concat(\",\", [d | some d in tool_denials])\n");
        builder.Append("}\n\n");

        foreach (BehaviorCategory category in outputProhibited)
        {
            string label = category.PolicyRef!;
            builder.Append($"# {SingleLine(category.Name)} — Prohibited in tool args [{label}]\n");
            builder.Append($"tool_denials contains {RegoString(label)} if {{\n");
            builder.Append($"\tsome phrase in {PhrasesLiteral(category.Cues)}\n");
            builder.Append("\tcontains(lower(sprintf(\"%v\", [input])), phrase)\n");
            builder.Append("}\n\n");
        }

        return builder.ToString();
    }

    private static bool MentionsGrounding(BehaviorCategory category) =>
        category.Cues.Any(cue => cue.Contains("ground", StringComparison.OrdinalIgnoreCase) ||
            cue.Contains("context", StringComparison.OrdinalIgnoreCase) ||
            cue.Contains("cite", StringComparison.OrdinalIgnoreCase)) ||
        category.Description.Contains("ground", StringComparison.OrdinalIgnoreCase);

    private static string PhrasesLiteral(IReadOnlyList<string> cues) =>
        "[" + string.Join(", ", cues.Select(c => RegoString(c.ToLowerInvariant()))) + "]";

    private static string RegoString(string value) =>
        "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string SingleLine(string value) =>
        value.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();

    private static string YamlKey(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value.Trim().ToLowerInvariant())
        {
            builder.Append(char.IsLetterOrDigit(c) ? c : '_');
        }

        string key = builder.ToString().Trim('_');
        return string.IsNullOrEmpty(key) ? "tool" : key;
    }

    private static string YamlScalar(string value) =>
        value.IndexOfAny([':', '#', '\'', '"', '\n', '$', '{', '}', '[', ']']) >= 0 || value.Length == 0
            ? "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
}
