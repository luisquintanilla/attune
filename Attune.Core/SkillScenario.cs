using System.Text.Json;

namespace Attune.Core;

// A grounded-QA item that also names the skill that SHOULD activate (ExpectedSkill). Items with
// a null/empty ExpectedSkill are deliberately uncovered by the baseline skills, to exercise
// skill DISCOVERY (the optimizer should synthesize a new skill that helps them).
public sealed record SkillScenarioExample(
    string Id,
    string Question,
    string GroundingContext,
    string ReferenceAnswer,
    string? ExpectedSkill = null,
    string? Split = null)
{
    public bool IsValidation => string.Equals(Split, "validation", StringComparison.OrdinalIgnoreCase);

    public bool ExpectsSkill => !string.IsNullOrWhiteSpace(ExpectedSkill);
}

public sealed record SkillScenarioSplit(
    IReadOnlyList<SkillScenarioExample> Train,
    IReadOnlyList<SkillScenarioExample> Validation);

public static class SkillScenarioLoader
{
    public static async Task<IReadOnlyList<SkillScenarioExample>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        SkillScenarioExample[]? examples = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.SkillScenarioExampleArray,
            cancellationToken);

        if (examples is null || examples.Length == 0)
        {
            throw new InvalidOperationException($"No skill examples were found in {path}.");
        }

        return examples;
    }

    public static async Task<SkillScenarioSplit> LoadSplitAsync(string path, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SkillScenarioExample> all = await LoadAsync(path, cancellationToken);
        return Partition(all);
    }

    public static SkillScenarioSplit Partition(IReadOnlyList<SkillScenarioExample> all)
    {
        List<SkillScenarioExample> train = [.. all.Where(e => !e.IsValidation)];
        List<SkillScenarioExample> validation = [.. all.Where(e => e.IsValidation)];

        if (train.Count == 0)
        {
            throw new InvalidOperationException("No training skill examples were found (every example is tagged validation).");
        }

        if (validation.Count == 0)
        {
            throw new InvalidOperationException("No validation skill examples were found. Tag at least one example with \"split\": \"validation\".");
        }

        return new SkillScenarioSplit(train, validation);
    }
}
