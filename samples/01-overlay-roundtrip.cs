#:project ../Attune.Core/Attune.Core.csproj

using Attune.Core;
using Microsoft.Extensions.AI;

// Attune sample 01 - ChatOptionsOverlay round-trip (OFFLINE, no Azure).
//
// The overlay is Attune's central serializable artifact: system instructions plus
// per-tool description overrides, the set of enabled tools, and the tool-choice
// mode. It is what the optimizer produces and what you would check in / ship. This
// sample builds one, projects it onto a ChatOptions, saves it, loads it back, and
// proves the round-trip is lossless - all without calling a model.

// 1) Build an overlay.
var overlay = new ChatOptionsOverlay(
    Instructions: "Answer only from the supplied context and end with the marker [context].",
    ToolDescriptions: new Dictionary<string, string>
    {
        ["lookup_population"] = "Look up the population of a named place.",
        ["get_timezone"] = "Return the UTC timezone for a named city.",
    },
    EnabledTools: ["lookup_population", "get_timezone"],
    ToolChoice: "auto");

// 2) Project onto a ChatOptions. The deterministic sampling knobs (temperature,
//    seed, max tokens) live here so every candidate is scored under identical decoding.
ChatOptions options = overlay.ToChatOptions();
Console.WriteLine("== ToChatOptions() ==");
Console.WriteLine($"instructions : {options.Instructions}");
Console.WriteLine($"temperature  : {options.Temperature}");
Console.WriteLine($"seed         : {options.Seed}");
Console.WriteLine($"max_tokens   : {options.MaxOutputTokens}");

// 3) The tools overload attaches AITools built from a registry and resolves the mode.
ToolRegistry registry = ToolRegistry.CreateDefault();
IReadOnlyList<AITool> tools = registry.BuildTools(overlay);
ChatToolMode mode = ToolRegistry.ResolveToolMode(overlay.ToolChoice);
ChatOptions withTools = overlay.ToChatOptions(tools, mode);
Console.WriteLine($"\ntools attached : {string.Join(", ", withTools.Tools!.Select(t => t.Name))}");
Console.WriteLine($"tool mode      : {withTools.ToolMode?.GetType().Name}");

// 4) Round-trip through disk. The overlay is a record with dictionary/array members,
//    so reference equality won't hold after deserialization. Instead, save the overlay,
//    load it back, re-save the reloaded copy, and confirm the two files are identical.
string path = Path.Combine(Path.GetTempPath(), $"attune-overlay-{Guid.NewGuid():N}.json");
await overlay.SaveAsync(path);
ChatOptionsOverlay reloaded = await ChatOptionsOverlay.LoadAsync(path);

string reloadedPath = Path.Combine(Path.GetTempPath(), $"attune-overlay-{Guid.NewGuid():N}.json");
await reloaded.SaveAsync(reloadedPath);

string before = await File.ReadAllTextAsync(path);
string after = await File.ReadAllTextAsync(reloadedPath);
Console.WriteLine($"\nsaved to       : {path}");
Console.WriteLine($"round-trip ok  : {before == after}");
File.Delete(path);
File.Delete(reloadedPath);
