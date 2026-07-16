namespace Attune.Core;

// The mini-GEPA candidate is the whole ChatOptionsOverlay, but the reflective loop mutates ONE
// named "component" at a time (GEPA's dict[str,str] view). A component is addressed by key:
//   system_prompt        -> Instructions
//   tool:<name>          -> ToolDescriptions[<name>]
//   skill:<name>         -> the Body of the skill named <name>          (answer quality when fired)
//   skilldesc:<name>     -> the Description of the skill named <name>   (the activation cue)
// A skill contributes TWO text components: its description drives progressive-disclosure activation
// (exactly like a tool's description drives selection), and its body drives answer quality once it
// fires. Get/Set are pure over the immutable overlay (Set returns a new overlay), so a mutation to
// one component never clobbers the others.
public static class OverlayComponents
{
    public const string SystemPrompt = "system_prompt";
    public const string ToolPrefix = "tool:";
    public const string SkillPrefix = "skill:";
    public const string SkillDescPrefix = "skilldesc:";

    public static string ToolKey(string name) => ToolPrefix + name;

    public static string SkillKey(string name) => SkillPrefix + name;

    public static string SkillDescKey(string name) => SkillDescPrefix + name;

    // Enumerates the addressable components of an overlay. Tool components come from the supplied
    // tool names (typically the registry's enabled tools) unioned with any already-overridden
    // descriptions; skill components come from the overlay's skills.
    public static IReadOnlyList<string> Keys(ChatOptionsOverlay overlay, IReadOnlyList<string>? toolNames = null)
    {
        List<string> keys = [SystemPrompt];

        IEnumerable<string> tools = toolNames
            ?? (overlay.EnabledTools is { Length: > 0 } enabled ? enabled : [])
            ?? [];

        HashSet<string> toolSet = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in tools)
        {
            if (toolSet.Add(name))
            {
                keys.Add(ToolKey(name));
            }
        }

        if (overlay.ToolDescriptions is { Count: > 0 } descriptions)
        {
            foreach (string name in descriptions.Keys)
            {
                if (toolSet.Add(name))
                {
                    keys.Add(ToolKey(name));
                }
            }
        }

        if (overlay.Skills is { Length: > 0 } skills)
        {
            foreach (Skill skill in skills)
            {
                keys.Add(SkillDescKey(skill.Name));
                keys.Add(SkillKey(skill.Name));
            }
        }

        return keys;
    }

    public static string? Get(ChatOptionsOverlay overlay, string key)
    {
        if (string.Equals(key, SystemPrompt, StringComparison.Ordinal))
        {
            return overlay.Instructions;
        }

        if (key.StartsWith(ToolPrefix, StringComparison.Ordinal))
        {
            string name = key[ToolPrefix.Length..];
            return overlay.ToolDescriptions is not null && overlay.ToolDescriptions.TryGetValue(name, out string? value) ? value : null;
        }

        if (key.StartsWith(SkillDescPrefix, StringComparison.Ordinal))
        {
            string name = key[SkillDescPrefix.Length..];
            return overlay.Skills?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Description;
        }

        if (key.StartsWith(SkillPrefix, StringComparison.Ordinal))
        {
            string name = key[SkillPrefix.Length..];
            return overlay.Skills?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Body;
        }

        return null;
    }

    // Returns a NEW overlay with the addressed component replaced. Unknown skill/tool names are a
    // no-op (returns the same overlay); new skills are added via the discovery move, not Set.
    public static ChatOptionsOverlay Set(ChatOptionsOverlay overlay, string key, string value)
    {
        if (string.Equals(key, SystemPrompt, StringComparison.Ordinal))
        {
            return overlay with { Instructions = value };
        }

        if (key.StartsWith(ToolPrefix, StringComparison.Ordinal))
        {
            string name = key[ToolPrefix.Length..];
            Dictionary<string, string> descriptions = overlay.ToolDescriptions is null
                ? new(StringComparer.OrdinalIgnoreCase)
                : new(overlay.ToolDescriptions, StringComparer.OrdinalIgnoreCase);
            descriptions[name] = value;
            return overlay with { ToolDescriptions = descriptions };
        }

        if (key.StartsWith(SkillDescPrefix, StringComparison.Ordinal))
        {
            string name = key[SkillDescPrefix.Length..];
            if (overlay.Skills is not { Length: > 0 } skills)
            {
                return overlay;
            }

            int index = Array.FindIndex(skills, s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return overlay;
            }

            Skill[] updated = [.. skills];
            updated[index] = updated[index] with { Description = value };
            return overlay with { Skills = updated };
        }

        if (key.StartsWith(SkillPrefix, StringComparison.Ordinal))
        {
            string name = key[SkillPrefix.Length..];
            if (overlay.Skills is not { Length: > 0 } skills)
            {
                return overlay;
            }

            int index = Array.FindIndex(skills, s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index < 0)
            {
                return overlay;
            }

            Skill[] updated = [.. skills];
            updated[index] = updated[index] with { Body = value };
            return overlay with { Skills = updated };
        }

        return overlay;
    }

    public static string Describe(string key) => key switch
    {
        SystemPrompt => "system instruction",
        var k when k.StartsWith(ToolPrefix, StringComparison.Ordinal) => $"description of tool '{k[ToolPrefix.Length..]}'",
        var k when k.StartsWith(SkillDescPrefix, StringComparison.Ordinal) => $"activation cue of skill '{k[SkillDescPrefix.Length..]}'",
        var k when k.StartsWith(SkillPrefix, StringComparison.Ordinal) => $"body of skill '{k[SkillPrefix.Length..]}'",
        _ => key
    };
}
