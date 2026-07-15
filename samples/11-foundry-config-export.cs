#:project ../Attune.Core/Attune.Core.csproj

// Attune sample 11 - Foundry config export (OFFLINE, no Azure).
//
// Makes the Attune -> Foundry mapping concrete: it projects a single ChatOptionsOverlay - the
// artifact all four Attune targets optimize - into Microsoft Foundry's `.agent_configs/<agent>/`
// layout (metadata.yaml + instructions.md + tools.json + skills/<name>/SKILL.md). This is a
// one-way export for illustration; Attune keeps optimizing the overlay.
//
// Fully standalone (writes to a temp dir and prints the tree, then cleans up). Run from anywhere:
//   dotnet run samples/11-foundry-config-export.cs

using Attune.Core;

// One overlay carrying all four targets: instructions, tool descriptions, model, and skills.
ChatOptionsOverlay overlay = new(
    Instructions: "Answer using ONLY the supplied context. Be concise, include the requested fact, and end with the literal marker [context].",
    ToolDescriptions: new Dictionary<string, string>
    {
        ["lookup_population"] = "Return the population of a named city or town.",
        ["convert_distance"] = "Convert a distance between kilometers and miles.",
    },
    Model: "gpt-4.1-mini",
    Skills:
    [
        new Skill(
            "population-summary",
            "Questions about how many people, residents, or inhabitants live in a place.",
            "State the exact population from the context and cite [context]."),
        new Skill(
            "elevation-summary",
            "Questions about elevation, height, or how tall a mountain or peak is.",
            "State the exact height in meters from the context and cite [context]."),
    ]);

string root = Path.Combine(Path.GetTempPath(), $"attune-agent-configs-{Guid.NewGuid():N}");
try
{
    string dir = FoundryConfigExporter.Export(overlay, root, agentName: "baseline");
    Console.WriteLine($"Exported Foundry agent config to: {dir}\n");

    foreach (string file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).OrderBy(f => f))
    {
        string relative = Path.GetRelativePath(root, file);
        Console.WriteLine($"===== {relative} =====");
        Console.WriteLine(File.ReadAllText(file).TrimEnd());
        Console.WriteLine();
    }

    Console.WriteLine("Mapping: instructions.md=instruction target, tools.json=tool target, metadata.model=model target, skills/=skill target.");
}
finally
{
    if (Directory.Exists(root))
    {
        Directory.Delete(root, recursive: true);
    }
}
