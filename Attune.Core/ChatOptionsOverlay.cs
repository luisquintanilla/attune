using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.AI;

namespace Attune.Core;

// A reusable, named instruction fragment (Foundry "Agent Skills" shape). Description is the
// activation cue (an optimizable component, addressed as skilldesc: — the reflector rescopes it
// to control firing); Body is the refinable answer-quality text (addressed as skill:).
public sealed record Skill(string Name, string Description, string Body);

public sealed record ChatOptionsOverlay(
    string? Instructions = null,
    Dictionary<string, string>? ToolDescriptions = null,
    string[]? EnabledTools = null,
    string? ToolChoice = null,
    string? Model = null,
    Skill[]? Skills = null)
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    public ChatOptions ToChatOptions() => new()
    {
        Instructions = Instructions,
        Temperature = 0.0f,
        TopP = 1.0f,
        Seed = 1234,
        MaxOutputTokens = 220,
        ResponseFormat = ChatResponseFormat.Text
    };

    // Additive overload: reuse the base options and attach tools + tool-choice for the tool stage.
    public ChatOptions ToChatOptions(IReadOnlyList<AITool>? tools, ChatToolMode? toolMode)
    {
        ChatOptions options = ToChatOptions();
        if (tools is { Count: > 0 })
        {
            options.Tools = [.. tools];
            options.ToolMode = toolMode ?? ChatToolMode.Auto;
        }

        return options;
    }

    public async Task SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, this, AttuneJsonContext.Default.ChatOptionsOverlay, cancellationToken);
    }

    public static async Task<ChatOptionsOverlay> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync(stream, AttuneJsonContext.Default.ChatOptionsOverlay, cancellationToken)
            ?? throw new InvalidOperationException($"Could not deserialize overlay from {path}.");
    }
}
