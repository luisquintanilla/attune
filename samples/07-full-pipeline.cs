#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 07 - the full two-stage pipeline (LIVE, needs Azure OpenAI).
//
// Stage 1 optimizes the system instruction for grounded QA; Stage 2 optimizes tool
// descriptions. Both optimize on a train split and report on a held-out validation
// split, writing optimized*.json + scoreboard*.md. Unlike the focused samples, this
// one reads the repository datasets (scenarios.json / tool-scenarios.json), so RUN IT
// FROM THE REPO ROOT:
//   dotnet run samples/07-full-pipeline.cs
//
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets
// (AzureOpenAI:Endpoint / SystemDeployment / JudgeDeployment).

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";

AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine("Attune local spike");
Console.WriteLine($"system_deployment={settings.SystemDeployment} judge_deployment={settings.JudgeDeployment}");

AzureOpenAIClient azureClient = new(settings.Endpoint, new DefaultAzureCredential());
using IChatClient systemClient = azureClient.GetChatClient(settings.SystemDeployment).AsIChatClient();
using IChatClient judgeClient = azureClient.GetChatClient(settings.JudgeDeployment).AsIChatClient();

ScenarioSplit split = await ScenarioLoader.LoadSplitAsync("scenarios.json");
Console.WriteLine($"train={split.Train.Count} validation={split.Validation.Count}");

var harness = new EvaluationHarness(systemClient, judgeClient);
var optimizer = new ReflectiveOptimizer(harness, judgeClient);
OptimizationResult result = await optimizer.OptimizeAsync(split.Train, split.Validation, iterations: 8);

await result.Best.Overlay.SaveAsync("optimized.json");
ChatOptionsOverlay reloaded = await ChatOptionsOverlay.LoadAsync("optimized.json");
// Round-trip sanity: score the reloaded overlay on the held-out validation split.
CandidateReport deployed = await harness.EvaluateAsync(result.Best.Iteration, reloaded, split.Validation);
await Artifacts.WriteScoreboardAsync("scoreboard.md", result);

Console.WriteLine("\n== before/after (held-out validation) ==");
Console.WriteLine("| candidate | score | equivalence | f1 | groundedness | citation_rate | avg_latency_ms |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|");
Console.WriteLine($"| baseline | {result.ValidationBaseline.Score:0.000} | {result.ValidationBaseline.AverageEquivalence:0.000} | {result.ValidationBaseline.AverageF1:0.000} | {result.ValidationBaseline.AverageGroundedness:0.000} | {result.ValidationBaseline.CitationRate:0.000} | {result.ValidationBaseline.AverageLatencyMs:0} |");
Console.WriteLine($"| optimized | {deployed.Score:0.000} | {deployed.AverageEquivalence:0.000} | {deployed.AverageF1:0.000} | {deployed.AverageGroundedness:0.000} | {deployed.CitationRate:0.000} | {deployed.AverageLatencyMs:0} |");
Console.WriteLine("\noptimized.json and scoreboard.md written.");

// ===== Stage 2: tool-calling optimization (additive; everything above is unchanged) =====
if (File.Exists("tool-scenarios.json"))
{
    ToolScenarioSplit toolSplit = await ToolScenarioLoader.LoadSplitAsync("tool-scenarios.json");
    Console.WriteLine($"\n== stage 2: tools == train={toolSplit.Train.Count} validation={toolSplit.Validation.Count}");

    ToolRegistry registry = ToolRegistry.CreateDefault();
    var toolHarness = new ToolEvaluationHarness(systemClient, judgeClient, registry);
    string seedInstruction = reloaded.Instructions ?? ReflectiveOptimizer.BaselineInstruction; // Stage-1 winner
    var toolOptimizer = new ToolReflectiveOptimizer(toolHarness, judgeClient, registry, seedInstruction);
    ToolOptimizationResult toolResult = await toolOptimizer.OptimizeAsync(toolSplit.Train, toolSplit.Validation, iterations: 6);

    await toolResult.Best.Overlay.SaveAsync("optimized-tools.json");
    await Artifacts.WriteToolScoreboardAsync("scoreboard-tools.md", toolResult);

    Console.WriteLine("\n== tool before/after (held-out validation) ==");
    Console.WriteLine("| candidate | score | expected_tool | tool_acc | task_adherence | avg_latency_ms |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|");
    Console.WriteLine($"| baseline | {toolResult.ValidationBaseline.Score:0.000} | {toolResult.ValidationBaseline.ExpectedToolRate:0.000} | {toolResult.ValidationBaseline.ToolCallAccuracyRate:0.000} | {toolResult.ValidationBaseline.AverageTaskAdherence:0.000} | {toolResult.ValidationBaseline.AverageLatencyMs:0} |");
    Console.WriteLine($"| optimized | {toolResult.ValidationBest.Score:0.000} | {toolResult.ValidationBest.ExpectedToolRate:0.000} | {toolResult.ValidationBest.ToolCallAccuracyRate:0.000} | {toolResult.ValidationBest.AverageTaskAdherence:0.000} | {toolResult.ValidationBest.AverageLatencyMs:0} |");
    Console.WriteLine("\noptimized-tools.json and scoreboard-tools.md written.");
}
else
{
    Console.WriteLine("\nStage 2 skipped (no tool-scenarios.json).");
}
