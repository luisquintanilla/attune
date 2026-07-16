using Attune.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Tests;

internal sealed class RecordingChatClient : IChatClient
{
    public ChatOptions? LastOptions { get; private set; }

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        LastOptions = options;
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, options?.Instructions ?? "")));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}

public class OverlayChatClientTests
{
    [Fact]
    public async Task GetResponseAppliesOverlayInstructions()
    {
        var inner = new RecordingChatClient();
        var client = new OverlayChatClient(inner, new ChatOptionsOverlay(Instructions: "BASE"));

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "hello")]);

        Assert.NotNull(inner.LastOptions);
        ChatOptions options = inner.LastOptions;
        Assert.Equal("BASE", options.Instructions);
    }

    [Fact]
    public async Task GetResponseComposesMatchingSkillBody()
    {
        var inner = new RecordingChatClient();
        var overlay = new ChatOptionsOverlay(
            Instructions: "BASE",
            Skills:
            [
                new Skill(
                    "population-summary",
                    "population residents people questions",
                    "POP-BODY: cite [context].")
            ]);
        var client = new OverlayChatClient(
            inner,
            overlay,
            composer: new SkillComposer(new DescriptionOverlapActivator()));

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "How many people live in Metroville?")]);

        Assert.NotNull(inner.LastOptions);
        ChatOptions matched = inner.LastOptions;
        Assert.Contains("BASE", matched.Instructions!);
        Assert.Contains("POP-BODY", matched.Instructions!);

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "xyzzy quux")]);

        Assert.NotNull(inner.LastOptions);
        ChatOptions unrelated = inner.LastOptions;
        Assert.Contains("BASE", unrelated.Instructions!);
        Assert.DoesNotContain("POP-BODY", unrelated.Instructions!);
    }

    [Fact]
    public async Task GetResponseAttachesEnabledTools()
    {
        var inner = new RecordingChatClient();
        var overlay = new ChatOptionsOverlay(EnabledTools: ["lookup_population"]);
        var client = new OverlayChatClient(inner, overlay, ToolRegistry.CreateDefault());

        await client.GetResponseAsync([new ChatMessage(ChatRole.User, "How many people live in Metroville?")]);

        Assert.NotNull(inner.LastOptions);
        ChatOptions options = inner.LastOptions;
        Assert.NotNull(options.Tools);
        Assert.Contains(options.Tools!, tool => tool.Name == "lookup_population");
        Assert.IsType<AutoChatToolMode>(options.ToolMode);
    }

    [Fact]
    public async Task GetResponseIgnoresCallerInstructions()
    {
        var inner = new RecordingChatClient();
        var client = new OverlayChatClient(inner, new ChatOptionsOverlay(Instructions: "BASE"));

        await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "hello")],
            new ChatOptions { Instructions = "CALLER" });

        Assert.NotNull(inner.LastOptions);
        ChatOptions options = inner.LastOptions;
        Assert.Equal("BASE", options.Instructions);
    }

    [Fact]
    public async Task GetResponseWorksWithoutUserMessage()
    {
        var inner = new RecordingChatClient();
        var client = new OverlayChatClient(inner, new ChatOptionsOverlay(Instructions: "BASE"));

        await client.GetResponseAsync([new ChatMessage(ChatRole.Assistant, "hello")]);

        Assert.NotNull(inner.LastOptions);
        ChatOptions options = inner.LastOptions;
        Assert.Equal("BASE", options.Instructions);
    }
}
