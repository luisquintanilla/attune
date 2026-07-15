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
    public double AverageEquivalence => AverageNumeric(EquivalenceEvaluator.EquivalenceMetricName);
    public double AverageGroundedness => AverageNumeric(GroundednessEvaluator.GroundednessMetricName);
    public double CitationRate => Examples.Count == 0 ? 0 : Examples.Average(e => BoolMetric(e, ConsoleSignalsEvaluator.CitationMetricName) ? 1.0 : 0.0);
    public double AverageLatencyMs => AverageNumeric(ConsoleSignalsEvaluator.LatencyMetricName);
    public double AverageTokens => AverageNumeric(ConsoleSignalsEvaluator.TokensMetricName);

    private double AverageNumeric(string metricName) => Examples.Count == 0 ? 0 : Examples.Average(e => NumericMetric(e, metricName));

    public static double NumericMetric(ExampleRun run, string metricName) =>
        run.Metrics.TryGet(metricName, out NumericMetric? metric) && metric.Value is { } value ? value : 0.0;

    public static bool BoolMetric(ExampleRun run, string metricName) =>
        run.Metrics.TryGet(metricName, out BooleanMetric? metric) && metric.Value == true;
}

public sealed class EvaluationHarness
{
    private readonly CompositeEvaluator _evaluator = new(
        new F1Evaluator(),
        new EquivalenceEvaluator(),
        new ConsoleSignalsEvaluator(),
        new GroundednessEvaluator());

    private readonly SystemClientPool _systemClients;
    private readonly ChatConfiguration _judgeConfiguration;

    public EvaluationHarness(SystemClientPool systemClients, IChatClient judgeClient)
    {
        _systemClients = systemClients;
        _judgeConfiguration = new ChatConfiguration(judgeClient);
    }

    // Convenience for the single-deployment path: no model search, always the one client.
    public EvaluationHarness(IChatClient systemClient, IChatClient judgeClient)
        : this(SystemClientPool.Single(systemClient), judgeClient)
    {
    }

    public async Task<CandidateReport> EvaluateAsync(
        int iteration,
        ChatOptionsOverlay overlay,
        IReadOnlyList<ScenarioExample> examples,
        CancellationToken cancellationToken = default)
    {
        IChatClient systemClient = _systemClients.Get(overlay.Model);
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
                    new EquivalenceEvaluatorContext(example.ReferenceAnswer),
                    new GroundednessEvaluatorContext(example.GroundingContext),
                    new RuntimeEvaluationContext(
                        stopwatch.ElapsedMilliseconds,
                        response.Usage?.InputTokenCount,
                        response.Usage?.OutputTokenCount,
                        response.Usage?.TotalTokenCount)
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

    // Quality is driven by Equivalence (answer vs reference, discriminating) + F1 + required citation + latency.
    // Groundedness is demoted to a hallucination GUARDRAIL: it is ~5.0 on easy grounded items (no penalty) and
    // only subtracts when an answer drifts off the supplied context (e.g. the "context lacks the answer" items).
    public static double Score(EvaluationResult result)
    {
        double f1 = result.TryGet(F1Evaluator.F1MetricName, out NumericMetric? f1Metric) && f1Metric.Value is { } f1Value ? Clamp(f1Value, 0, 1) : 0;
        double equivalence = Likert01(result, EquivalenceEvaluator.EquivalenceMetricName);
        double citation = result.TryGet(ConsoleSignalsEvaluator.CitationMetricName, out BooleanMetric? citationMetric) && citationMetric.Value == true ? 1 : 0;
        double latencyRaw = result.TryGet(ConsoleSignalsEvaluator.LatencyMetricName, out NumericMetric? latencyMetric) && latencyMetric.Value is { } latencyValue ? latencyValue : 30_000;
        double latency = Clamp(1.0 - (latencyRaw / 30_000.0), 0, 1);
        double groundedness = Likert01(result, GroundednessEvaluator.GroundednessMetricName);

        double baseScore = (0.45 * equivalence) + (0.25 * f1) + (0.20 * citation) + (0.10 * latency);
        double groundednessPenalty = 0.25 * Math.Max(0, 0.75 - groundedness); // bites only below ~4/5 groundedness
        return Clamp(baseScore - groundednessPenalty, 0, 1);
    }

    // Normalizes a 1..5 Likert judge metric to 0..1; missing/zero maps to 0.
    private static double Likert01(EvaluationResult result, string metricName)
    {
        double raw = result.TryGet(metricName, out NumericMetric? metric) && metric.Value is { } value ? value : 0;
        return raw <= 0 ? 0 : Clamp((raw - 1.0) / 4.0, 0, 1);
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
