using Attune.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Xunit;

namespace Attune.Tests;

// Minimal IChatClient that just records the deployment name it was built for.
internal sealed class StubChatClient(string name) : IChatClient
{
    public string Name { get; } = name;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

public class ModelSelectionTests
{
    [Fact]
    public void PoolResolvesClientPerDeployment()
    {
        var pool = new SystemClientPool(name => new StubChatClient(name), "default");

        Assert.Equal("gpt-a", ((StubChatClient)pool.Get("gpt-a")).Name);
        Assert.Equal("gpt-b", ((StubChatClient)pool.Get("gpt-b")).Name);
    }

    [Fact]
    public void PoolFallsBackToDefaultForNullOrEmpty()
    {
        var pool = new SystemClientPool(name => new StubChatClient(name), "default");

        Assert.Equal("default", ((StubChatClient)pool.Get(null)).Name);
        Assert.Equal("default", ((StubChatClient)pool.Get("  ")).Name);
    }

    [Fact]
    public void PoolCachesOneClientPerName()
    {
        int builds = 0;
        var pool = new SystemClientPool(name => { builds++; return new StubChatClient(name); }, "default");

        IChatClient first = pool.Get("gpt-a");
        IChatClient second = pool.Get("gpt-a");

        Assert.Same(first, second);
        Assert.Equal(1, builds);
    }

    [Fact]
    public void SinglePoolAlwaysReturnsTheSameClient()
    {
        var client = new StubChatClient("only");
        SystemClientPool pool = SystemClientPool.Single(client);

        Assert.Same(client, pool.Get(null));
        Assert.Same(client, pool.Get("some-other-model"));
    }

    [Fact]
    public void ObjectiveWithZeroLambdaIsPureQuality()
    {
        Assert.Equal(0.9, ModelSelectionOptimizer.Objective(quality: 0.9, normalizedTokens: 1.0, lambda: 0.0), 6);
    }

    [Fact]
    public void ObjectivePenalizesTokensWhenLambdaPositive()
    {
        double cheap = ModelSelectionOptimizer.Objective(quality: 0.9, normalizedTokens: 0.0, lambda: 0.3);
        double pricey = ModelSelectionOptimizer.Objective(quality: 0.9, normalizedTokens: 1.0, lambda: 0.3);

        Assert.Equal(0.9, cheap, 6);
        Assert.Equal(0.6, pricey, 6); // 0.9 - 0.3 * 1.0
        Assert.True(cheap > pricey);
    }

    [Fact]
    public void NormalizeIsMinMaxAndFlatWhenEqual()
    {
        Assert.Equal(0.0, ModelSelectionOptimizer.Normalize(100, 100, 300), 6);
        Assert.Equal(0.5, ModelSelectionOptimizer.Normalize(200, 100, 300), 6);
        Assert.Equal(1.0, ModelSelectionOptimizer.Normalize(300, 100, 300), 6);
        Assert.Equal(0.0, ModelSelectionOptimizer.Normalize(250, 250, 250), 6); // no spread => nothing to trade
    }

    [Fact]
    public async Task ConsoleSignalsSurfacesTotalTokensAsCostProxy()
    {
        var runtime = new RuntimeEvaluationContext(latencyMilliseconds: 120, inputTokens: 40, outputTokens: 60);
        Assert.Equal(100, runtime.TotalTokens); // computed when total not supplied

        EvaluationResult result = await new ConsoleSignalsEvaluator().EvaluateAsync(
            [new ChatMessage(ChatRole.User, "q")],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "a [context]")),
            additionalContext: [runtime]);

        Assert.True(result.TryGet(ConsoleSignalsEvaluator.TokensMetricName, out NumericMetric? tokens));
        Assert.Equal(100, tokens!.Value);
    }
}
