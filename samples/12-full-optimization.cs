#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 12 - Full optimization, all at once (LIVE, needs Azure OpenAI).
//
// The all-in-one (mini-GEPA) pipeline. Instead of four standalone optimizers each with its own
// dataset, scorer, and JSON, this optimizes the WHOLE ChatOptionsOverlay - instructions, per-tool
// descriptions, and per-skill bodies - against ONE unified dataset and ONE multi-objective rubric.
// It adopts GEPA's technique in full: pick one addressable component, reflect on its failing traces,
// mutate it, keep a per-instance Pareto population for parent diversity, a skill-discovery move for
// uncovered failures, and system-aware MERGE that recombines two frontier candidates' different wins.
// A child is kept in the pool when it beats its PARENT; the final overlay is the pool argmax. Every
// role is an IChatClient (system-under-test = the pool; reflector + judge = the eval model); the
// candidate is the overlay; the trace is the ChatResponse. Model selection is a SEPARATE outer sweep
// (a deployment can't be reflectively rewritten), exactly as Foundry/DSPy/GEPA treat it.
//
// The unified dataset (unified-scenarios.json) exercises all four objectives at once:
//   answer quality  - grounded elevation + river questions (F1 + equivalence + citation, minus a
//                     groundedness hallucination penalty),
//   tool selection  - context-free questions: population/timezone/distance (right function called?)
//                     PLUS BFCL-style irrelevance lures (expectedTool="none") where no enabled tool
//                     applies and the win is to ABSTAIN - so the tool DESCRIPTIONS carry the signal,
//   skill activation- elevation questions carry expectedSkill=elevation-summary (did it fire?), while
//                     every context-free question carries expectedSkill="none" (a distractor skill
//                     over-fires there at baseline, so the win is to narrow skilldesc:general-lookup),
//   tokens          - the cost proxy (fewer is better), always applicable.
// The baseline seeds TWO skills: elevation-summary (weak body -> answer headroom) and a broad
// general-lookup distractor (over-activates -> skill-axis headroom); the river questions are
// UNCOVERED, so the discovery move should synthesize a new skill for them.
//
// Reads the repo-root unified-scenarios.json, so run from the repo root:
//   dotnet run samples/12-full-optimization.cs
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets. To also run the model
// sweep, set a comma-separated AzureOpenAI:SystemDeployments secret (>= 2 deployments).

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";
AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment} judge={settings.JudgeDeployment} deployments=[{string.Join(", ", settings.SystemDeployments)}]");

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());

// The eval model plays BOTH the judge (scores answers) and the reflector (proposes mutations).
using IChatClient judge = azure.GetChatClient(settings.JudgeDeployment).AsIChatClient();

// The pool lazily builds + caches one system client per deployment; the harness resolves the
// system client from each candidate overlay's Model via this pool (used by the model sweep).
using var pool = new SystemClientPool(
    deployment => azure.GetChatClient(deployment).AsIChatClient(),
    settings.SystemDeployment);

// Progressive-disclosure activation is deterministic (token overlap vs. each skill's description),
// so it stays offline-reproducible. The registry supplies three real tools + three distractors; the
// seed enables ALL SIX so tool selection must disambiguate by description - including abstaining on
// the irrelevance lures, where every enabled tool is a tempting-but-wrong option.
var composer = new SkillComposer(new DescriptionOverlapActivator());
ToolRegistry registry = ToolRegistry.CreateDefault();

var harness = new UnifiedEvaluationHarness(pool, judge, composer, registry);
var optimizer = new AttuneGepaOptimizer(harness, judge, registry, maxSkills: 6, rounds: 1, minibatch: 4);

UnifiedScenarioSplit split = await UnifiedScenarioLoader.LoadSplitAsync("unified-scenarios.json");
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}\n");

