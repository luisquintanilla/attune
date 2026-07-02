#:property UserSecretsId=Attune.Local.Spike
#:project ./Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";

AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine("Attune local spike");
Console.WriteLine($"system_deployment={settings.SystemDeployment} judge_deployment={settings.JudgeDeployment}");

AzureOpenAIClient azureClient = new(settings.Endpoint, new DefaultAzureCredential());
using IChatClient systemClient = new ObservedChatClient(
    azureClient.GetChatClient(settings.SystemDeployment).AsIChatClient(),
    settings.SystemDeployment);
using IChatClient judgeClient = new ObservedChatClient(
    azureClient.GetChatClient(settings.JudgeDeployment).AsIChatClient(),
    settings.JudgeDeployment);

IReadOnlyList<ScenarioExample> examples = await ScenarioLoader.LoadAsync("scenarios.json");
Console.WriteLine($"examples={examples.Count}");

var harness = new EvaluationHarness(systemClient, judgeClient);
var optimizer = new ReflectiveOptimizer(harness, judgeClient);
OptimizationResult result = await optimizer.OptimizeAsync(examples, iterations: 8);

await result.Best.Overlay.SaveAsync("optimized.json");
ChatOptionsOverlay reloaded = await ChatOptionsOverlay.LoadAsync("optimized.json");
CandidateReport deployed = await harness.EvaluateAsync(result.Best.Iteration, reloaded, examples);
await Artifacts.WriteScoreboardAsync("scoreboard.md", result);

Console.WriteLine("\n== before/after ==");
Console.WriteLine("| candidate | score | f1 | groundedness | citation_rate | avg_latency_ms |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|");
Console.WriteLine($"| baseline | {result.Baseline.Score:0.000} | {result.Baseline.AverageF1:0.000} | {result.Baseline.AverageGroundedness:0.000} | {result.Baseline.CitationRate:0.000} | {result.Baseline.AverageLatencyMs:0} |");
Console.WriteLine($"| optimized | {deployed.Score:0.000} | {deployed.AverageF1:0.000} | {deployed.AverageGroundedness:0.000} | {deployed.CitationRate:0.000} | {deployed.AverageLatencyMs:0} |");
Console.WriteLine("\noptimized.json and scoreboard.md written.");

// ===== Stage 2: tool-calling optimization (additive; everything above is unchanged) =====
if (File.Exists("tool-scenarios.json"))
{
    IReadOnlyList<ToolScenarioExample> toolExamples = await ToolScenarioLoader.LoadAsync("tool-scenarios.json");
    Console.WriteLine($"\n== stage 2: tools == tool_examples={toolExamples.Count}");

    ToolRegistry registry = ToolRegistry.CreateDefault();
    var toolHarness = new ToolEvaluationHarness(systemClient, judgeClient, registry);
    string seedInstruction = reloaded.Instructions ?? ReflectiveOptimizer.BaselineInstruction; // Stage-1 winner
    var toolOptimizer = new ToolReflectiveOptimizer(toolHarness, judgeClient, registry, seedInstruction);
    ToolOptimizationResult toolResult = await toolOptimizer.OptimizeAsync(toolExamples, iterations: 6);

    await toolResult.Best.Overlay.SaveAsync("optimized-tools.json");
    await Artifacts.WriteToolScoreboardAsync("scoreboard-tools.md", toolResult);

    Console.WriteLine("\n== tool before/after ==");
    Console.WriteLine("| candidate | score | expected_tool | tool_acc | task_adherence | avg_latency_ms |");
    Console.WriteLine("|---|---:|---:|---:|---:|---:|");
    Console.WriteLine($"| baseline | {toolResult.Baseline.Score:0.000} | {toolResult.Baseline.ExpectedToolRate:0.000} | {toolResult.Baseline.ToolCallAccuracyRate:0.000} | {toolResult.Baseline.AverageTaskAdherence:0.000} | {toolResult.Baseline.AverageLatencyMs:0} |");
    Console.WriteLine($"| optimized | {toolResult.Best.Score:0.000} | {toolResult.Best.ExpectedToolRate:0.000} | {toolResult.Best.ToolCallAccuracyRate:0.000} | {toolResult.Best.AverageTaskAdherence:0.000} | {toolResult.Best.AverageLatencyMs:0} |");
    Console.WriteLine("\noptimized-tools.json and scoreboard-tools.md written.");
}
else
{
    Console.WriteLine("\nStage 2 skipped (no tool-scenarios.json).");
}
