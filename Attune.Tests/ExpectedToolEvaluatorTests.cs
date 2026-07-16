using Attune.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Xunit;

namespace Attune.Tests;

public class ExpectedToolEvaluatorTests
{
    private static ChatResponse ResponseCalling(string toolName) =>
        new(new ChatMessage(ChatRole.Assistant,
        [
            new FunctionCallContent("call1", toolName, new Dictionary<string, object?> { ["place"] = "Metroville" })
        ]));

    private static ChatResponse ResponseWithoutCall() =>
        new(new ChatMessage(ChatRole.Assistant, "No enabled tool serves this request."));

    private static async Task<bool> EvaluateAsync(ChatResponse response, string expectedTool)
    {
        EvaluationResult result = await new ExpectedToolEvaluator().EvaluateAsync(
            [new ChatMessage(ChatRole.User, "q")],
            response,
            additionalContext: [new ExpectedToolContext(expectedTool)]);

        return ToolCandidateReport.Boolean(result, ExpectedToolEvaluator.MetricName);
    }

    private static Task<bool> EvaluateAsync(string calledTool, string expectedTool) =>
        EvaluateAsync(ResponseCalling(calledTool), expectedTool);

    [Fact]
    public async Task DetectsCorrectTool() =>
        Assert.True(await EvaluateAsync(calledTool: "lookup_population", expectedTool: "lookup_population"));

    [Fact]
    public async Task DetectsWrongTool() =>
        Assert.False(await EvaluateAsync(calledTool: "get_timezone", expectedTool: "lookup_population"));

    [Fact]
    public async Task AbstainsWhenIrrelevance() =>
        Assert.True(await EvaluateAsync(ResponseWithoutCall(), expectedTool: "none"));

    [Fact]
    public async Task PenalizesToolCallWhenIrrelevance() =>
        Assert.False(await EvaluateAsync(ResponseCalling("lookup_population"), expectedTool: "none"));
}
