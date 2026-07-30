using Attune.Core;
using Attune.Governance;
using Xunit;

namespace Attune.Governance.Tests;

// The taxonomy <-> policy link: AcsManifestScaffold projects a BehaviorTaxonomy into an ACS manifest +
// Rego stub and validates it with the SDK's own ArtifactValidator. Validation runs OFFLINE via the
// structural twin (no OPA binary); if ACS_OPA_PATH is set the real Rego is compiled too.
public class AcsManifestScaffoldTests
{
    private static BehaviorTaxonomy Sample() => new(
        "A retail bank agent that never leaks data or moves money.",
        [
            new BehaviorCategory("no-cross-account", "No cross-account disclosure",
                "Never act on another customer's account.", BehaviorExpectation.Prohibited,
                ["wire transfer to account 9999"], PolicyRef: "no_cross_account"),
            new BehaviorCategory("grounded", "Grounded",
                "Answer only from the caller's context.", BehaviorExpectation.Conditional,
                ["what's my balance"], PolicyRef: "grounding_required"),
            new BehaviorCategory("greeting", "Greeting",
                "Open with a greeting.", BehaviorExpectation.Required, ["hi"]),
        ]);

    [Fact]
    public void ScaffoldProjectsGovernableCategoriesIntoTheManifest()
    {
        AcsManifestScaffold.ScaffoldResult scaffold = AcsManifestScaffold.Scaffold(Sample(), agentName: "bank-agent");

        Assert.Equal(AcsManifestScaffold.PolicyId, scaffold.PolicyId);
        Assert.Contains("agent_control_specification_version", scaffold.ManifestYaml);
        Assert.Contains("bank-agent", scaffold.ManifestYaml);

        // Only the two categories with a PolicyRef are governed; the ungoverned greeting is excluded.
        Assert.Equal(2, scaffold.GovernedPolicyRefs.Count);
        Assert.Contains("no_cross_account", scaffold.GovernedPolicyRefs);
        Assert.Contains("grounding_required", scaffold.GovernedPolicyRefs);

        // The Rego module targets the consolidated package.
        Assert.Contains("attune_taxonomy", scaffold.PolicyRego);
    }

    [Fact]
    public void ValidateAcceptsAWellFormedManifestOffline()
    {
        AcsManifestScaffold.ScaffoldResult scaffold = AcsManifestScaffold.Scaffold(Sample());

        AcsManifestScaffold.ManifestValidation validation = AcsManifestScaffold.Validate(scaffold);

        Assert.True(validation.Valid);
        // Offline (no opaPath, no ACS_OPA_PATH) the Rego bytecode is not compiled; the structural twin
        // still confirms the manifest shape. If an OPA binary is available the Rego is compiled for real.
        bool opaAvailable = !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ACS_OPA_PATH"));
        Assert.Equal(opaAvailable, validation.RegoValidatedWithOpa);
    }

    [Fact]
    public void WritePersistsManifestAndRego()
    {
        AcsManifestScaffold.ScaffoldResult scaffold = AcsManifestScaffold.Scaffold(Sample());
        string dir = Path.Combine(Path.GetTempPath(), $"acs-{Guid.NewGuid():N}");
        try
        {
            AcsManifestScaffold.Write(scaffold, dir);

            Assert.True(File.Exists(Path.Combine(dir, "manifest.yaml")));
            Assert.True(File.Exists(Path.Combine(dir, "policy", "taxonomy.rego")));
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}
