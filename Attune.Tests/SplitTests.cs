using Attune.Core;
using Xunit;

namespace Attune.Tests;

public class SplitTests
{
    [Fact]
    public void PartitionSeparatesValidationAndTreatsUntaggedAsTrain()
    {
        List<ScenarioExample> all =
        [
            new("a", "q", "ctx", "ref", "train"),
            new("b", "q", "ctx", "ref"),            // untagged => train
            new("c", "q", "ctx", "ref", "Validation"), // case-insensitive
        ];

        ScenarioSplit split = ScenarioLoader.Partition(all);

        Assert.Equal(2, split.Train.Count);
        Assert.Single(split.Validation);
        Assert.Equal("c", split.Validation[0].Id);
    }

    [Fact]
    public void PartitionThrowsWithoutValidation() =>
        Assert.Throws<InvalidOperationException>(() =>
            ScenarioLoader.Partition([new("a", "q", "ctx", "ref", "train")]));

    [Fact]
    public void PartitionThrowsWithoutTrain() =>
        Assert.Throws<InvalidOperationException>(() =>
            ScenarioLoader.Partition([new("a", "q", "ctx", "ref", "validation")]));

    [Fact]
    public void ToolPartitionSeparatesValidation()
    {
        List<ToolScenarioExample> all =
        [
            new("a", "q", "lookup_population"),
            new("b", "q", "get_timezone", "validation"),
        ];

        ToolScenarioSplit split = ToolScenarioLoader.Partition(all);

        Assert.Single(split.Train);
        Assert.Single(split.Validation);
        Assert.Equal("b", split.Validation[0].Id);
    }
}
