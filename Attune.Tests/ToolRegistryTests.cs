using Attune.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Tests;

public class ToolRegistryTests
{
    [Fact]
    public void RegistryExposesSpecificAndDistractorTools()
    {
        IReadOnlyList<string> names = ToolRegistry.CreateDefault().AllToolNames;

        Assert.Contains("lookup_population", names);
        Assert.Contains("convert_distance", names);
        Assert.Contains("get_timezone", names);
        // Generic distractors that a vague description would also match.
        Assert.Contains("lookup_stat", names);
        Assert.Contains("convert_units", names);
        Assert.Contains("get_city_info", names);
    }

    [Fact]
    public void BuildToolsAppliesDescriptionOverrideAndEnabledSubset()
    {
        ToolRegistry registry = ToolRegistry.CreateDefault();
        ChatOptionsOverlay overlay = new(
            ToolDescriptions: new Dictionary<string, string> { ["lookup_population"] = "Population of a city." },
            EnabledTools: ["lookup_population"]);

        IReadOnlyList<AITool> tools = registry.BuildTools(overlay);

        AITool tool = Assert.Single(tools);
        Assert.Equal("lookup_population", tool.Name);
        Assert.Equal("Population of a city.", tool.Description);
    }

    [Fact]
    public void BuildToolsFallsBackToVagueDefaultDescription()
    {
        ToolRegistry registry = ToolRegistry.CreateDefault();
        ChatOptionsOverlay overlay = new(EnabledTools: ["get_timezone"]);

        AITool tool = Assert.Single(registry.BuildTools(overlay));

        Assert.Equal("Returns a value.", tool.Description);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auto")]
    public void ResolveToolModeDefaultsToAuto(string? choice) =>
        Assert.IsType<AutoChatToolMode>(ToolRegistry.ResolveToolMode(choice));

    [Fact]
    public void ResolveToolModeRequiredAndNone()
    {
        Assert.IsType<RequiredChatToolMode>(ToolRegistry.ResolveToolMode("required"));
        Assert.IsType<NoneChatToolMode>(ToolRegistry.ResolveToolMode("none"));
    }

    [Fact]
    public void ResolveToolModeRequireSpecific()
    {
        RequiredChatToolMode mode = Assert.IsType<RequiredChatToolMode>(
            ToolRegistry.ResolveToolMode("require:lookup_population"));
        Assert.Equal("lookup_population", mode.RequiredFunctionName);
    }
}
