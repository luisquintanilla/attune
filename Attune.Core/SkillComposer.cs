using System.Text;

namespace Attune.Core;

// Decides which skills apply to a given task. Progressive disclosure hinges on this: the model
// always sees the skill CATALOG (name + description), but a skill's full BODY is injected only
// when the activator fires for the task.
public interface ISkillActivator
{
    bool ShouldActivate(Skill skill, string task);
}

// Deterministic v1 activator: a skill fires when its DESCRIPTION shares at least `minOverlap`
// significant tokens with the task. The description is the activation cue (progressive disclosure),
// so keying only off it — not the name — makes the cue the single optimizable lever the reflective
// loop rewrites via the skilldesc:<name> component. Offline-testable and cheap (no model call).
// Swap for an embedding/LLM activator behind this same interface later.
public sealed class DescriptionOverlapActivator(int minOverlap = 1) : ISkillActivator
{
    private static readonly HashSet<string> Stopwords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "with", "that", "this", "use", "when", "about", "into", "from",
        "your", "you", "are", "any", "which", "what", "how", "does", "did", "will", "can",
        "questions", "question", "asks", "asked", "asking", "answer", "answers", "should",
    };

    public bool ShouldActivate(Skill skill, string task)
    {
        HashSet<string> taskTokens = Tokenize(task);
        if (taskTokens.Count == 0)
        {
            return false;
        }

        int overlap = Tokenize(skill.Description).Count(taskTokens.Contains);
        return overlap >= minOverlap;
    }

    private static HashSet<string> Tokenize(string text)
    {
        HashSet<string> tokens = new(StringComparer.OrdinalIgnoreCase);
        var current = new StringBuilder();

        foreach (char c in text)
        {
            if (char.IsLetterOrDigit(c))
            {
                current.Append(char.ToLowerInvariant(c));
                continue;
            }

            Add(tokens, current);
        }

        Add(tokens, current);
        return tokens;
    }

    private static void Add(HashSet<string> tokens, StringBuilder current)
    {
        if (current.Length >= 3)
        {
            string token = current.ToString();
            if (!Stopwords.Contains(token))
            {
                tokens.Add(token);
            }
        }

        current.Clear();
    }
}

public sealed record SkillComposition(string Instructions, IReadOnlyList<string> ActivatedSkills);

// Builds the effective system instruction from a base instruction plus a skill set, using
// progressive disclosure: every skill is advertised in a catalog (metadata only), but only the
// bodies of skills the activator selects for the task are appended. Mirrors Foundry's
// compose_instructions() behavior.
public sealed class SkillComposer(ISkillActivator activator)
{
    public SkillComposition Compose(string? baseInstruction, IReadOnlyList<Skill>? skills, string task)
    {
        string baseText = baseInstruction ?? string.Empty;

        if (skills is not { Count: > 0 })
        {
            return new SkillComposition(baseText, []);
        }

        List<Skill> active = [.. skills.Where(s => activator.ShouldActivate(s, task))];

        var builder = new StringBuilder(baseText);

        builder.AppendLine().AppendLine().AppendLine("Available skills (use when relevant):");
        foreach (Skill skill in skills)
        {
            builder.AppendLine($"- {skill.Name}: {skill.Description}");
        }

        if (active.Count > 0)
        {
            builder.AppendLine().AppendLine("Active skill instructions for this task:");
            foreach (Skill skill in active)
            {
                builder.AppendLine().AppendLine($"## {skill.Name}").AppendLine(skill.Body);
            }
        }

        return new SkillComposition(builder.ToString().TrimEnd(), [.. active.Select(s => s.Name)]);
    }
}
