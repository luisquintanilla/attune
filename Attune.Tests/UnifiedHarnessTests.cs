using Attune.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Tests;

// An IChatClient that always returns a fixed response - lets the unified harness/optimizer run fully
// offline (system-under-test is canned; the judge is never reached for tool-only tasks).
internal sealed class CannedResponseClient(ChatResponse response) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(response);

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

public class UnifiedHarnessTests
{
    private static ChatResponse ToolResponse(string tool, long input, long output) =>
        new(new ChatMessage(ChatRole.Assistant,
            [new FunctionCallContent("c1", tool, new Dictionary<string, object?> { ["place"] = "Metroville" })]))
        {
            Usage = new UsageDetails { InputTokenCount = input, OutputTokenCount = output, TotalTokenCount = input + output },
        };

    [Fact]
    public async Task LoaderParsesUnifiedJsonAndPartitionsBySplit()
    {
        const string json = """
        [
          { "id": "a", "split": "train", "question": "How tall is X?", "groundingContext": "X is 100 meters.", "referenceAnswer": "X is 100 meters. [context]", "expectedSkill": "elevation-summary" },
          { "id": "t", "split": "train", "question": "How many people live in Metroville?", "expectedTool": "lookup_population" },
          { "id": "v", "split": "validation", "question": "How long is the Blue River?", "groundingContext": "The Blue River runs 5 km.", "referenceAnswer": "The Blue River is 5 km long. [context]" }
        ]
        """;

        string path = Path.Combine(Path.GetTempPath(), $"unified-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        try
        {
            UnifiedScenarioSplit split = await UnifiedScenarioLoader.LoadSplitAsync(path);

            Assert.Equal(2, split.Train.Count);
            Assert.Single(split.Validation);

            UnifiedScenario answer = split.Train[0];
            Assert.Equal("a", answer.Id);
            Assert.True(answer.ExpectsAnswer);
            Assert.True(answer.HasContext);
            Assert.Equal("elevation-summary", answer.ExpectedSkill);

            Assert.Equal("lookup_population", split.Train[1].ExpectedTool);
            Assert.True(split.Validation[0].IsValidation);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ToolOnlyTaskIsScoredWithoutCallingTheJudge()
    {
        // If the harness ever routes a tool-only task through a quality judge, StubChatClient throws.
        var system = new CannedResponseClient(ToolResponse("lookup_population", input: 300, output: 60));
        var judge = new StubChatClient("judge");
        var harness = new UnifiedEvaluationHarness(
            system, judge, new SkillComposer(new DescriptionOverlapActivator()), ToolRegistry.CreateDefault());

        var overlay = new ChatOptionsOverlay(
            Instructions: "answer",
            EnabledTools: ["lookup_population", "get_timezone", "convert_distance"],
            ToolChoice: "auto",
            Skills: [new Skill("elevation-summary", "elevation height mountain peak summit", "body")]);
        var task = new UnifiedScenario("t", "How many people live in Metroville?", ExpectedTool: "lookup_population", Split: "train");

        UnifiedCandidateReport report = await harness.EvaluateAsync(1, overlay, [task]);

        UnifiedExampleRun run = Assert.Single(report.Examples);
        Assert.Equal("lookup_population", run.CalledTool);
        Assert.Equal(1.0, run.Objectives[UnifiedObjectives.Tool], 3);
        Assert.Contains(UnifiedObjectives.Tokens, run.Objectives.Keys);
        Assert.DoesNotContain(UnifiedObjectives.Answer, run.Objectives.Keys); // no reference => no judge
        Assert.DoesNotContain(UnifiedObjectives.Skill, run.Objectives.Keys);  // task has no expectedSkill
        Assert.Equal(1.0, report.ToolScore, 3);
        Assert.Equal(360, report.AverageTokens, 3);
    }

    [Fact]
    public async Task ModelSweepPicksTheCheaperDeploymentAndSetsOverlayModel()
    {
        // Same tool correctness on both deployments; "cheap" reports fewer tokens, so it wins.
        Dictionary<string, ChatResponse> byDeployment = new(StringComparer.OrdinalIgnoreCase)
        {
            ["cheap"] = ToolResponse("lookup_population", input: 150, output: 50),
            ["pricey"] = ToolResponse("lookup_population", input: 600, output: 200),
        };

        using var pool = new SystemClientPool(name => new CannedResponseClient(byDeployment[name]), "cheap");
        var judge = new StubChatClient("judge");
        var harness = new UnifiedEvaluationHarness(
            pool, judge, new SkillComposer(new DescriptionOverlapActivator()), ToolRegistry.CreateDefault());
        var optimizer = new AttuneGepaOptimizer(harness, judge, ToolRegistry.CreateDefault());

        var overlay = new ChatOptionsOverlay(
            Instructions: "answer",
            EnabledTools: ["lookup_population"],
            ToolChoice: "auto");
        var task = new UnifiedScenario("t", "How many people live in Metroville?", ExpectedTool: "lookup_population", Split: "train");

        ModelSweepResult sweep = await optimizer.SweepModelsAsync(overlay, ["cheap", "pricey"], [task], lambda: 0.3);

        Assert.Equal("cheap", sweep.Winner.Deployment);
        Assert.Equal("cheap", sweep.BestOverlay.Model);
    }
}
