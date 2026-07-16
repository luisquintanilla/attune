#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 14 - BFCL tool-selection, OPAQUE-NAME arm (LIVE, needs Azure OpenAI).
//
// The companion to sample 13. Same BFCL slice, same questions, same ground-truth semantics - the
// ONLY change is the tool NAME channel: every function is renamed to an uninformative id
// (fn_01..fn_13; see bfcl-slice-provenance.md for the legend). This is a deliberate, documented
// ablation that ISOLATES the tool-DESCRIPTION channel.
//
// Why this arm exists: sample 13 (native BFCL names) shows the tool axis SATURATED - a capable
// model reads "math_triangle_area_heron" and selects correctly even from a vague description, so
// description-optimization is a no-op (that is why the earlier hand-built tool axis was flat: no
// headroom, not a bug). Strip the name signal and the picture inverts: at baseline all 13 tools
// look identical ("fn_07: Returns a value."), the model cannot select, and the ONLY thing that can
// recover selection is the DESCRIPTION - which is exactly what Attune's reflective loop rewrites.
// The tool axis climbing here is the finding: the optimizer moves the axis WHEN there is headroom.
//
// Measured IN-SAMPLE (train == val). BFCL "multiple" provides ~one distinct question per function
// (the 2-row functions are near-duplicates), so a leakage-free held-out SELECTION split that also
// COVERS the trained functions is impossible on this data. This arm is therefore a recovery /
// capability test (can the loop discover discriminating descriptions from feedback?), not a
// generalization claim; sample 13 keeps the honest held-out split. See the provenance doc.
//
// Reads the repo-root bfcl-opaque-*.json, so run from the repo root:
//   dotnet run samples/14-bfcl-tool-selection-opaque.cs
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets.

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";
AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment} judge={settings.JudgeDeployment}");

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());

// Tool-only rows are scored judge-free (name match / abstain), so no judge calls fire - this stays
// cheap. The eval model doubles as the reflector that proposes tool-description mutations.
using IChatClient reflector = azure.GetChatClient(settings.JudgeDeployment).AsIChatClient();
using var pool = new SystemClientPool(
    deployment => azure.GetChatClient(deployment).AsIChatClient(),
    settings.SystemDeployment);

var composer = new SkillComposer(new DescriptionOverlapActivator());
ToolRegistry registry = await BfclToolLoader.LoadAsync("bfcl-opaque-tools.json");
Console.WriteLine($"tools={registry.AllToolNames.Count} (opaque)");

var harness = new UnifiedEvaluationHarness(pool, reflector, composer, registry);
// maxSkills:0 -> pure tool-axis run (system_prompt + tool:<name> components + GEPA merge only).
var optimizer = new AttuneGepaOptimizer(harness, reflector, registry, maxSkills: 0, rounds: 1);

// In-sample by necessity (see header): optimize and report on the same set.
IReadOnlyList<UnifiedScenario> all = await UnifiedScenarioLoader.LoadAsync("bfcl-opaque-scenarios.json");
Console.WriteLine($"rows={all.Count} (train == val, in-sample)\n");

// Deliberately weak seed: bare instruction, all 13 opaque tools on auto, no skills, every
// description vague. At baseline the model has NO basis to pick among 13 identical-looking tools.
var seed = new ChatOptionsOverlay(
    Instructions: "Answer the user's question.",
    EnabledTools: [.. registry.AllToolNames],
    ToolChoice: "auto");

// === Optimize the tool axis (in-sample) ===
FullOptimizationResult result = await optimizer.OptimizeAsync(seed, all, all);
ChatOptionsOverlay finalOverlay = result.BestOverlay;

// === Baseline vs optimized on the (in-sample) set: does the tool axis MOVE? ===
Console.WriteLine("\n== opaque names, in-sample: baseline vs optimized ==");
Console.WriteLine("| candidate | composite | tool | avg_tokens |");
Console.WriteLine("|---|---:|---:|---:|");
PrintRow("baseline", result.ValidationBaseline);
PrintRow("optimized", result.ValidationBest);

const string overlayPath = "optimized-bfcl-opaque.json";
const string scoreboardPath = "scoreboard-bfcl-opaque.md";
await finalOverlay.SaveAsync(overlayPath);
await Artifacts.WriteUnifiedScoreboardAsync(scoreboardPath, result);
Console.WriteLine($"\nsaved overlay -> {overlayPath}");
Console.WriteLine($"saved scoreboard -> {scoreboardPath}");

static void PrintRow(string label, UnifiedCandidateReport r) =>
    Console.WriteLine($"| {label,-9} | {r.Score:0.000} | {r.ToolScore:0.000} | {r.AverageTokens:0} |");
