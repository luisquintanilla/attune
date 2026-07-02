using System.Diagnostics;
using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Attune.Core;

public sealed record ExampleRun(
    ScenarioExample Example,
    string Answer,
    long LatencyMilliseconds,
    EvaluationResult Metrics,
    double Score);

public sealed record CandidateReport(
    int Iteration,
    ChatOptionsOverlay Overlay,
    IReadOnlyList<ExampleRun> Examples,
    double Score)
{
    public double AverageF1 => AverageNumeric(F1Evaluator.F1MetricName);
    public double AverageGroundedness => AverageNumeric(GroundednessEvaluator.GroundednessMetricName);
    public double CitationRate => Examples.Count == 0 ? 0 : Examples.Average(e => BoolMetric(e, ConsoleSignalsEvaluator.CitationMetricName) ? 1.0 : 0.0);
    public double AverageLatencyMs => AverageNumeric(ConsoleSignalsEvaluator.LatencyMetricName);

    private double AverageNumeric(string metricName) => Examples.Count == 0 ? 0 : Examples.Average(e => NumericMetric(e, metricName));

    public static double NumericMetric(ExampleRun run, string metricName) =>
        run.Metrics.TryGet(metricName, out NumericMetric? metric) && metric.Value is { } value ? value : 0.0;

    public static bool BoolMetric(ExampleRun run, string metricName) =>
        run.Metrics.TryGet(metricName, out BooleanMetric? metric) && metric.Value == true;
}

public sealed class EvaluationHarness(IChatClient systemClient, IChatClient judgeClient)
{
    private readonly CompositeEvaluator _evaluator = new(
        new F1Evaluator(),
        new ConsoleSignalsEvaluator(),
        new GroundednessEvaluator());

    private readonly ChatConfiguration _judgeConfiguration = new(judgeClient);

    public async Task<CandidateReport> EvaluateAsync(
        int iteration,
        ChatOptionsOverlay overlay,
        IReadOnlyList<ScenarioExample> examples,
        CancellationToken cancellationToken = default)
    {
        List<ExampleRun> runs = [];

        foreach (ScenarioExample example in examples)
        {
            List<ChatMessage> messages = BuildMessages(example);
            Stopwatch stopwatch = Stopwatch.StartNew();
            ChatResponse response = await systemClient.GetResponseAsync(messages, overlay.ToChatOptions(), cancellationToken);
            stopwatch.Stop();

            EvaluationResult metrics = await _evaluator.EvaluateAsync(
                messages,
                response,
                _judgeConfiguration,
                [
                    new F1EvaluatorContext(example.ReferenceAnswer),
                    new GroundednessEvaluatorContext(example.GroundingContext),
                    new RuntimeEvaluationContext(stopwatch.ElapsedMilliseconds)
                ],
                cancellationToken);

            double score = Score(metrics);
            runs.Add(new ExampleRun(example, response.Text.Trim(), stopwatch.ElapsedMilliseconds, metrics, score));
        }

        double aggregate = runs.Count == 0 ? 0 : runs.Average(r => r.Score);
        return new CandidateReport(iteration, overlay, runs, aggregate);
    }

    public static List<ChatMessage> BuildMessages(ScenarioExample example) =>
        [new ChatMessage(ChatRole.User, $$"""
        Context:
        {{example.GroundingContext}}

        Question:
        {{example.Question}}
        """)];

    public static double Score(EvaluationResult result)
    {
        double f1 = result.TryGet(F1Evaluator.F1MetricName, out NumericMetric? f1Metric) && f1Metric.Value is { } f1Value ? Clamp(f1Value, 0, 1) : 0;
        double groundednessRaw = result.TryGet(GroundednessEvaluator.GroundednessMetricName, out NumericMetric? groundedMetric) && groundedMetric.Value is { } groundedValue ? groundedValue : 0;
        double groundedness = Clamp((groundednessRaw - 1.0) / 4.0, 0, 1);
        double citation = result.TryGet(ConsoleSignalsEvaluator.CitationMetricName, out BooleanMetric? citationMetric) && citationMetric.Value == true ? 1 : 0;
        double latencyRaw = result.TryGet(ConsoleSignalsEvaluator.LatencyMetricName, out NumericMetric? latencyMetric) && latencyMetric.Value is { } latencyValue ? latencyValue : 30_000;
        double latency = Clamp(1.0 - (latencyRaw / 30_000.0), 0, 1);

        return (0.35 * f1) + (0.35 * groundedness) + (0.20 * citation) + (0.10 * latency);
    }

    public static string MetricReasons(EvaluationResult result)
    {
        IEnumerable<string> lines = result.Metrics.Values.Select(metric =>
        {
            string value = metric switch
            {
                NumericMetric numeric => numeric.Value?.ToString("0.###", CultureInfo.InvariantCulture) ?? "n/a",
                BooleanMetric boolean => boolean.Value?.ToString() ?? "n/a",
                _ => "n/a"
            };

            string reason = metric.Reason ?? metric.Interpretation?.Reason ?? string.Join("; ", metric.Diagnostics?.Select(d => d.Message) ?? []);
            return $"{metric.Name}={value}: {reason}";
        });

        return string.Join(" | ", lines);
    }

    private static double Clamp(double value, double min, double max) => Math.Min(max, Math.Max(min, value));
}
