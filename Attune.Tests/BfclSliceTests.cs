using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Attune.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Tests;

// Guards the vendored BFCL tool-selection slice (samples/13) and its loader. The ExpectedToolEvaluator
// seam it depends on (name match + "none" abstain) is covered by ExpectedToolEvaluatorTests; these
// tests cover the NEW pieces: the declaration-only stub registry, and the integrity of the curated
// slice (so a regen/curation typo - a ground-truth name that isn't a registered tool, or a dotted
// name OpenAI would reject - fails loudly here rather than mid-run).
public class BfclSliceTests
{
    // OpenAI function names must match this; BFCL's dotted names are sanitized to satisfy it.
    private static readonly Regex ValidToolName = new("^[a-zA-Z0-9_-]{1,64}$", RegexOptions.Compiled);

    private static string RepoFile(string name, [CallerFilePath] string caller = "") =>
        Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(caller))!, name);

    [Fact]
    public void CreateStubsBuildsDeclarationOnlyToolsWithGivenDescriptions()
    {
        ToolRegistry registry = ToolRegistry.CreateStubs(
        [
            ("alpha_one", "Returns a value."),
            ("beta_two", "Returns a value."),
        ]);

        Assert.Contains("alpha_one", registry.AllToolNames);
        Assert.Contains("beta_two", registry.AllToolNames);

        IReadOnlyList<AITool> tools = registry.BuildTools(new ChatOptionsOverlay(EnabledTools: ["alpha_one"]));
        AITool tool = Assert.Single(tools);
        Assert.Equal("alpha_one", tool.Name);
        Assert.Equal("Returns a value.", tool.Description);
    }

    [Fact]
    public async Task LoaderBuildsVagueSeededRegistryFromVendoredFile()
    {
        ToolRegistry registry = await BfclToolLoader.LoadAsync(RepoFile("bfcl-tools.json"));

        Assert.Equal(13, registry.AllToolNames.Count);
        Assert.Contains("math_gcd", registry.AllToolNames);
        Assert.Contains("math_triangle_area_heron", registry.AllToolNames);

        // Every tool is offered as a declaration-only stub with the deliberately vague seed
        // description (the optimizer's headroom) and an OpenAI-valid (dot-free) name.
        foreach (AITool tool in registry.BuildTools(new ChatOptionsOverlay()))
        {
            Assert.Equal("Returns a value.", tool.Description);
            Assert.Matches(ValidToolName, tool.Name);
        }
    }

    [Fact]
    public async Task SliceIsInternallyConsistent()
    {
        ToolRegistry registry = await BfclToolLoader.LoadAsync(RepoFile("bfcl-tools.json"));
        HashSet<string> registered = new(registry.AllToolNames, StringComparer.OrdinalIgnoreCase);

        IReadOnlyList<UnifiedScenario> rows = await UnifiedScenarioLoader.LoadAsync(RepoFile("bfcl-scenarios.json"));

        UnifiedScenario[] selection = [.. rows.Where(r => r.ExpectsTool && !string.Equals(r.ExpectedTool, "none", StringComparison.OrdinalIgnoreCase))];
        UnifiedScenario[] abstain = [.. rows.Where(r => string.Equals(r.ExpectedTool, "none", StringComparison.OrdinalIgnoreCase))];

        Assert.Equal(21, rows.Count);
        Assert.Equal(13, selection.Length);
        Assert.Equal(8, abstain.Length);
        Assert.Equal(14, rows.Count(r => !r.IsValidation));
        Assert.Equal(7, rows.Count(r => r.IsValidation));

        // "none" is a valid abstain sentinel (non-empty => routes into the tool objective).
        Assert.All(abstain, r => Assert.True(r.ExpectsTool));

        // Every selection ground truth must be a REGISTERED tool - else the model can never score it.
        Assert.All(selection, r => Assert.Contains(r.ExpectedTool!, registered));

        // Every ground-truth name is OpenAI-valid (guards the dot -> underscore sanitization).
        Assert.All(selection, r => Assert.Matches(ValidToolName, r.ExpectedTool!));
    }

    [Fact]
    public async Task OpaqueSliceRemapsNamesButKeepsRowShape()
    {
        ToolRegistry registry = await BfclToolLoader.LoadAsync(RepoFile("bfcl-opaque-tools.json"));
        HashSet<string> registered = new(registry.AllToolNames, StringComparer.OrdinalIgnoreCase);

        // Every tool name is opaque (fn_NN) - the whole point of the ablation is that names carry
        // no selection signal, so the description channel is the only lever.
        Assert.Equal(13, registered.Count);
        Assert.All(registry.AllToolNames, n => Assert.Matches("^fn_[0-9]{2}$", n));

        IReadOnlyList<UnifiedScenario> rows = await UnifiedScenarioLoader.LoadAsync(RepoFile("bfcl-opaque-scenarios.json"));
        UnifiedScenario[] selection = [.. rows.Where(r => r.ExpectsTool && !string.Equals(r.ExpectedTool, "none", StringComparison.OrdinalIgnoreCase))];

        // Same row shape as the native slice, just remapped ground truth.
        Assert.Equal(21, rows.Count);
        Assert.Equal(13, selection.Length);
        Assert.Equal(8, rows.Count(r => string.Equals(r.ExpectedTool, "none", StringComparison.OrdinalIgnoreCase)));

        // Every selection ground truth is an opaque id that is actually registered (guards the legend).
        Assert.All(selection, r => Assert.Matches("^fn_[0-9]{2}$", r.ExpectedTool!));
        Assert.All(selection, r => Assert.Contains(r.ExpectedTool!, registered));
    }
}