// Deliberately weak seed: a bare instruction, all six tools (3 real + 3 distractors) on auto, and TWO
// baseline skills. elevation-summary has a RICH description (fires on elevation tasks) but a WEAK body
// (real answer-quality headroom). general-lookup is a DISTRACTOR: a deliberately broad activation cue
// that OVER-FIRES on every context-free task (which all carry expectedSkill="none"), so the baseline
// skill axis craters - the reflective loop has to NARROW skilldesc:general-lookup for it to recover.
// Everything here is a decision variable the unified loop is free to rewrite.
var seed = new ChatOptionsOverlay(
    Instructions: "Answer the user's question.",
    EnabledTools: ["lookup_population", "get_timezone", "convert_distance", "lookup_stat", "convert_units", "get_city_info"],
    ToolChoice: "auto",
    Skills:
    [
        new Skill(
            Name: "elevation-summary",
            Description: "Handles questions about the elevation, height, or altitude of a mountain, peak, ridge, or summit - how tall or how high a landform stands in meters.",
            Body: "Answer the question."),
        new Skill(
            Name: "general-lookup",
            Description: "Look up, convert, or state any value, number, amount, population, people, distance, area, time zone, temperature, currency, weather, year, founded date, mayor, or general fact about a place, city, or country such as Metroville, Port Aurora, or Lakeside.",
            Body: "Give a brief, direct answer.")
    ]);

// === Optimize everything at once ===
FullOptimizationResult result = await optimizer.OptimizeAsync(seed, split.Train, split.Validation);

ChatOptionsOverlay finalOverlay = result.BestOverlay;

// === Model selection: a separate outer sweep over the deployment search space ===
ModelSweepResult? modelSweep = null;
UnifiedCandidateReport? finalValidation = null;
if (settings.SystemDeployments.Count > 1)
{
    Console.WriteLine("\n== model sweep (holding the optimized overlay fixed) ==");
    modelSweep = await optimizer.SweepModelsAsync(finalOverlay, settings.SystemDeployments, split.Train, lambda: 0.3);
    finalOverlay = modelSweep.BestOverlay;
    Console.WriteLine($"winning model: {modelSweep.Winner.Deployment}");

    // Re-measure the winner (optimized overlay + chosen model) on the held-out split.
    finalValidation = await harness.EvaluateAsync(result.Best.Iteration, finalOverlay, split.Validation);
}

// === One overlay, one scoreboard ===
Console.WriteLine("\n== held-out validation: baseline vs optimized ==");
Console.WriteLine("| candidate | composite | answer | tool | skill | avg_tokens |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|");
PrintRow("baseline", result.ValidationBaseline);
PrintRow("optimized", finalValidation ?? result.ValidationBest);

const string overlayPath = "optimized.json";
const string scoreboardPath = "scoreboard.md";
await finalOverlay.SaveAsync(overlayPath);
await Artifacts.WriteUnifiedScoreboardAsync(scoreboardPath, result, modelSweep, finalValidation);
Console.WriteLine($"\nsaved overlay -> {overlayPath}");
Console.WriteLine($"saved scoreboard -> {scoreboardPath}");

// === Runtime consumption: attach the optimized overlay to a PLAIN IChatClient ===
// The cleverness stayed offline; deployment is just a delegating client that applies the overlay
// (composes skills for the task, attaches the tools, sets instructions + decoding) on every call.
Console.WriteLine("\n== runtime: OverlayChatClient over a plain client (held-out question) ==");
ChatOptionsOverlay deployed = await ChatOptionsOverlay.LoadAsync(overlayPath);

using IChatClient plain = new ChatClientBuilder(
        azure.GetChatClient(deployed.Model ?? settings.SystemDeployment).AsIChatClient())
    .UseFunctionInvocation()
    .Build();
using IChatClient runtime = new OverlayChatClient(plain, deployed, registry, composer);

var messages = new[] { new ChatMessage(ChatRole.User, "How many people live in Metroville?") };
ChatResponse answer = await runtime.GetResponseAsync(messages);
Console.WriteLine($"final answer: {answer.Text}");

static void PrintRow(string label, UnifiedCandidateReport r) =>
    Console.WriteLine($"| {label,-9} | {r.Score:0.000} | {r.AnswerScore:0.000} | {r.ToolScore:0.000} | {r.SkillScore:0.000} | {r.AverageTokens:0} |");
