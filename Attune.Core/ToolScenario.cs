using System.Text.Json;

namespace Attune.Core;

public sealed record ToolScenarioExample(
    string Id,
    string Question,
    string ExpectedTool,
    string? Split = null)
{
    public bool IsValidation => string.Equals(Split, "validation", StringComparison.OrdinalIgnoreCase);
}

public sealed record ToolScenarioSplit(
    IReadOnlyList<ToolScenarioExample> Train,
    IReadOnlyList<ToolScenarioExample> Validation);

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

    public static async Task<ToolScenarioSplit> LoadSplitAsync(string path, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ToolScenarioExample> all = await LoadAsync(path, cancellationToken);
        return Partition(all);
    }

    public static ToolScenarioSplit Partition(IReadOnlyList<ToolScenarioExample> all)
    {
        List<ToolScenarioExample> train = [.. all.Where(e => !e.IsValidation)];
        List<ToolScenarioExample> validation = [.. all.Where(e => e.IsValidation)];

        if (train.Count == 0)
        {
            throw new InvalidOperationException("No training tool examples were found (every example is tagged validation).");
        }

        if (validation.Count == 0)
        {
            throw new InvalidOperationException("No validation tool examples were found. Tag at least one example with \"split\": \"validation\".");
        }

        return new ToolScenarioSplit(train, validation);
    }
}
