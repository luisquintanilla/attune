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

        // "none" is the BFCL-style irrelevance sentinel: the correct behavior is to call NO tool
        // (the enabled tools do not serve the request). Success = the model abstained. This is what
        // forces tool DESCRIPTIONS to carry the signal — a model can only abstain if the descriptions
        // scope each tool tightly enough to recognize that none applies.
        bool expectsNoTool = string.Equals(expected, "none", StringComparison.OrdinalIgnoreCase);
        bool ok = expected is not null && (expectsNoTool ? called.Count == 0 : called.Contains(expected));

        string reason = expectsNoTool
            ? (ok ? "Correctly called no tool (irrelevance)." : $"No tool applied, but called [{string.Join(",", called)}].")
            : (ok ? $"Called expected tool '{expected}'." : $"Expected '{expected}', called [{string.Join(",", called)}].");

        var metric = new BooleanMetric(
            MetricName,
            ok,
            reason)
        {
            Interpretation = new EvaluationMetricInterpretation(
                ok ? EvaluationRating.Good : EvaluationRating.Poor,
                failed: !ok,
                reason: expectsNoTool
                    ? (ok ? "Correctly abstained." : "Called a tool when none applied.")
                    : (ok ? "Correct tool." : "Wrong or no tool."))
        };

        return ValueTask.FromResult(new EvaluationResult(metric));
    }
}
