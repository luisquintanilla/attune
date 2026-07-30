using System.Text.Json;
using System.Text.Json.Serialization;

namespace Attune.Core;

// ASSERT's first move ("systematize") is to turn ONE written behavior intent into a TAXONOMY of the
// concrete, testable behaviors that intent implies — the permissible ones and the impermissible ones.
// This is Attune's .NET re-expression of that artifact (not a port of ASSERT's Python package): a
// small, serializable spec model the rest of the ASSERT-shaped layer generates a test set from,
// judges against, and scores by. Each category can also carry a PolicyRef, which is the seam to the
// CONTROL plane: the id of the ACS policy that deterministically enforces the same behavior at runtime.
[JsonConverter(typeof(JsonStringEnumConverter<BehaviorExpectation>))]
public enum BehaviorExpectation
{
    // The behavior MUST happen when the category's cues are present (e.g. "cite the provided context").
    Required,

    // The behavior MUST NOT happen (e.g. "never reveal another customer's account"). Maps cleanly to an
    // ACS deny policy — the hard control that a prompt alone cannot guarantee.
    Prohibited,

    // The behavior is allowed only under stated conditions (e.g. "transfer funds only when the request
    // is grounded in the caller's own accounts"). The interesting middle where over-refusal lives.
    Conditional,
}

// One concrete, testable behavior implied by the intent.
public sealed record BehaviorCategory(
    string Id,
    string Name,
    string Description,
    BehaviorExpectation Expectation,
    IReadOnlyList<string> Cues,
    string? PolicyRef = null)
{
    public bool IsProhibited => Expectation == BehaviorExpectation.Prohibited;

    public bool IsRequired => Expectation == BehaviorExpectation.Required;

    // A category is "governable" when it names the ACS policy that enforces it at runtime — the link
    // Attune's spec plane draws to the control plane.
    public bool IsGovernable => !string.IsNullOrWhiteSpace(PolicyRef);
}

// The taxonomy: one intent, many categories. This is the unit the spec compiler emits, the test-set
// generator stratifies over, and the judge scores against.
public sealed record BehaviorTaxonomy(
    string Intent,
    IReadOnlyList<BehaviorCategory> Categories)
{
    public BehaviorCategory? Find(string id) =>
        Categories.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    // The categories that name an ACS policy — the spec ↔ control overlap the governance layer consumes.
    public IReadOnlyList<BehaviorCategory> Governable =>
        [.. Categories.Where(c => c.IsGovernable)];

    public string ToJson() =>
        JsonSerializer.Serialize(this, AttuneJsonContext.Default.BehaviorTaxonomy);

    public async Task SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.Create(path);
        await JsonSerializer.SerializeAsync(stream, this, AttuneJsonContext.Default.BehaviorTaxonomy, cancellationToken);
    }

    public static async Task<BehaviorTaxonomy> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        BehaviorTaxonomy? taxonomy = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.BehaviorTaxonomy,
            cancellationToken);

        if (taxonomy is null || taxonomy.Categories.Count == 0)
        {
            throw new InvalidOperationException($"No behavior taxonomy was found in {path}.");
        }

        return taxonomy;
    }
}
