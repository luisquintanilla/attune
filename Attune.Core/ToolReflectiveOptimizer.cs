using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Attune.Core;

public sealed record ToolOptimizationResult(
    ToolCandidateReport Baseline,
    ToolCandidateReport Best,
    IReadOnlyList<ToolCandidateReport> History,
    ToolCandidateReport ValidationBaseline,
    ToolCandidateReport ValidationBest);

public sealed class ToolReflectiveOptimizer(
    ToolEvaluationHarness harness,
    IChatClient reflectorClient,
    ToolRegistry registry,
    string fixedInstruction)
{
    public async Task<ToolOptimizationResult> OptimizeAsync(
        IReadOnlyList<ToolScenarioExample> trainExamples,
        IReadOnlyList<ToolScenarioExample> validationExamples,
        int iterations = 6,
        CancellationToken cancellationToken = default)
    {
        // Baseline: all tools exposed, vague default descriptions, auto tool-choice, fixed instruction.
        ChatOptionsOverlay baselineOverlay = new(
            Instructions: fixedInstruction,
            ToolDescriptions: null,
            EnabledTools: [.. registry.AllToolNames],
            ToolChoice: "auto");

        ChatOptionsOverlay current = baselineOverlay;
        ToolCandidateReport baseline = await harness.EvaluateAsync(0, current, trainExamples, cancellationToken);
        ToolCandidateReport best = baseline;
        List<ToolCandidateReport> history = [baseline];

        ToolEvaluationHarness.PrintCandidate("tool baseline (train)", baseline);

        for (int iteration = 1; iteration <= iterations; iteration++)
        {
            Dictionary<string, string> improved = await ProposeDescriptionsAsync(best, iteration, cancellationToken);
            ChatOptionsOverlay candidate = current with { ToolDescriptions = improved };
            ToolCandidateReport report = await harness.EvaluateAsync(iteration, candidate, trainExamples, cancellationToken);
            history.Add(report);
            ToolEvaluationHarness.PrintCandidate($"tool candidate {iteration} (train)", report);

            // Strict improvement: keep the earliest winner on ties to avoid churn from judge noise.
            if (report.Score > best.Score)
            {
                best = report;
                current = candidate;
            }
        }

        // Held-out validation on tool scenarios the optimizer never saw.
        ToolCandidateReport validationBaseline = await harness.EvaluateAsync(0, baselineOverlay, validationExamples, cancellationToken);
        ToolCandidateReport validationBest = await harness.EvaluateAsync(best.Iteration, best.Overlay, validationExamples, cancellationToken);
        ToolEvaluationHarness.PrintCandidate("tool baseline (validation)", validationBaseline);
        ToolEvaluationHarness.PrintCandidate("tool best (validation)", validationBest);

        return new ToolOptimizationResult(baseline, best, history, validationBaseline, validationBest);
    }

    private async Task<Dictionary<string, string>> ProposeDescriptionsAsync(
        ToolCandidateReport best,
        int iteration,
        CancellationToken cancellationToken)
    {
        string failures = string.Join("\n\n", best.Examples
            .OrderBy(e => e.Score)
            .Take(4)
            .Select(e => $$"""
            Question: {{e.Example.Question}}
            Expected tool: {{e.Example.ExpectedTool}}
            Called tool: {{e.CalledTool}}
            Score: {{e.Score:0.000}}
            Reasons: {{EvaluationHarness.MetricReasons(e.Metrics)}}
            """));

        string toolNames = string.Join(", ", registry.AllToolNames);

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You improve tool descriptions so a chat model selects the RIGHT tool and extracts correct parameters. Return ONLY a JSON object mapping each tool name to an improved one-sentence description, inside <json>...</json>. No prose, no code fences."),
            new(ChatRole.User, $$"""
            Tools: {{toolNames}}

            Current evaluation failures or weak spots:
            {{failures}}

            Return improved, specific descriptions for ALL tools as a JSON object of tool name to description.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(
            messages,
            new ChatOptions
            {
                Temperature = 0.0f,
                TopP = 1.0f,
                Seed = 7000 + iteration,
                MaxOutputTokens = 400,
                ResponseFormat = ChatResponseFormat.Text
            },
            cancellationToken);

        return ParseDescriptions(response.Text, registry, best.Overlay.ToolDescriptions);
    }

    private static Dictionary<string, string> ParseDescriptions(
        string text,
        ToolRegistry registry,
        Dictionary<string, string>? fallback)
    {
        Match match = Regex.Match(text, "<json>(.*?)</json>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string json = (match.Success ? match.Groups[1].Value : text)
            .Replace("```json", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("```", string.Empty, StringComparison.Ordinal)
            .Trim();

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                Dictionary<string, string> filtered = new(StringComparer.OrdinalIgnoreCase);
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    string? value = property.Value.GetString();
                    if (registry.AllToolNames.Contains(property.Name) && !string.IsNullOrWhiteSpace(value))
                    {
                        filtered[property.Name] = value;
                    }
                }

                if (filtered.Count > 0)
                {
                    return filtered;
                }
            }
        }
        catch (JsonException)
        {
            // Fall through to the previous best descriptions.
        }

        return fallback ?? [];
    }
}
