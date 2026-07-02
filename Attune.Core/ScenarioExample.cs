using System.Text.Json;

namespace Attune.Core;

public sealed record ScenarioExample(
    string Id,
    string Question,
    string GroundingContext,
    string ReferenceAnswer);

public static class ScenarioLoader
{
    public static async Task<IReadOnlyList<ScenarioExample>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        ScenarioExample[]? examples = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.ScenarioExampleArray,
            cancellationToken);

        if (examples is null || examples.Length == 0)
        {
            throw new InvalidOperationException($"No examples were found in {path}.");
        }

        return examples;
    }
}
