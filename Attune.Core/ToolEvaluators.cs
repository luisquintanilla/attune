using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Attune.Core;

public sealed class ExpectedToolContext(string expectedTool)
    : EvaluationContext("ExpectedTool", expectedTool)
{
    public string ExpectedTool { get; } = expectedTool;
}

public sealed class ExpectedToolEvaluator : IEvaluator
{
    public const string MetricName = "ExpectedToolCalled";

    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [MetricName];

    public ValueTask<EvaluationResult> EvaluateAsync(
        IEnumerable<ChatMessage> messages,
        ChatResponse modelResponse,
        ChatConfiguration? chatConfiguration = null,
        IEnumerable<EvaluationContext>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        string? expected = additionalContext?.OfType<ExpectedToolContext>().FirstOrDefault()?.ExpectedTool;
        HashSet<string> called = modelResponse.Messages
            .SelectMany(m => m.Contents)
            .OfType<FunctionCallContent>()
            .Select(f => f.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        bool ok = expected is not null && called.Contains(expected);

        var metric = new BooleanMetric(
            MetricName,
            ok,
            ok
                ? $"Called expected tool '{expected}'."
                : $"Expected '{expected}', called [{string.Join(",", called)}].")
        {
            Interpretation = new EvaluationMetricInterpretation(
                ok ? EvaluationRating.Good : EvaluationRating.Poor,
                failed: !ok,
                reason: ok ? "Correct tool." : "Wrong or no tool.")
        };

        return ValueTask.FromResult(new EvaluationResult(metric));
    }
}
