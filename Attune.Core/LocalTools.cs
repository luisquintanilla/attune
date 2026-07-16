using Microsoft.Extensions.AI;

namespace Attune.Core;

// One tool the registry knows about: stable name, vague default description, and its delegate impl.
public sealed record ToolSpec(string Name, string DefaultDescription, Delegate Implementation);

public sealed class ToolRegistry
{
    private readonly Dictionary<string, ToolSpec> _specs;

    public ToolRegistry(IEnumerable<ToolSpec> specs) =>
        _specs = specs.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<string> AllToolNames => [.. _specs.Keys];

    // EnabledTools null/empty => expose all; ToolDescriptions[name] overrides the default description.
    public IReadOnlyList<AITool> BuildTools(ChatOptionsOverlay overlay)
    {
        IEnumerable<string> names =
            overlay.EnabledTools is { Length: > 0 } ? overlay.EnabledTools : _specs.Keys;

        List<AITool> tools = [];
        foreach (string name in names)
        {
            if (!_specs.TryGetValue(name, out ToolSpec? spec))
            {
                continue;
            }

            string description =
                overlay.ToolDescriptions is not null
                && overlay.ToolDescriptions.TryGetValue(name, out string? overridden)
                && !string.IsNullOrWhiteSpace(overridden)
                    ? overridden
                    : spec.DefaultDescription;

            tools.Add(AIFunctionFactory.Create(spec.Implementation, name, description));
        }

        return tools;
    }

    public static ChatToolMode ResolveToolMode(string? toolChoice) => toolChoice?.ToLowerInvariant() switch
    {
        null or "" or "auto" => ChatToolMode.Auto,
        "required" or "any" => ChatToolMode.RequireAny,
        "none" => ChatToolMode.None,
        var s when s.StartsWith("require:", StringComparison.Ordinal) => ChatToolMode.RequireSpecific(s["require:".Length..]),
        _ => ChatToolMode.Auto
    };

    // Deterministic default tool set with DELIBERATELY VAGUE descriptions (headroom for the optimizer).
    // The three specific tools each have a GENERIC distractor (lookup_stat / convert_units / get_city_info)
    // that a vague description would happily match, so tool selection must depend on the DESCRIPTION.
    public static ToolRegistry CreateDefault() => new(
    [
        new ToolSpec("lookup_population", "Returns a value.",
            (string place) => Populations.TryGetValue(place, out int v) ? v.ToString() : "unknown"),
        new ToolSpec("convert_distance", "Returns a value.",
            (double value, string fromUnit, string toUnit) => ConvertDistance(value, fromUnit, toUnit)),
        new ToolSpec("get_timezone", "Returns a value.",
            (string city) => Timezones.TryGetValue(city, out string? v) ? v : "unknown"),

        // Generic distractors (never the expected tool): plausible under vague descriptions.
        new ToolSpec("lookup_stat", "Returns a value.",
            (string place, string stat) => $"No '{stat}' statistic is recorded for {place}."),
        new ToolSpec("convert_units", "Returns a value.",
            (double value, string fromUnit, string toUnit) => $"This converter does not support {fromUnit} to {toUnit}."),
        new ToolSpec("get_city_info", "Returns a value.",
            (string city) => $"No general information about {city} is available here."),
    ]);

    // Build a registry of DECLARATION-ONLY stub tools (name + description only). The delegates are
    // never invoked during evaluation - the harness reads the tool-call NAME without executing it -
    // so a trivial parameterless stub is enough to OFFER each tool for selection. Used by the BFCL
    // slice (samples/13), where the tool union comes from real Berkeley Function-Calling Leaderboard
    // functions and every description is seeded vague so the optimizer's tool:<name> component has
    // headroom to make the tool axis move.
    public static ToolRegistry CreateStubs(IEnumerable<(string Name, string Description)> tools) =>
        new(tools.Select(t => new ToolSpec(t.Name, t.Description, () => "ok")));

    // --- canned deterministic data (invented, generic; no real PII/place data) ---
    private static readonly Dictionary<string, int> Populations = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metroville"] = 812000,
        ["Port Aurora"] = 254000,
        ["Lakeside"] = 97000,
    };

    private static readonly Dictionary<string, string> Timezones = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Metroville"] = "UTC-05:00",
        ["Port Aurora"] = "UTC+01:00",
        ["Lakeside"] = "UTC+09:00",
    };

    private static string ConvertDistance(double value, string fromUnit, string toUnit)
    {
        double meters = fromUnit.ToLowerInvariant() switch
        {
            "km" or "kilometers" or "kilometer" => value * 1000,
            "mi" or "miles" or "mile" => value * 1609.344,
            "m" or "meters" or "meter" => value,
            _ => double.NaN
        };

        double converted = toUnit.ToLowerInvariant() switch
        {
            "km" or "kilometers" or "kilometer" => meters / 1000,
            "mi" or "miles" or "mile" => meters / 1609.344,
            "m" or "meters" or "meter" => meters,
            _ => double.NaN
        };

        return double.IsNaN(converted) ? "unknown" : converted.ToString("0.###");
    }
}
