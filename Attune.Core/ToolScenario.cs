using System.Text.Json;

namespace Attune.Core;

public sealed record ToolScenarioExample(
    string Id,
    string Question,
    string ExpectedTool);

public static class ToolScenarioLoader
{
    public static async Task<IReadOnlyList<ToolScenarioExample>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        ToolScenarioExample[]? examples = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.ToolScenarioExampleArray,
            cancellationToken);

        if (examples is null || examples.Length == 0)
        {
            throw new InvalidOperationException($"No tool examples were found in {path}.");
        }

        return examples;
    }
}
