#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 05 - Stage 2 tool-description optimization (LIVE, needs Azure OpenAI).
//
// The default registry deliberately includes distractor tools that all start with the
// same vague "Returns a value." description. The optimizer rewrites the descriptions so
// the model selects the right tool and extracts good parameters, then reports on a
// held-out split. See the note at the end about what honestly moves here.
//
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets. Run from
// the repo root: dotnet run samples/05-tool-optimization.cs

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

const string dataset = """
[
  { "id": "pop-metroville", "split": "train", "question": "How many people live in Metroville?", "expectedTool": "lookup_population" },
  { "id": "tz-lakeside", "split": "train", "question": "What timezone is Lakeside in?", "expectedTool": "get_timezone" },
  { "id": "dist-3km", "split": "train", "question": "How many miles is 3 kilometers?", "expectedTool": "convert_distance" },
  { "id": "pop-port-aurora", "split": "validation", "question": "What is the population of Port Aurora?", "expectedTool": "lookup_population" },
  { "id": "tz-metroville", "split": "validation", "question": "Which timezone does Metroville use?", "expectedTool": "get_timezone" }
]
""";

string path = Path.Combine(Path.GetTempPath(), $"attune-tools-{Guid.NewGuid():N}.json");
await File.WriteAllTextAsync(path, dataset);
ToolScenarioSplit split = await ToolScenarioLoader.LoadSplitAsync(path);
File.Delete(path);
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}");

ToolRegistry registry = ToolRegistry.CreateDefault();
var harness = new ToolEvaluationHarness(system, judge, registry);
var optimizer = new ToolReflectiveOptimizer(harness, judge, registry, ReflectiveOptimizer.BaselineInstruction);
ToolOptimizationResult result = await optimizer.OptimizeAsync(split.Train, split.Validation, iterations: 3);

Console.WriteLine("\n== tool before/after (held-out validation) ==");
Console.WriteLine("| candidate | score | expected_tool | tool_acc | task_adherence |");
Console.WriteLine("|---|---:|---:|---:|---:|");
Console.WriteLine($"| baseline  | {result.ValidationBaseline.Score:0.000} | {result.ValidationBaseline.ExpectedToolRate:0.000} | {result.ValidationBaseline.ToolCallAccuracyRate:0.000} | {result.ValidationBaseline.AverageTaskAdherence:0.000} |");
Console.WriteLine($"| optimized | {result.ValidationBest.Score:0.000} | {result.ValidationBest.ExpectedToolRate:0.000} | {result.ValidationBest.ToolCallAccuracyRate:0.000} | {result.ValidationBest.AverageTaskAdherence:0.000} |");

Console.WriteLine("\nNote: because the tool NAMES already carry the selection signal, the baseline");
Console.WriteLine("expected-tool rate is typically already high; the honest gain from optimizing");
Console.WriteLine("descriptions is in task-adherence (parameter quality), not raw tool selection.");
