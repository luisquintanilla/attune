using Attune.Core;
using Microsoft.Extensions.AI;
using Xunit;

namespace Attune.Tests;

// Overlay must round-trip the new Model + Skills decision variables through source-gen JSON
// (reflection-based serialization is disabled in the file-based sample apps).
public class OverlayModelSkillsTests
{
    [Fact]
    public async Task RoundTripsModelAndSkills()
    {
        ChatOptionsOverlay overlay = new(
            Instructions: "Answer using the context.",
            Model: "gpt-4.1-mini",
            Skills:
            [
                new Skill("population-summary", "population and residents questions", "State the exact number and cite [context]."),
                new Skill("elevation-summary", "height and elevation questions", "State the exact height and cite [context].")
            ]);

        string path = Path.Combine(Path.GetTempPath(), $"attune-overlay-{Guid.NewGuid():N}.json");
        try
        {
            await overlay.SaveAsync(path);
            ChatOptionsOverlay loaded = await ChatOptionsOverlay.LoadAsync(path);

            Assert.Equal("gpt-4.1-mini", loaded.Model);
            Assert.NotNull(loaded.Skills);
            Assert.Equal(2, loaded.Skills!.Length);
            Assert.Equal("population-summary", loaded.Skills[0].Name);
            Assert.Equal("State the exact number and cite [context].", loaded.Skills[0].Body);
            Assert.Equal("elevation-summary", loaded.Skills[1].Name);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ModelIsNotBakedIntoDecodingOptions()
    {
        // Model selects the client (a search decision); it must not leak into ChatOptions decoding.
        ChatOptionsOverlay overlay = new(Instructions: "hi", Model: "gpt-4.1");
        ChatOptions options = overlay.ToChatOptions();
        Assert.Equal("hi", options.Instructions);
        Assert.DoesNotContain("gpt-4.1", options.Instructions ?? string.Empty);
    }

    [Fact]
    public async Task LegacyOverlayWithoutModelOrSkillsStillLoads()
    {
        // Back-compat: a pre-existing overlay JSON with none of the new fields must still deserialize.
        const string legacy = """
        { "instructions": "Answer briefly.", "toolChoice": "auto" }
        """;
        string path = Path.Combine(Path.GetTempPath(), $"attune-legacy-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, legacy);
        try
        {
            ChatOptionsOverlay loaded = await ChatOptionsOverlay.LoadAsync(path);
            Assert.Equal("Answer briefly.", loaded.Instructions);
            Assert.Null(loaded.Model);
            Assert.Null(loaded.Skills);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
