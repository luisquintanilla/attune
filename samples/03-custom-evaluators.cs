#:project ../Attune.Core/Attune.Core.csproj

using Attune.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

// Attune sample 03 - authoring & running custom IEvaluators (OFFLINE, no Azure).
//
// Attune ships two deterministic evaluators that need no judge model:
//   * ConsoleSignalsEvaluator - was the [context] citation present, and how long did
//     the call take (supplied via a RuntimeEvaluationContext)?
//   * ExpectedToolEvaluator   - did the model call the tool we expected?
// Feeding them canned ChatResponses shows exactly what a custom IEvaluator consumes
// (messages + response + context) and produces (metrics + interpretations).

var messages = new[] { new ChatMessage(ChatRole.User, "How many people live in Metroville?") };

// --- ConsoleSignalsEvaluator: a cited answer with a recorded latency ---
var cited = new ChatResponse(new ChatMessage(ChatRole.Assistant, "Metroville has 812,000 residents. [context]"));
var signals = new ConsoleSignalsEvaluator();
EvaluationResult signalResult = await signals.EvaluateAsync(
    messages, cited, chatConfiguration: null,
    additionalContext: [new RuntimeEvaluationContext(1234)]);
PrintMetrics("ConsoleSignalsEvaluator (cited, 1234ms)", signalResult);

// --- ExpectedToolEvaluator: the model called the correct tool ---
var right = new ChatResponse(new ChatMessage(ChatRole.Assistant,
    [new FunctionCallContent("call-1", "lookup_population",
        new Dictionary<string, object?> { ["place"] = "Metroville" })]));
var expectedTool = new ExpectedToolEvaluator();
EvaluationResult okResult = await expectedTool.EvaluateAsync(
    messages, right, chatConfiguration: null,
    additionalContext: [new ExpectedToolContext("lookup_population")]);
PrintMetrics("ExpectedToolEvaluator (correct tool)", okResult);

// --- ExpectedToolEvaluator: the model called the wrong (distractor) tool ---
var wrong = new ChatResponse(new ChatMessage(ChatRole.Assistant,
    [new FunctionCallContent("call-2", "get_city_info", arguments: null)]));
EvaluationResult wrongResult = await expectedTool.EvaluateAsync(
    messages, wrong, chatConfiguration: null,
    additionalContext: [new ExpectedToolContext("lookup_population")]);
PrintMetrics("ExpectedToolEvaluator (wrong tool)", wrongResult);

static void PrintMetrics(string label, EvaluationResult result)
{
    Console.WriteLine($"\n== {label} ==");
    foreach (EvaluationMetric metric in result.Metrics.Values)
    {
        string value = metric switch
        {
            NumericMetric numeric => numeric.Value?.ToString() ?? "n/a",
            BooleanMetric boolean => boolean.Value?.ToString() ?? "n/a",
            _ => "n/a",
        };

        string rating = metric.Interpretation?.Rating.ToString() ?? "n/a";
        Console.WriteLine($"{metric.Name,-16} value={value,-6} rating={rating,-8} reason={metric.Reason ?? metric.Interpretation?.Reason}");
    }
}
