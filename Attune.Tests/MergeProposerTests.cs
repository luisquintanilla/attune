using Attune.Core;
using Xunit;

namespace Attune.Tests;

// GEPA's system-aware merge: two frontier descendants of a common ancestor that improved DIFFERENT
// components recombine into one child carrying BOTH wins. These tests are pure + offline (no model).
public class MergeProposerTests
{
    private static readonly string[] Tools = ["t1"];

    // Ancestor with a system prompt, one tool description, and one skill.
    private static ChatOptionsOverlay Ancestor() =>
        OverlayComponents.Set(
            new ChatOptionsOverlay(Instructions: "SYS0", EnabledTools: ["t1"], Skills: [new Skill("s1", "D0", "B0")]),
            "tool:t1", "T1-0");

    [Fact]
    public void AncestorsWalkTransitively()
    {
        IReadOnlyList<int[]> parents = [[], [0], [1]];

        Assert.Empty(MergeProposer.Ancestors(0, parents));
        Assert.Equal([0], MergeProposer.Ancestors(1, parents).Order());
        Assert.Equal([0, 1], MergeProposer.Ancestors(2, parents).Order());
    }

    [Fact]
    public void CrossoverTakesDisjointChangesFromEachLineage()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay x = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "tool:t1", "T1-Y");

        ChatOptionsOverlay child = MergeProposer.Crossover(ancestor, x, y, 0.7, 0.6, Tools, new Random(1));

        Assert.Equal("SYS-X", child.Instructions);                             // x's system win
        Assert.Equal("T1-Y", OverlayComponents.Get(child, "tool:t1"));         // y's tool win
        Assert.Equal("D0", OverlayComponents.Get(child, "skilldesc:s1"));      // untouched
        Assert.Equal("B0", OverlayComponents.Get(child, "skill:s1"));
    }

    [Fact]
    public void CrossoverConflictPrefersHigherScoringDescendant()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay x = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "system_prompt", "SYS-Y");

        Assert.Equal("SYS-X", MergeProposer.Crossover(ancestor, x, y, 0.9, 0.5, Tools, new Random(1)).Instructions);
        Assert.Equal("SYS-Y", MergeProposer.Crossover(ancestor, x, y, 0.5, 0.9, Tools, new Random(1)).Instructions);
    }

    [Fact]
    public void CrossoverUnionsAnAddedSkill()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay xAdd = ancestor with { Skills = [.. ancestor.Skills!, new Skill("s2", "D2", "B2")] };
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "tool:t1", "T1-Y");

        ChatOptionsOverlay child = MergeProposer.Crossover(ancestor, xAdd, y, 0.7, 0.6, Tools, new Random(1));

        Assert.Equal("T1-Y", OverlayComponents.Get(child, "tool:t1"));         // y's tool win
        Assert.Equal("D2", OverlayComponents.Get(child, "skilldesc:s2"));      // s2 carried from x's lineage
        Assert.Equal("B2", OverlayComponents.Get(child, "skill:s2"));
        Assert.Equal("D0", OverlayComponents.Get(child, "skilldesc:s1"));      // s1 preserved
    }

    [Fact]
    public void HasDesirablePredictorsDetectsDisjointChangeAndRejectsIdentity()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay x = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "tool:t1", "T1-Y");

        Assert.True(MergeProposer.HasDesirablePredictors(ancestor, x, y, Tools));
        Assert.False(MergeProposer.HasDesirablePredictors(ancestor, ancestor, ancestor, Tools));
    }

    [Fact]
    public void TryFindRejectsWhenOneIsAncestorOfTheOther()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay child = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");

        MergeAttempt? attempt = MergeProposer.TryFind(
            [ancestor, child],
            [[], [0]],
            [0.5, 0.7],
            [0, 1],
            Tools,
            new HashSet<(int, int, int)>(),
            new Random(1));

        Assert.Null(attempt); // 0 is an ancestor of 1 -> not a mergeable pair
    }

    [Fact]
    public void TryFindRejectsWhenAncestorIsNotDominated()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay x = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "tool:t1", "T1-Y");

        MergeAttempt? attempt = MergeProposer.TryFind(
            [ancestor, x, y],
            [[], [0], [0]],
            [0.9, 0.5, 0.6], // ancestor outscores both descendants -> filtered out
            [1, 2],
            Tools,
            new HashSet<(int, int, int)>(),
            new Random(1));

        Assert.Null(attempt);
    }

    [Fact]
    public void TryFindMergesSiblingWinsIntoOneChild()
    {
        ChatOptionsOverlay ancestor = Ancestor();
        ChatOptionsOverlay x = OverlayComponents.Set(ancestor, "system_prompt", "SYS-X");
        ChatOptionsOverlay y = OverlayComponents.Set(ancestor, "tool:t1", "T1-Y");

        MergeAttempt? attempt = MergeProposer.TryFind(
            [ancestor, x, y],
            [[], [0], [0]],
            [0.3, 0.7, 0.6], // both descendants dominate the ancestor
            [1, 2],
            Tools,
            new HashSet<(int, int, int)>(),
            new Random(1));

        Assert.NotNull(attempt);
        Assert.Equal(0, attempt!.Ancestor);
        Assert.Equal((1, 2), (attempt.Id1, attempt.Id2));
        Assert.Equal("SYS-X", attempt.Child.Instructions);
        Assert.Equal("T1-Y", OverlayComponents.Get(attempt.Child, "tool:t1"));
    }
}
