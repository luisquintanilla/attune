using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Attune.Core;

public sealed class RuntimeEvaluationContext(long latencyMilliseconds) : EvaluationContext("Runtime", $"latency_ms={latencyMilliseconds}")
{
    public long LatencyMilliseconds { get; } = latencyMilliseconds;
}

public sealed class ConsoleSignalsEvaluator : IEvaluator
{
    public const string CitationMetricName = "CitationPresent";
    public const string LatencyMetricName = "LatencyMs";

    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [CitationMetricName, LatencyMetricName];

    public ValueTask<EvaluationResult> EvaluateAsync(
        IEnumerable<ChatMessage> messages,
        ChatResponse modelResponse,
        ChatConfiguration? chatConfiguration = null,
        IEnumerable<EvaluationContext>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        bool cited = modelResponse.Text.Contains("[context]", StringComparison.OrdinalIgnoreCase);
        RuntimeEvaluationContext? runtime = additionalContext?.OfType<RuntimeEvaluationContext>().FirstOrDefault();
        double? latency = runtime?.LatencyMilliseconds;

        var citationMetric = new BooleanMetric(
            CitationMetricName,
            cited,
            cited ? "The answer includes the required [context] citation." : "The answer does not include the required [context] citation.")
        {
            Interpretation = new EvaluationMetricInterpretation(
                cited ? EvaluationRating.Good : EvaluationRating.Poor,
                failed: !cited,
                reason: cited ? "Citation found." : "Citation missing.")
        };

        var latencyMetric = new NumericMetric(
            LatencyMetricName,
            latency,
            latency is null ? "Latency was not recorded." : $"Response latency was {latency:0} ms.")
        {
            Interpretation = new EvaluationMetricInterpretation(
                latency is null ? EvaluationRating.Unknown : latency <= 10_000 ? EvaluationRating.Good : EvaluationRating.Average,
                failed: latency is > 30_000,
                reason: latency is null ? "No runtime context." : "Lower latency is better; 30 seconds is treated as a soft failure.")
        };

        return ValueTask.FromResult(new EvaluationResult(citationMetric, latencyMetric));
    }
}
