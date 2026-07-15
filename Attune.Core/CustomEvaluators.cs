using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Attune.Core;

public sealed class RuntimeEvaluationContext(
    long latencyMilliseconds,
    long? inputTokens = null,
    long? outputTokens = null,
    long? totalTokens = null)
    : EvaluationContext("Runtime", $"latency_ms={latencyMilliseconds} tokens={totalTokens?.ToString() ?? "n/a"}")
{
    public long LatencyMilliseconds { get; } = latencyMilliseconds;

    public long? InputTokens { get; } = inputTokens;

    public long? OutputTokens { get; } = outputTokens;

    public long? TotalTokens { get; } = totalTokens
        ?? (inputTokens is { } i && outputTokens is { } o ? i + o : null);
}

public sealed class ConsoleSignalsEvaluator : IEvaluator
{
    public const string CitationMetricName = "CitationPresent";
    public const string LatencyMetricName = "LatencyMs";
    public const string TokensMetricName = "TokensTotal";

    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [CitationMetricName, LatencyMetricName, TokensMetricName];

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
        long? tokens = runtime?.TotalTokens;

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

        // Token usage is Attune's cost proxy (no dollars); a user maps tokens -> $ with their own table.
        var tokensMetric = new NumericMetric(
            TokensMetricName,
            tokens,
            tokens is null ? "Token usage was not recorded." : $"Response used {tokens} total tokens.")
        {
            Interpretation = new EvaluationMetricInterpretation(
                tokens is null ? EvaluationRating.Unknown : EvaluationRating.Good,
                failed: false,
                reason: tokens is null ? "No usage on the response." : "Fewer tokens is cheaper; reported as the cost signal.")
        };

        return ValueTask.FromResult(new EvaluationResult(citationMetric, latencyMetric, tokensMetric));
    }
}
