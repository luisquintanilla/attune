using System.Text.Json;

namespace Attune.Core;

public sealed record ScenarioExample(
    string Id,
    string Question,
    string GroundingContext,
    string ReferenceAnswer,
    string? Split = null)
{
    public bool IsValidation => string.Equals(Split, "validation", StringComparison.OrdinalIgnoreCase);
}

// Train drives optimization; Validation is held out and only used for the final before/after report.
public sealed record ScenarioSplit(
    IReadOnlyList<ScenarioExample> Train,
    IReadOnlyList<ScenarioExample> Validation);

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

    public static async Task<ScenarioSplit> LoadSplitAsync(string path, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ScenarioExample> all = await LoadAsync(path, cancellationToken);
        return Partition(all);
    }

    // Items tagged "validation" are held out; everything else (incl. untagged) is training data.
    public static ScenarioSplit Partition(IReadOnlyList<ScenarioExample> all)
    {
        List<ScenarioExample> train = [.. all.Where(e => !e.IsValidation)];
        List<ScenarioExample> validation = [.. all.Where(e => e.IsValidation)];

        if (train.Count == 0)
        {
            throw new InvalidOperationException("No training examples were found (every example is tagged validation).");
        }

        // Without a held-out set the report would just re-measure the training data, so require an explicit split.
        if (validation.Count == 0)
        {
            throw new InvalidOperationException("No validation examples were found. Tag at least one example with \"split\": \"validation\".");
        }

        return new ScenarioSplit(train, validation);
    }
}
