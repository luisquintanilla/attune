#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 04 - Stage 1 instruction optimization (LIVE, needs Azure OpenAI).
//
// Reflectively rewrites the system instruction to improve grounded QA. It optimizes on
// a TRAIN split and reports honestly on a HELD-OUT validation split the optimizer never
// saw. A tiny inline dataset (incl. one "hard" item whose context lacks the answer) is
// written to a temp file so the sample is fully standalone.
//
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets
// (AzureOpenAI:Endpoint / SystemDeployment / JudgeDeployment). Run from the repo root:
//   dotnet run samples/04-instruction-optimization.cs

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

// Tiny inline split: 3 train (incl. a hard item whose context lacks the answer) + 1 held-out.
const string dataset = """
[
  { "id": "train-photosynthesis", "split": "train",
    "question": "What do plants primarily use to make food during photosynthesis?",
    "groundingContext": "During photosynthesis, plants use sunlight, water, and carbon dioxide to produce glucose and oxygen.",
    "referenceAnswer": "They use sunlight, water, and carbon dioxide to make glucose and release oxygen. [context]" },
  { "id": "train-comet-tail", "split": "train",
    "question": "Why does a comet's tail point away from the Sun?",
    "groundingContext": "A comet's tail is pushed outward by the solar wind and radiation pressure, so it always points away from the Sun regardless of the comet's direction of travel.",
    "referenceAnswer": "Because the solar wind and radiation pressure push it outward, so it always points away from the Sun. [context]" },
  { "id": "train-hard-alloy", "split": "train",
    "question": "What is the exact melting point of the alloy described?",
    "groundingContext": "The alloy is a mix of copper and tin used for casting bells; it is prized for its resonant tone.",
    "referenceAnswer": "The context does not state the alloy's melting point. [context]" },
  { "id": "val-antibiotics", "split": "validation",
    "question": "Why should antibiotics not be used to treat viral infections?",
    "groundingContext": "Antibiotics kill bacteria, but they have no effect on viruses. Using them for viral infections does not help and can promote antibiotic resistance.",
    "referenceAnswer": "Because antibiotics only kill bacteria, not viruses, and misuse can promote resistance. [context]" }
]
""";

string path = Path.Combine(Path.GetTempPath(), $"attune-qa-{Guid.NewGuid():N}.json");
await File.WriteAllTextAsync(path, dataset);
ScenarioSplit split = await ScenarioLoader.LoadSplitAsync(path);
File.Delete(path);
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}");

var harness = new EvaluationHarness(system, judge);
var optimizer = new ReflectiveOptimizer(harness, judge);
OptimizationResult result = await optimizer.OptimizeAsync(split.Train, split.Validation, iterations: 3);

Console.WriteLine("\n== before/after (held-out validation) ==");
Console.WriteLine("| candidate | score | equivalence | f1 | citation_rate |");
Console.WriteLine("|---|---:|---:|---:|---:|");
Console.WriteLine($"| baseline  | {result.ValidationBaseline.Score:0.000} | {result.ValidationBaseline.AverageEquivalence:0.000} | {result.ValidationBaseline.AverageF1:0.000} | {result.ValidationBaseline.CitationRate:0.000} |");
Console.WriteLine($"| optimized | {result.ValidationBest.Score:0.000} | {result.ValidationBest.AverageEquivalence:0.000} | {result.ValidationBest.AverageF1:0.000} | {result.ValidationBest.CitationRate:0.000} |");

Console.WriteLine($"\nwinning instruction:\n{result.Best.Overlay.Instructions}");
