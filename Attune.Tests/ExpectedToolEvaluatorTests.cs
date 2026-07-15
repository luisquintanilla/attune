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

    private static async Task<bool> EvaluateAsync(string calledTool, string expectedTool)
    {
        EvaluationResult result = await new ExpectedToolEvaluator().EvaluateAsync(
            [new ChatMessage(ChatRole.User, "q")],
            ResponseCalling(calledTool),
            additionalContext: [new ExpectedToolContext(expectedTool)]);

        return ToolCandidateReport.Boolean(result, ExpectedToolEvaluator.MetricName);
    }

    [Fact]
    public async Task DetectsCorrectTool() =>
        Assert.True(await EvaluateAsync(calledTool: "lookup_population", expectedTool: "lookup_population"));

    [Fact]
    public async Task DetectsWrongTool() =>
        Assert.False(await EvaluateAsync(calledTool: "get_timezone", expectedTool: "lookup_population"));
}
