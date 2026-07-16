using Attune.Core;
using Xunit;

namespace Attune.Tests;

// Progressive disclosure: the catalog (all names + descriptions) is always present, but only the
// BODIES of skills whose description matches the task are injected. The activator is deterministic.
public class SkillComposerTests
{
    private static readonly Skill Population = new(
        "population-summary",
        "population residents inhabitants people questions about a city or town",
        "POP-BODY: state the exact number and cite [context].");

    private static readonly Skill Elevation = new(
        "elevation-summary",
        "elevation height how tall a mountain or peak is in meters",
        "ELEV-BODY: state the exact height and cite [context].");

    private static SkillComposer Composer() => new(new DescriptionOverlapActivator());

    [Fact]
    public void CatalogAlwaysListsEverySkill()
    {
        SkillComposition composition = Composer().Compose("BASE", [Population, Elevation], "How many people live in Metroville?");

        Assert.Contains("BASE", composition.Instructions);
        Assert.Contains("population-summary", composition.Instructions);
        Assert.Contains("elevation-summary", composition.Instructions); // catalog lists it even though it won't activate
    }

    [Fact]
    public void OnlyMatchingSkillBodyIsInjected()
    {
        SkillComposition composition = Composer().Compose("BASE", [Population, Elevation], "How many people live in Metroville?");

        Assert.Contains("POP-BODY", composition.Instructions);
        Assert.DoesNotContain("ELEV-BODY", composition.Instructions);
        Assert.Equal(["population-summary"], composition.ActivatedSkills);
    }

    [Fact]
    public void DifferentTaskActivatesDifferentSkill()
    {
        SkillComposition composition = Composer().Compose("BASE", [Population, Elevation], "How tall is the mountain peak?");

        Assert.Contains("ELEV-BODY", composition.Instructions);
        Assert.DoesNotContain("POP-BODY", composition.Instructions);
        Assert.Equal(["elevation-summary"], composition.ActivatedSkills);
    }

    [Fact]
    public void Deterministic()
    {
        SkillComposition a = Composer().Compose("BASE", [Population, Elevation], "population of the city");
        SkillComposition b = Composer().Compose("BASE", [Population, Elevation], "population of the city");
        Assert.Equal(a.Instructions, b.Instructions);
        Assert.Equal(a.ActivatedSkills, b.ActivatedSkills);
    }

    [Fact]
    public void ActivationKeysOffDescriptionNotName()
    {
        // The skill NAME shares a token with the task, but its DESCRIPTION does not. With
        // description-only activation (the skilldesc lever), the skill must NOT fire.
        Skill nameOnly = new("frobnicate", "cartographic coordinate reconciliation internals", "NAME-BODY");
        SkillComposition composition = Composer().Compose("BASE", [nameOnly], "please frobnicate the widget");

        Assert.Empty(composition.ActivatedSkills);
        Assert.DoesNotContain("NAME-BODY", composition.Instructions);
        Assert.Contains("frobnicate", composition.Instructions); // still advertised in the catalog
    }

    [Fact]
    public void NoSkillsLeavesBaseInstructionUntouched()
    {
        SkillComposition composition = Composer().Compose("BASE", null, "anything");
        Assert.Equal("BASE", composition.Instructions);
        Assert.Empty(composition.ActivatedSkills);
    }

    [Fact]
    public void UnrelatedTaskActivatesNothingButKeepsCatalog()
    {
        SkillComposition composition = Composer().Compose("BASE", [Population, Elevation], "xyzzy quux frobnicate");
        Assert.Empty(composition.ActivatedSkills);
        Assert.DoesNotContain("POP-BODY", composition.Instructions);
        Assert.DoesNotContain("ELEV-BODY", composition.Instructions);
        Assert.Contains("population-summary", composition.Instructions); // catalog still advertised
    }
}
