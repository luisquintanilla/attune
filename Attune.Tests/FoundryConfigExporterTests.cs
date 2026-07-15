using Attune.Core;
using Xunit;

namespace Attune.Tests;

public class FoundryConfigExporterTests
{
    [Fact]
    public void ExportsFoundryAgentConfigLayout()
    {
        ChatOptionsOverlay overlay = new(
            Instructions: "Answer from context. Cite [context].",
            ToolDescriptions: new Dictionary<string, string>
            {
                ["lookup_population"] = "Look up the \"population\" of a named city.",
            },
            Model: "gpt-4.1-mini",
            Skills:
            [
                new Skill("population-summary", "population: residents of a city", "State the exact number and cite [context]."),
            ]);

        string root = Path.Combine(Path.GetTempPath(), $"attune-foundry-{Guid.NewGuid():N}");
        try
        {
            string dir = FoundryConfigExporter.Export(overlay, root);

            string metadata = File.ReadAllText(Path.Combine(dir, "metadata.yaml"));
            Assert.Contains("model: gpt-4.1-mini", metadata);
            Assert.Contains("instruction_file: instructions.md", metadata);
            Assert.Contains("skill_dir: skills", metadata);

            Assert.Equal("Answer from context. Cite [context].\n", File.ReadAllText(Path.Combine(dir, "instructions.md")));

            string tools = File.ReadAllText(Path.Combine(dir, "tools.json"));
            Assert.Contains("\"name\": \"lookup_population\"", tools);
            Assert.Contains("\\\"population\\\"", tools); // embedded quotes are JSON-escaped

            string skill = File.ReadAllText(Path.Combine(dir, "skills", "population-summary", "SKILL.md"));
            Assert.Contains("name: population-summary", skill);
            Assert.Contains("description: \"population: residents of a city\"", skill); // colon => quoted YAML scalar
            Assert.Contains("State the exact number and cite [context].", skill);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void ExportsEmptyToolsArrayWhenNoTools()
    {
        ChatOptionsOverlay overlay = new(Instructions: "hi");
        string root = Path.Combine(Path.GetTempPath(), $"attune-foundry-{Guid.NewGuid():N}");
        try
        {
            string dir = FoundryConfigExporter.Export(overlay, root);
            Assert.Equal("[]\n", File.ReadAllText(Path.Combine(dir, "tools.json")));
            Assert.False(Directory.Exists(Path.Combine(dir, "skills")));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
