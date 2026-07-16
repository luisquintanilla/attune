using Attune.Core;
using Xunit;

namespace Attune.Tests;

public class ParetoPopulationTests
{
    [Fact]
    public void BestPerInstanceReturnsElementwiseMaxInInstanceOrder()
    {
        var population = new ParetoPopulation(["b", "a", "c"]);
        population.Add(1, new Dictionary<string, double> { ["a"] = 0.2, ["b"] = 0.8, ["c"] = 0.1 });
        population.Add(2, new Dictionary<string, double> { ["a"] = 0.7, ["b"] = 0.4, ["c"] = 0.9 });

        Assert.Equal([0.8, 0.7, 0.9], population.BestPerInstance());
    }

    [Fact]
    public void FrontierIncludesInstanceLeadersAndExcludesStrictlyDominatedMembers()
    {
        var population = new ParetoPopulation(["a", "b"]);
        population.Add(1, new Dictionary<string, double> { ["a"] = 0.9, ["b"] = 0.1 });
        population.Add(2, new Dictionary<string, double> { ["a"] = 0.1, ["b"] = 0.8 });
        population.Add(3, new Dictionary<string, double> { ["a"] = 0.2, ["b"] = 0.2 });

        Assert.Equal([1, 2], population.Frontier());
    }

    [Fact]
    public void FrontierIncludesAllMembersTiedForBestOnAnInstance()
    {
        var population = new ParetoPopulation(["a", "b"]);
        population.Add(2, new Dictionary<string, double> { ["a"] = 0.5, ["b"] = 0.1 });
        population.Add(1, new Dictionary<string, double> { ["a"] = 0.5, ["b"] = 0.0 });
        population.Add(3, new Dictionary<string, double> { ["a"] = 0.4, ["b"] = 0.9 });

        Assert.Equal([1, 2, 3], population.Frontier());
    }

    [Fact]
    public void SampleParentIsDeterministicAndOnlyReturnsLeadingMembers()
    {
        var population = new ParetoPopulation(["a", "b", "c"]);
        population.Add(10, new Dictionary<string, double> { ["a"] = 1.0, ["b"] = 0.2, ["c"] = 0.1 });
        population.Add(20, new Dictionary<string, double> { ["a"] = 0.2, ["b"] = 1.0, ["c"] = 1.0 });
        population.Add(30, new Dictionary<string, double> { ["a"] = 0.1, ["b"] = 0.1, ["c"] = 0.1 });

        var random = new Random(123);
        int[] first = [.. Enumerable.Range(0, 20).Select(_ => population.SampleParent(random))];

        random = new Random(123);
        int[] second = [.. Enumerable.Range(0, 20).Select(_ => population.SampleParent(random))];

        Assert.Equal(first, second);
        int[] leadingMemberIds = [10, 20];
        Assert.All(first, memberId => Assert.Contains(memberId, leadingMemberIds));
    }

    [Fact]
    public void SampleParentFallsBackToUniformValidMemberWhenAllScoresAreZero()
    {
        var population = new ParetoPopulation(["a", "b"]);
        population.Add(10, new Dictionary<string, double> { ["a"] = 0.0, ["b"] = 0.0 });
        population.Add(20, new Dictionary<string, double> { ["a"] = 0.0, ["b"] = 0.0 });

        for (int seed = 0; seed < 10; seed++)
        {
            int[] memberIds = [10, 20];
            Assert.Contains(population.SampleParent(new Random(seed)), memberIds);
        }
    }

    [Fact]
    public void MissingInstanceIdsDefaultToZero()
    {
        var population = new ParetoPopulation(["a", "b", "c"]);
        population.Add(1, new Dictionary<string, double> { ["b"] = 0.7 });
        population.Add(2, new Dictionary<string, double> { ["a"] = 0.3, ["c"] = 0.4 });

        Assert.Equal([0.3, 0.7, 0.4], population.BestPerInstance());
    }

    [Fact]
    public void EmptyPopulationThrowsWhenSamplingAndReturnsZeroBestScores()
    {
        var population = new ParetoPopulation(["a", "b"]);

        Assert.Equal([0.0, 0.0], population.BestPerInstance());
        Assert.Throws<InvalidOperationException>(() => population.SampleParent(new Random(0)));
    }

    [Fact]
    public void ReAddingSameMemberIdReplacesScores()
    {
        var population = new ParetoPopulation(["a", "b"]);
        population.Add(1, new Dictionary<string, double> { ["a"] = 0.9, ["b"] = 0.1 });
        population.Add(2, new Dictionary<string, double> { ["a"] = 0.3, ["b"] = 0.4 });
        population.Add(1, new Dictionary<string, double> { ["a"] = 0.1, ["b"] = 0.8 });

        Assert.Equal(2, population.Count);
        Assert.Equal([0.3, 0.8], population.BestPerInstance());
        Assert.Equal([1, 2], population.Frontier());
    }
}
