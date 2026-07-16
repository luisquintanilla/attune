using System.Text.Json;

namespace Attune.Core;

// One tool in the vendored BFCL slice: the sanitized function name + a DELIBERATELY VAGUE seed
// description. The ground-truth NAME is what ExpectedToolEvaluator scores; the description is the
// optimizable component (tool:<name>) the reflective loop rewrites. Seeding vague is what creates
// the headroom that lets the tool axis move - it mirrors ToolRegistry.CreateDefault's philosophy,
// but over real, recognized functions (Berkeley Function-Calling Leaderboard). See
// bfcl-slice-provenance.md for the source rows and the original BFCL descriptions.
public sealed record BfclToolSpec(string Name, string Description);

public static class BfclToolLoader
{
    // Load the vendored BFCL tool union (name + vague description) into a stub ToolRegistry. The
    // stub delegates are never executed: the eval harness reads the first FunctionCallContent.Name
    // without invoking it, so tool SELECTION is scored declaration-only.
    public static async Task<ToolRegistry> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.OpenRead(path);
        BfclToolSpec[]? tools = await JsonSerializer.DeserializeAsync(
            stream,
            AttuneJsonContext.Default.BfclToolSpecArray,
            cancellationToken);

        if (tools is null || tools.Length == 0)
        {
            throw new InvalidOperationException($"No BFCL tools were found in {path}.");
        }

        return ToolRegistry.CreateStubs(tools.Select(t => (t.Name, t.Description)));
    }
}
