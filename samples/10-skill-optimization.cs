#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 10 - Skill optimization: improve + discover (LIVE, needs Azure OpenAI).
//
// The Foundry "skills" target. Skills are reusable, named instruction fragments applied by
// PROGRESSIVE DISCLOSURE: the model always sees the skill catalog (name + description), but a
// skill's full BODY is injected only when the task matches its description. This sample:
//   IMPROVE  - starts with one baseline skill ("population-summary") whose body is weak, and
//              rewrites the BODY (never the description) from failing examples.
//   DISCOVER - the dataset also has "elevation" questions that NO baseline skill covers; the
//              optimizer synthesizes a brand-new skill for them (deduped + capped).
// It optimizes on a TRAIN split and reports on a HELD-OUT validation split.
//
// Reads the repo-root skill-scenarios.json, so run from the repo root:
//   dotnet run samples/10-skill-optimization.cs
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets.

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";
AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment} judge={settings.JudgeDeployment}");

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());
using IChatClient system = azure.GetChatClient(settings.SystemDeployment).AsIChatClient();
using IChatClient judge = azure.GetChatClient(settings.JudgeDeployment).AsIChatClient();

SkillScenarioSplit split = await SkillScenarioLoader.LoadSplitAsync("skill-scenarios.json");
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}");

// Minimal base instruction on purpose: the SKILLS carry the "state the exact fact + cite [context]"
// guidance, so both the improved and discovered skills visibly move the numbers.
const string fixedInstruction = "Answer the user's question.";

// One baseline skill with a RICH description (so the deterministic activator fires) but a WEAK
// body (so there is real headroom to improve). The "elevation" questions have no baseline skill.
Skill[] baselineSkills =
[
    new Skill(
        Name: "population-summary",
        Description: "Handles questions about how many people, residents, or inhabitants live in a city, town, or place - population size, demographics, and census counts.",
        Body: "Answer the question.")
];

// Progressive-disclosure activation is deterministic (token overlap vs. each skill's description).
var composer = new SkillComposer(new DescriptionOverlapActivator());
var harness = new SkillEvaluationHarness(system, judge, composer);
var optimizer = new SkillReflectiveOptimizer(harness, judge, maxSkills: 4);

SkillOptimizationResult result = await optimizer.OptimizeAsync(
    baselineSkills, fixedInstruction, split.Train, split.Validation, iterations: 2);

Console.WriteLine("\n== before/after (held-out validation) ==");
Console.WriteLine("| candidate | score | equivalence | f1 | citation_rate | expected_skill_fired |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|");
Console.WriteLine($"| baseline  | {result.ValidationBaseline.Score:0.000} | {result.ValidationBaseline.AverageEquivalence:0.000} | {result.ValidationBaseline.AverageF1:0.000} | {result.ValidationBaseline.CitationRate:0.000} | {result.ValidationBaseline.ExpectedSkillActivationRate:0.000} |");
Console.WriteLine($"| optimized | {result.ValidationBest.Score:0.000} | {result.ValidationBest.AverageEquivalence:0.000} | {result.ValidationBest.AverageF1:0.000} | {result.ValidationBest.CitationRate:0.000} | {result.ValidationBest.ExpectedSkillActivationRate:0.000} |");

Console.WriteLine("\n== final skill set ==");
foreach (Skill skill in result.Best.Overlay.Skills ?? [])
{
    Console.WriteLine($"- {skill.Name}: {skill.Description}");
    Console.WriteLine($"    body: {skill.Body}");
}
