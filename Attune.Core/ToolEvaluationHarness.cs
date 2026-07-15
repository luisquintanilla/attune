using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Attune.Core;

public sealed record ToolExampleRun(
    ToolScenarioExample Example,
    string CalledTool,
    long LatencyMilliseconds,
    EvaluationResult Metrics,
    double Score);

public sealed record ToolCandidateReport(
    int Iteration,
    ChatOptionsOverlay Overlay,
    IReadOnlyList<ToolExampleRun> Examples,
    double Score)
{
    public double ExpectedToolRate => Rate(ExpectedToolEvaluator.MetricName);
    public double ToolCallAccuracyRate => Rate(ToolCallAccuracyEvaluator.ToolCallAccuracyMetricName);
    public double AverageTaskAdherence => Examples.Count == 0 ? 0 : Examples.Average(e => Numeric(e.Metrics, TaskAdherenceEvaluator.TaskAdherenceMetricName));
    public double AverageLatencyMs => Examples.Count == 0 ? 0 : Examples.Average(e => (double)e.LatencyMilliseconds);

    private double Rate(string metricName) => Examples.Count == 0 ? 0 : Examples.Average(e => Boolean(e.Metrics, metricName) ? 1.0 : 0.0);

    public static bool Boolean(EvaluationResult result, string metricName) =>
        result.TryGet(metricName, out BooleanMetric? metric) && metric.Value == true;

    public static double Numeric(EvaluationResult result, string metricName) =>
        result.TryGet(metricName, out NumericMetric? metric) && metric.Value is { } value ? value : 0.0;
}

#pragma warning disable AIEVAL001 // ToolCallAccuracyEvaluator / TaskAdherenceEvaluator are Experimental.
public sealed class ToolEvaluationHarness
{
    private readonly CompositeEvaluator _evaluator = new(
        new ExpectedToolEvaluator(),
        new ToolCallAccuracyEvaluator(),
        new TaskAdherenceEvaluator());

    private readonly SystemClientPool _systemClients;
    private readonly ChatConfiguration _judgeConfiguration;
    private readonly ToolRegistry _registry;

    public ToolEvaluationHarness(SystemClientPool systemClients, IChatClient judgeClient, ToolRegistry registry)
    {
        _systemClients = systemClients;
        _judgeConfiguration = new ChatConfiguration(judgeClient);
        _registry = registry;
    }

    // Convenience for the single-deployment path: no model search, always the one client.
    public ToolEvaluationHarness(IChatClient systemClient, IChatClient judgeClient, ToolRegistry registry)
        : this(SystemClientPool.Single(systemClient), judgeClient, registry)
    {
    }

    public async Task<ToolCandidateReport> EvaluateAsync(
        int iteration,
        ChatOptionsOverlay overlay,
        IReadOnlyList<ToolScenarioExample> examples,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AITool> tools = _registry.BuildTools(overlay);
        ChatToolMode mode = ToolRegistry.ResolveToolMode(overlay.ToolChoice);
        IChatClient systemClient = _systemClients.Get(overlay.Model);

        List<ToolExampleRun> runs = [];

        foreach (ToolScenarioExample example in examples)
        {
            List<ChatMessage> messages = [new ChatMessage(ChatRole.User, example.Question)];
            ChatOptions options = overlay.ToChatOptions(tools, mode);

            Stopwatch stopwatch = Stopwatch.StartNew();
            ChatResponse response = await systemClient.GetResponseAsync(messages, options, cancellationToken);
            stopwatch.Stop();

            EvaluationResult metrics = await _evaluator.EvaluateAsync(
                messages,
                response,
                _judgeConfiguration,
                [
                    new ExpectedToolContext(example.ExpectedTool),
                    new ToolCallAccuracyEvaluatorContext(tools),
                    new TaskAdherenceEvaluatorContext(tools),
                    new RuntimeEvaluationContext(
                        stopwatch.ElapsedMilliseconds,
                        response.Usage?.InputTokenCount,
                        response.Usage?.OutputTokenCount,
                        response.Usage?.TotalTokenCount)
                ],
                cancellationToken);

            string called = response.Messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .FirstOrDefault()?.Name ?? "(none)";

            double score = ToolScore(metrics);
            runs.Add(new ToolExampleRun(example, called, stopwatch.ElapsedMilliseconds, metrics, score));
        }

        double aggregate = runs.Count == 0 ? 0 : runs.Average(r => r.Score);
        return new ToolCandidateReport(iteration, overlay, runs, aggregate);
    }

    // 0.40 expected-tool (deterministic) + 0.40 tool-call-accuracy (judge bool) + 0.20 task-adherence (1..5 -> 0..1).
    public static double ToolScore(EvaluationResult result)
    {
        double expected = ToolCandidateReport.Boolean(result, ExpectedToolEvaluator.MetricName) ? 1 : 0;
        double accuracy = ToolCandidateReport.Boolean(result, ToolCallAccuracyEvaluator.ToolCallAccuracyMetricName) ? 1 : 0;
        double adherenceRaw = ToolCandidateReport.Numeric(result, TaskAdherenceEvaluator.TaskAdherenceMetricName);
        double adherence = adherenceRaw <= 0 ? 0 : Math.Clamp((adherenceRaw - 1.0) / 4.0, 0, 1);

        return (0.40 * expected) + (0.40 * accuracy) + (0.20 * adherence);
    }

    public static void PrintCandidate(string label, ToolCandidateReport report)
    {
        Console.WriteLine($"\n== {label} | score={report.Score:0.000} expected_tool={report.ExpectedToolRate:P0} tool_acc={report.ToolCallAccuracyRate:P0} adherence={report.AverageTaskAdherence:0.0} latency_ms={report.AverageLatencyMs:0} ==");
        foreach (ToolExampleRun run in report.Examples)
        {
            Console.WriteLine($"{run.Example.Id,-22} expected={run.Example.ExpectedTool,-18} called={run.CalledTool,-18} score={run.Score:0.000}");
        }
    }
}
