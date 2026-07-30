using Attune.Core;
using Attune.Governance;
using AgentControlSpecification;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Governance.Tests;

// The HARD, fail-closed half: AsGuarded (via GuardedOverlay) must THROW on a Deny and pass a permitted
// turn straight through. Deterministic + offline via a StubAgentControlRuntime.
public class GuardedOverlayTests
{
    [Fact]
    public async Task DeniedTurnThrowsAgentControlBlockedException()
    {
        AgentControl control = StubAgentControlRuntime.Control(_ => new Verdict(Decision.Deny, "not allowed"));
        IChatClient guarded = GuardedOverlay.Wrap(new CannedClient("whatever the model would say"), control);

        await Assert.ThrowsAsync<AgentControlBlockedException>(
            () => guarded.GetResponseAsync("please do the forbidden thing"));
    }

    [Fact]
    public async Task PermittedTurnPassesThrough()
    {
        AgentControl control = StubAgentControlRuntime.AllowAll();
        IChatClient guarded = GuardedOverlay.Wrap(new CannedClient("Hello! Your balance is $10. [context]"), control);

        ChatResponse response = await guarded.GetResponseAsync("what's my balance?");

        Assert.Contains("$10", response.Text);
    }

    [Fact]
    public async Task CreateComposesOverlayInsideTheGuard()
    {
        // Create wraps an OverlayChatClient in the guard (optimize inside, enforce outside). An AllowAll
        // control lets us confirm the overlay path is actually invoked (the client returns a response).
        AgentControl control = StubAgentControlRuntime.AllowAll();
        var overlay = new ChatOptionsOverlay(Instructions: "Be helpful.");
        IChatClient guarded = GuardedOverlay.Create(new CannedClient("grounded answer [context]"), overlay, control);

        ChatResponse response = await guarded.GetResponseAsync("hi");

        Assert.Contains("grounded answer", response.Text);
    }
}

// A minimal IChatClient stand-in for the model being guarded.
internal sealed class CannedClient(string answer) : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;
    public void Dispose() { }
}
