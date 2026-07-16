#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 13 - BFCL tool-selection slice (LIVE, needs Azure OpenAI).
//
// Hardens Attune's TOOL axis on a real, recognized benchmark instead of hand-written rows: a
// curated slice of the Berkeley Function-Calling Leaderboard (BFCL, ShishirPatil/gorilla,
// Apache-2.0 - see bfcl-slice-provenance.md). It reuses the SAME mini-GEPA optimizer, harness, and
// ExpectedToolEvaluator as sample 12 - nothing about the core changed; only the data + registry.
//
// The setup is a pure tool-selection stage (no answer or skill objectives), so the ONLY thing the
// optimizer can move is the system prompt and the per-tool descriptions:
//   * registry (bfcl-tools.json) = 13 real, CONFUSABLE quantitative-computation functions
//     (geometry + number theory + kinematics: area_circle vs area_triangle vs triangle_area_heron;
//     gcd vs hcf; displacement vs final_velocity), all offered on every call so selection is hard,
//     each seeded with a DELIBERATELY VAGUE description ("Returns a value.") - that vagueness is the
//     headroom that lets the tool axis move;
//   * scenarios (bfcl-scenarios.json) = 13 selection questions (expectedTool = the sanitized
//     ground-truth function) + 8 out-of-domain BFCL irrelevance questions (expectedTool="none",
//     where the win is to ABSTAIN - scored judge-free). 14 train / 7 validation.
// The reflective loop rewrites tool:<name> from the selection failures; the held-out tool score
// climbing is the finding this sample exists to produce.
//
// Reads the repo-root bfcl-*.json, so run from the repo root:
//   dotnet run samples/13-bfcl-tool-selection.cs
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets.

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";
AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment} judge={settings.JudgeDeployment}");

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());

// The eval model plays the reflector (proposes tool-description mutations). No judge calls fire
// here: tool-only rows are scored judge-free (name match / abstain), so this stays cheap.
using IChatClient reflector = azure.GetChatClient(settings.JudgeDeployment).AsIChatClient();
using var pool = new SystemClientPool(
    deployment => azure.GetChatClient(deployment).AsIChatClient(),
    settings.SystemDeployment);

// The registry is the vendored BFCL tool union: 13 declaration-only stubs, each seeded vague. The
// composer is required by the harness but never fires (the seed carries no skills).
var composer = new SkillComposer(new DescriptionOverlapActivator());
ToolRegistry registry = await BfclToolLoader.LoadAsync("bfcl-tools.json");
Console.WriteLine($"tools={registry.AllToolNames.Count}");

var harness = new UnifiedEvaluationHarness(pool, reflector, composer, registry);
// maxSkills:0 disables skill discovery - this is a pure tool-axis run (system_prompt + tool:<name>
// components only, plus GEPA merge across them).
var optimizer = new AttuneGepaOptimizer(harness, reflector, registry, maxSkills: 0, rounds: 1);

UnifiedScenarioSplit split = await UnifiedScenarioLoader.LoadSplitAsync("bfcl-scenarios.json");
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}\n");

// Deliberately weak seed: a bare instruction, all 13 tools on auto, no skills. Every tool
// description is vague ("Returns a value."), so at baseline the model must pick among 13
// near-synonyms from the NAME alone - the reflective loop earns its keep by writing descriptions
// that disambiguate them (and that scope each tool tightly enough to abstain on irrelevance).
var seed = new ChatOptionsOverlay(
    Instructions: "Answer the user's question.",
    EnabledTools: [.. registry.AllToolNames],
    ToolChoice: "auto");

// === Optimize the tool axis ===
FullOptimizationResult result = await optimizer.OptimizeAsync(seed, split.Train, split.Validation);
ChatOptionsOverlay finalOverlay = result.BestOverlay;

// === One overlay, one scoreboard (held-out: baseline vs optimized) ===
Console.WriteLine("\n== held-out validation: baseline vs optimized ==");
Console.WriteLine("| candidate | composite | tool | avg_tokens |");
Console.WriteLine("|---|---:|---:|---:|");
PrintRow("baseline", result.ValidationBaseline);
PrintRow("optimized", result.ValidationBest);

const string overlayPath = "optimized-bfcl.json";
const string scoreboardPath = "scoreboard-bfcl.md";
await finalOverlay.SaveAsync(overlayPath);
await Artifacts.WriteUnifiedScoreboardAsync(scoreboardPath, result);
Console.WriteLine($"\nsaved overlay -> {overlayPath}");
Console.WriteLine($"saved scoreboard -> {scoreboardPath}");

static void PrintRow(string label, UnifiedCandidateReport r) =>
    Console.WriteLine($"| {label,-9} | {r.Score:0.000} | {r.ToolScore:0.000} | {r.AverageTokens:0} |");
