using System.Globalization;
using System.Text;

namespace Attune.Core;

// Projects a ChatOptionsOverlay into Microsoft Foundry's `.agent_configs/<agent>/` layout, making
// the Attune -> Foundry mapping concrete. This is a one-way EXPORT for illustration (Attune keeps
// optimizing the overlay); it deliberately avoids reflection-based JSON so it is safe to call from
// the file-based sample apps (which disable reflection serialization).
//
//   <root>/<agent>/
//     metadata.yaml      model + temperature + file pointers
//     instructions.md    overlay.Instructions        (instruction target)
//     tools.json         overlay.ToolDescriptions     (tool target: names + descriptions)
//     skills/<name>/SKILL.md   overlay.Skills          (skill target: frontmatter + body)
public static class FoundryConfigExporter
{
    public static string Export(ChatOptionsOverlay overlay, string rootDir, string agentName = "baseline")
    {
        string dir = Path.Combine(rootDir, agentName);
        Directory.CreateDirectory(dir);

        File.WriteAllText(Path.Combine(dir, "instructions.md"), (overlay.Instructions ?? string.Empty).Trim() + "\n");
        File.WriteAllText(Path.Combine(dir, "tools.json"), BuildToolsJson(overlay.ToolDescriptions));
        File.WriteAllText(Path.Combine(dir, "metadata.yaml"), BuildMetadataYaml(overlay, agentName));

        string skillDir = Path.Combine(dir, "skills");
        foreach (Skill skill in overlay.Skills ?? [])
        {
            string oneSkillDir = Path.Combine(skillDir, Slug(skill.Name));
            Directory.CreateDirectory(oneSkillDir);
            File.WriteAllText(Path.Combine(oneSkillDir, "SKILL.md"), BuildSkillMarkdown(skill));
        }

        return dir;
    }

    private static string BuildMetadataYaml(ChatOptionsOverlay overlay, string agentName)
    {
        var builder = new StringBuilder();
        builder.AppendLine($"name: {agentName}");
        builder.AppendLine($"model: {overlay.Model ?? "(unset)"}");
        builder.AppendLine(FormattableString.Invariant($"temperature: {overlay.ToChatOptions().Temperature ?? 0.0f:0.0}"));
        builder.AppendLine("instruction_file: instructions.md");
        builder.AppendLine("tools_file: tools.json");
        builder.AppendLine("skill_dir: skills");
        return builder.ToString();
    }

    private static string BuildToolsJson(IReadOnlyDictionary<string, string>? tools)
    {
        if (tools is not { Count: > 0 })
        {
            return "[]\n";
        }

        var builder = new StringBuilder();
        builder.AppendLine("[");
        int i = 0;
        foreach (KeyValuePair<string, string> tool in tools)
        {
            string comma = ++i < tools.Count ? "," : string.Empty;
            builder.AppendLine($"  {{ \"name\": {JsonString(tool.Key)}, \"description\": {JsonString(tool.Value)} }}{comma}");
        }

        builder.AppendLine("]");
        return builder.ToString();
    }

    private static string BuildSkillMarkdown(Skill skill)
    {
        var builder = new StringBuilder();
        builder.AppendLine("---");
        builder.AppendLine($"name: {skill.Name}");
        builder.AppendLine($"description: {YamlScalar(skill.Description)}");
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine(skill.Body.Trim());
        return builder.ToString();
    }

    private static string Slug(string name)
    {
        var builder = new StringBuilder(name.Length);
        foreach (char c in name.Trim().ToLowerInvariant())
        {
            builder.Append(char.IsLetterOrDigit(c) ? c : '-');
        }

        string slug = builder.ToString().Trim('-');
        return string.IsNullOrEmpty(slug) ? "skill" : slug;
    }

    // Minimal, reflection-free JSON string encoder (escapes the characters JSON requires).
    private static string JsonString(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < ' ')
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }

                    break;
            }
        }

        builder.Append('"');
        return builder.ToString();
    }

    // Quote a YAML scalar when it contains characters that would otherwise change parsing.
    private static string YamlScalar(string value) =>
        value.IndexOfAny([':', '#', '\'', '"', '\n']) >= 0
            ? $"\"{value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\""
            : value;
}
