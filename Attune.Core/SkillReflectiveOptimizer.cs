using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Attune.Core;

public sealed record SkillOptimizationResult(
    SkillCandidateReport Baseline,
    SkillCandidateReport Best,
    IReadOnlyList<SkillCandidateReport> History,
    SkillCandidateReport ValidationBaseline,
    SkillCandidateReport ValidationBest);

// Stage-3 optimizer over the Foundry "skills" target. Two moves per iteration:
//   IMPROVE  - rewrite the BODY (never the Description) of an existing skill that activated on
//              failing tasks, so progressive disclosure injects better guidance.
//   DISCOVER - when failing tasks had NO skill activate, synthesize a brand-new skill (name +
//              description + body), deduped against the current set and capped at MaxSkills to
//              guard the token-growth trade-off Foundry warns about.
// Selection is strict-improvement on the train split; the final report is on held-out validation.
public sealed class SkillReflectiveOptimizer(
    SkillEvaluationHarness harness,
    IChatClient reflectorClient,
    int maxSkills = 4)
{
    private const double FailureThreshold = 0.75;

    public async Task<SkillOptimizationResult> OptimizeAsync(
        IReadOnlyList<Skill> baselineSkills,
        string fixedInstruction,
        IReadOnlyList<SkillScenarioExample> trainExamples,
        IReadOnlyList<SkillScenarioExample> validationExamples,
        int iterations = 3,
        CancellationToken cancellationToken = default)
    {
        ChatOptionsOverlay baselineOverlay = new(Instructions: fixedInstruction, Skills: [.. baselineSkills]);

        SkillCandidateReport baseline = await harness.EvaluateAsync(0, baselineOverlay, trainExamples, cancellationToken);
        SkillCandidateReport best = baseline;
        ChatOptionsOverlay bestOverlay = baselineOverlay;
        List<SkillCandidateReport> history = [baseline];

        SkillEvaluationHarness.PrintCandidate("skill baseline (train)", baseline);

        for (int iteration = 1; iteration <= iterations; iteration++)
        {
            List<Skill> skills = [.. bestOverlay.Skills ?? []];

            // IMPROVE: rewrite the body of the worst-performing skill that actually fired on failures.
            Skill? toImprove = SelectSkillToImprove(best);
            if (toImprove is not null)
            {
                string newBody = await ProposeSkillBodyAsync(toImprove, best, iteration, cancellationToken);
                if (!string.IsNullOrWhiteSpace(newBody) && !string.Equals(newBody, toImprove.Body, StringComparison.Ordinal))
                {
                    int index = skills.FindIndex(s => string.Equals(s.Name, toImprove.Name, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0)
                    {
                        skills[index] = toImprove with { Body = newBody };
                        Console.WriteLine($"  improve: rewrote body of '{toImprove.Name}'.");
                    }
                }
            }

            // DISCOVER: if uncovered failures remain and we're under the cap, synthesize a new skill.
            if (skills.Count < maxSkills)
            {
                List<SkillExampleRun> uncovered = [.. best.Examples
                    .Where(e => e.ActivatedSkills.Count == 0 && e.Score < FailureThreshold)];

                if (uncovered.Count > 0)
                {
                    Skill? discovered = await ProposeNewSkillAsync(uncovered, iteration, cancellationToken);
                    if (discovered is not null && IsNovel(discovered, skills))
                    {
                        skills.Add(discovered);
                        Console.WriteLine($"  discover: added new skill '{discovered.Name}' ({discovered.Description}).");
                    }
                }
            }

            ChatOptionsOverlay candidate = bestOverlay with { Skills = [.. skills] };
            SkillCandidateReport report = await harness.EvaluateAsync(iteration, candidate, trainExamples, cancellationToken);
            history.Add(report);
            SkillEvaluationHarness.PrintCandidate($"skill candidate {iteration} (train)", report);

            // Strict improvement: keep the earliest winner on ties to avoid churn from judge noise.
            if (report.Score > best.Score)
            {
                best = report;
                bestOverlay = candidate;
            }
        }

        SkillCandidateReport validationBaseline = await harness.EvaluateAsync(0, baselineOverlay, validationExamples, cancellationToken);
        SkillCandidateReport validationBest = await harness.EvaluateAsync(best.Iteration, bestOverlay, validationExamples, cancellationToken);
        SkillEvaluationHarness.PrintCandidate("skill baseline (validation)", validationBaseline);
        SkillEvaluationHarness.PrintCandidate("skill best (validation)", validationBest);

        return new SkillOptimizationResult(baseline, best, history, validationBaseline, validationBest);
    }

    // The worst-scoring existing skill that fired on at least one failing example (body is the lever).
    private static Skill? SelectSkillToImprove(SkillCandidateReport report)
    {
        return report.Examples
            .Where(e => e.Score < FailureThreshold)
            .SelectMany(e => e.ActivatedSkills.Select(name => (name, e.Score)))
            .GroupBy(x => x.name, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Average(x => x.Score))
            .Select(g => report.Overlay.Skills?.FirstOrDefault(s => string.Equals(s.Name, g.Key, StringComparison.OrdinalIgnoreCase)))
            .FirstOrDefault(s => s is not null);
    }

    private async Task<string> ProposeSkillBodyAsync(Skill skill, SkillCandidateReport report, int iteration, CancellationToken cancellationToken)
    {
        string failures = string.Join("\n\n", report.Examples
            .Where(e => e.ActivatedSkills.Contains(skill.Name, StringComparer.OrdinalIgnoreCase) && e.Score < FailureThreshold)
            .OrderBy(e => e.Score)
            .Take(4)
            .Select(e => $$"""
            Question: {{e.Example.Question}}
            Reference: {{e.Example.ReferenceAnswer}}
            Answer: {{TrimForPrompt(e.Answer, 500)}}
            Score: {{e.Score:0.000}}
            Reasons: {{EvaluationHarness.MetricReasons(e.Metrics)}}
            """));

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You refine the BODY of a reusable agent skill (its step-by-step guidance). Keep it focused on how to answer this class of task well. Return ONLY the replacement body inside <body>...</body>. Do not change the skill's name or purpose. No prose outside the tags."),
            new(ChatRole.User, $$"""
            Skill name: {{skill.Name}}
            Skill description (FIXED, do not restate): {{skill.Description}}

            Current body:
            <body>{{skill.Body}}</body>

            Tasks where this skill activated but the answer was weak:
            {{failures}}

            Rewrite the body so the model answers these correctly: state the exact requested fact from the supplied context and include the literal citation marker [context]. Keep it under 80 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(
            messages,
            new ChatOptions
            {
                Temperature = 0.0f,
                TopP = 1.0f,
                Seed = 8000 + iteration,
                MaxOutputTokens = 300,
                ResponseFormat = ChatResponseFormat.Text
            },
            cancellationToken);

        return ExtractTag(response.Text, "body", 800);
    }

    private async Task<Skill?> ProposeNewSkillAsync(IReadOnlyList<SkillExampleRun> uncovered, int iteration, CancellationToken cancellationToken)
    {
        string samples = string.Join("\n", uncovered
            .Take(4)
            .Select(e => $"- {e.Example.Question} (reference: {e.Example.ReferenceAnswer})"));

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You discover a NEW reusable agent skill from tasks that no existing skill handled. Return ONLY a JSON object inside <json>...</json> with keys \"name\" (kebab-case), \"description\", and \"body\". The description is the ACTIVATION CUE: pack it with the concrete trigger keywords a user would use for this class of task (synonyms too), because a skill activates when the task shares vocabulary with its description. The body is step-by-step guidance. No prose outside the tags."),
            new(ChatRole.User, $$"""
            These tasks had no skill and were answered poorly:
            {{samples}}

            Propose one skill that would help this whole class of task. The body must instruct the model to state the exact requested fact from the supplied context and include the literal citation marker [context]. Keep the body under 80 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(
            messages,
            new ChatOptions
            {
                Temperature = 0.0f,
                TopP = 1.0f,
                Seed = 9000 + iteration,
                MaxOutputTokens = 300,
                ResponseFormat = ChatResponseFormat.Text
            },
            cancellationToken);

        return ParseSkill(response.Text);
    }

    // A discovered skill is novel if its name and description don't substantially overlap an existing one.
    private static bool IsNovel(Skill candidate, IReadOnlyList<Skill> existing)
    {
        foreach (Skill skill in existing)
        {
            if (string.Equals(skill.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            HashSet<string> a = Tokenize($"{skill.Name} {skill.Description}");
            HashSet<string> b = Tokenize($"{candidate.Name} {candidate.Description}");
            if (a.Count > 0 && b.Count > 0)
            {
                int shared = a.Count(b.Contains);
                double overlap = (double)shared / Math.Min(a.Count, b.Count);
                if (overlap >= 0.6)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Skill? ParseSkill(string text)
    {
        Match match = Regex.Match(text, "<json>(.*?)</json>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string json = (match.Success ? match.Groups[1].Value : text)
            .Replace("```json", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("```", string.Empty, StringComparison.Ordinal)
            .Trim();

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? name = GetString(root, "name");
            string? description = GetString(root, "description");
            string? body = GetString(root, "body");

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            return new Skill(name.Trim(), description.Trim(), body.Trim());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string ExtractTag(string text, string tag, int max)
    {
        Match match = Regex.Match(text, $"<{tag}>(.*?)</{tag}>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string value = (match.Success ? match.Groups[1].Value : text)
            .Replace("```", string.Empty, StringComparison.Ordinal)
            .Trim();
        return value.Length > max ? value[..max] : value;
    }

    private static HashSet<string> Tokenize(string text)
    {
        HashSet<string> tokens = new(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+"))
        {
            if (raw.Length >= 3)
            {
                tokens.Add(raw);
            }
        }

        return tokens;
    }

    private static string TrimForPrompt(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
