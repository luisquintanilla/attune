using Microsoft.Extensions.AI;

namespace Attune.Core;

// Runtime consumption of an optimized overlay through a PLAIN IChatClient: this delegating client
// applies the overlay to every call — composes skills (progressive disclosure) for the incoming user
// task, attaches the enabled tools, and sets instructions + decoding via overlay.ToChatOptions(...).
// It's the "attach the optimization to what people already use" seam; the cleverness stayed offline.
public sealed class OverlayChatClient : DelegatingChatClient
{
    private readonly ChatOptionsOverlay _overlay;
    private readonly ToolRegistry? _registry;
    private readonly SkillComposer? _composer;

    public OverlayChatClient(
        IChatClient innerClient,
        ChatOptionsOverlay overlay,
        ToolRegistry? registry = null,
        SkillComposer? composer = null)
        : base(innerClient)
    {
        _overlay = overlay;
        _registry = registry;
        _composer = composer;
    }

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> materialized = Materialize(messages);
        ChatOptions chatOptions = BuildOptions(materialized);

        return base.GetResponseAsync(materialized, chatOptions, cancellationToken);
    }

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ChatMessage> materialized = Materialize(messages);
        ChatOptions chatOptions = BuildOptions(materialized);

        return base.GetStreamingResponseAsync(materialized, chatOptions, cancellationToken);
    }

    private ChatOptions BuildOptions(IReadOnlyList<ChatMessage> messages)
    {
        string taskText = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        string? effectiveInstructions = _overlay.Instructions;

        if (_composer is not null && _overlay.Skills is { Length: > 0 } skills)
        {
            SkillComposition composition = _composer.Compose(_overlay.Instructions, skills, taskText);
            effectiveInstructions = composition.Instructions;
        }

        ChatOptionsOverlay effective = _overlay with { Instructions = effectiveInstructions };
        if (_registry is null)
        {
            return effective.ToChatOptions();
        }

        IReadOnlyList<AITool> tools = _registry.BuildTools(_overlay);
        return effective.ToChatOptions(tools, ToolRegistry.ResolveToolMode(_overlay.ToolChoice));
    }

    private static IReadOnlyList<ChatMessage> Materialize(IEnumerable<ChatMessage> messages) =>
        messages as IReadOnlyList<ChatMessage> ?? [.. messages];
}
