using System.Text.Json;

namespace Attune.Core;

// The single, unified task record for the all-in-one (mini-GEPA) optimizer. It is the UNION of the
// three standalone schemas: grounded-QA (GroundingContext + ReferenceAnswer), tool selection
// (ExpectedTool), and skills (ExpectedSkill). A missing field simply means that objective does not
// apply to the task, so one dataset can exercise instructions, tools, and skills at once. This
// mirrors how Foundry/GEPA use ONE dataset with per-target signals derived from the trace.
public sealed record UnifiedScenario(
    string Id,
    string Question,
    string? GroundingContext = null,
    string? ReferenceAnswer = null,
    string? ExpectedTool = null,
    string? ExpectedSkill = null,
    string? Split = null,
    string? Category = null)
{
    public bool IsValidation => string.Equals(Split, "validation", StringComparison.OrdinalIgnoreCase);

    // The BehaviorTaxonomy category this task exercises, when it was generated from an ASSERT-shaped
    // taxonomy. Lets the harness attach the taxonomy-grounded judge per task and lets scorecards and
    // GEPA feedback group failures by behavior category. Null for hand-written/legacy datasets.
    public bool HasCategory => !string.IsNullOrWhiteSpace(Category);

    // Which objectives this task participates in (drives per-objective sub-scoring + Pareto axes).
    public bool ExpectsAnswer => !string.IsNullOrWhiteSpace(ReferenceAnswer);

    public bool HasContext => !string.IsNullOrWhiteSpace(GroundingContext);

    public bool ExpectsTool => !string.IsNullOrWhiteSpace(ExpectedTool);

    public bool ExpectsSkill => !string.IsNullOrWhiteSpace(ExpectedSkill);
}

// Train drives the reflective loop; Validation is held out and only measured for the final
// before/after (same discipline as the standalone loaders).
public sealed record UnifiedScenarioSplit(
    IReadOnlyList<UnifiedScenario> Train,
    IReadOnlyList<UnifiedScenario> Validation);

public static class UnifiedScenarioLoader
{
    public static async Task<IReadOnlyList<UnifiedScenario>> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        UnifiedScenario[]? examples = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.UnifiedScenarioArray,
            cancellationToken);

        if (examples is null || examples.Length == 0)
        {
            throw new InvalidOperationException($"No unified examples were found in {path}.");
        }

        return examples;
    }

    public static async Task<UnifiedScenarioSplit> LoadSplitAsync(string path, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<UnifiedScenario> all = await LoadAsync(path, cancellationToken);
        return Partition(all);
    }

    public static UnifiedScenarioSplit Partition(IReadOnlyList<UnifiedScenario> all)
    {
        List<UnifiedScenario> train = [.. all.Where(e => !e.IsValidation)];
        List<UnifiedScenario> validation = [.. all.Where(e => e.IsValidation)];

        if (train.Count == 0)
        {
            throw new InvalidOperationException("No training examples were found (every example is tagged validation).");
        }

        if (validation.Count == 0)
        {
            throw new InvalidOperationException("No validation examples were found. Tag at least one example with \"split\": \"validation\".");
        }

        return new UnifiedScenarioSplit(train, validation);
    }
}
