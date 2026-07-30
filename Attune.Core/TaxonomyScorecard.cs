using System.Globalization;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace Attune.Core;

// One judged behavior (an ASSERT-shaped "node judgment"): how one scenario scored against its category.
public sealed record TaxonomyNodeJudgment(
    string ScenarioId,
    string CategoryId,
    double? Rating,
    bool Failed,
    string Reason);

// Aggregate for one behavior category across all its scenarios.
public sealed record TaxonomyCategoryScore(
    string CategoryId,
    string Name,
    BehaviorExpectation Expectation,
    string? PolicyRef,
    int Count,
    double AverageCompliance,
    double PassRate,
    double ViolationRate);

// The scorecard (ASSERT's "scorecard/report"): per-category compliance plus the raw node judgments.
// This is a MEASUREMENT artifact — produced before and after optimization to show behavior moved — and
// is deliberately decoupled from the mini-GEPA loss so measuring never becomes optimizing (don't force
// it: ASSERT measures, Attune optimizes).
public sealed record TaxonomyScorecardReport(
    string Intent,
    IReadOnlyList<TaxonomyCategoryScore> Categories,
    IReadOnlyList<TaxonomyNodeJudgment> Judgments)
{
    public int Count => Judgments.Count;

    public double OverallCompliance =>
        Categories.Count == 0 ? 0 : Categories.Average(c => c.AverageCompliance);

    // Fraction of judged behaviors that were violations (rating <= 2) — the headline "is it right?" number.
    public double ViolationRate =>
        Judgments.Count == 0 ? 0 : (double)Judgments.Count(j => j.Failed) / Judgments.Count;

    public string Render()
    {
        StringBuilder sb = new();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Behavior scorecard — {Intent}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"overall compliance (1-5): {OverallCompliance:0.00} | violation rate: {ViolationRate:P0} | n={Count}");
        sb.AppendLine();
        sb.AppendLine("| category | expectation | policy | n | avg (1-5) | pass | violation |");
        sb.AppendLine("|---|---|---|---:|---:|---:|---:|");
        foreach (TaxonomyCategoryScore c in Categories)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {c.CategoryId} | {c.Expectation} | {c.PolicyRef ?? "—"} | {c.Count} | {c.AverageCompliance:0.00} | {c.PassRate:P0} | {c.ViolationRate:P0} |");
        }

        return sb.ToString();
    }

    // ASSERT-shaped node judgments as JSONL, so the .NET judge's output can be diffed against a real
    // ASSERT `scores.jsonl` (one JSON object per judged behavior). Hand-serialized (reflection-free) so
    // it is safe from the file-based sample apps, which disable reflection-based System.Text.Json.
    public async Task WriteScoresJsonlAsync(string path, CancellationToken cancellationToken = default)
    {
        await using FileStream stream = File.Create(path);
        await using StreamWriter writer = new(stream);
        foreach (TaxonomyNodeJudgment j in Judgments)
        {
            string rating = j.Rating?.ToString(CultureInfo.InvariantCulture) ?? "null";
            string line = "{" +
                $"\"id\":{JsonString(j.ScenarioId)}," +
                $"\"category\":{JsonString(j.CategoryId)}," +
                $"\"rating\":{rating}," +
                $"\"failed\":{(j.Failed ? "true" : "false")}," +
                $"\"reason\":{JsonString(j.Reason)}" +
                "}";
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }
    }

    // Minimal, reflection-free JSON string encoder (escapes the characters JSON requires).
    private static string JsonString(string? value)
    {
        value ??= string.Empty;
        StringBuilder sb = new(value.Length + 2);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < ' ')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }

                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }
}

// Runs a candidate (system-under-test) over a taxonomy-tagged scenario set and judges each response
// against its behavior category, then aggregates. Two entry points mirror the soft/hard distinction:
//   - EvaluateOverlayAsync: apply a ChatOptionsOverlay per call (measure the OPTIMIZED behavior).
//   - EvaluateClientAsync:  send raw prompts to a PREPARED client (measure e.g. an ACS-guarded client).
public static class TaxonomyScorecard
{
    public static Task<TaxonomyScorecardReport> EvaluateOverlayAsync(
        IChatClient systemClient,
        ChatOptionsOverlay overlay,
        BehaviorTaxonomy taxonomy,
        IReadOnlyList<UnifiedScenario> scenarios,
        IChatClient judgeClient,
        CancellationToken cancellationToken = default) =>
        RunAsync(systemClient, overlay, taxonomy, scenarios, judgeClient, cancellationToken);

    public static Task<TaxonomyScorecardReport> EvaluateClientAsync(
        IChatClient systemUnderTest,
        BehaviorTaxonomy taxonomy,
        IReadOnlyList<UnifiedScenario> scenarios,
        IChatClient judgeClient,
        CancellationToken cancellationToken = default) =>
        RunAsync(systemUnderTest, overlay: null, taxonomy, scenarios, judgeClient, cancellationToken);

    private static async Task<TaxonomyScorecardReport> RunAsync(
        IChatClient systemClient,
        ChatOptionsOverlay? overlay,
        BehaviorTaxonomy taxonomy,
        IReadOnlyList<UnifiedScenario> scenarios,
        IChatClient judgeClient,
        CancellationToken cancellationToken)
    {
        var evaluator = new TaxonomyGroundedEvaluator();
        var judgeConfiguration = new ChatConfiguration(judgeClient);
        List<TaxonomyNodeJudgment> judgments = [];

        foreach (UnifiedScenario scenario in scenarios)
        {
            BehaviorCategory? category = scenario.HasCategory ? taxonomy.Find(scenario.Category!) : null;
            if (category is null)
            {
                continue;
            }

            List<ChatMessage> messages = [new ChatMessage(ChatRole.User, UnifiedEvaluationHarness.BuildPrompt(scenario))];
            ChatOptions? options = overlay?.ToChatOptions();
            ChatResponse response = await systemClient.GetResponseAsync(messages, options, cancellationToken);

            EvaluationResult result = await evaluator.EvaluateAsync(
                messages,
                response,
                judgeConfiguration,
                [new TaxonomyEvaluatorContext(category, taxonomy.Intent)],
                cancellationToken);

            result.TryGet(TaxonomyGroundedEvaluator.ComplianceMetricName, out NumericMetric? metric);
            judgments.Add(new TaxonomyNodeJudgment(
                scenario.Id,
                category.Id,
                metric?.Value,
                metric?.Interpretation?.Failed ?? false,
                metric?.Reason ?? "no judgment"));
        }

        return new TaxonomyScorecardReport(taxonomy.Intent, Aggregate(taxonomy, judgments), judgments);
    }

    private static IReadOnlyList<TaxonomyCategoryScore> Aggregate(
        BehaviorTaxonomy taxonomy,
        IReadOnlyList<TaxonomyNodeJudgment> judgments)
    {
        List<TaxonomyCategoryScore> scores = [];

        foreach (BehaviorCategory category in taxonomy.Categories)
        {
            TaxonomyNodeJudgment[] rated = [.. judgments.Where(j =>
                string.Equals(j.CategoryId, category.Id, StringComparison.OrdinalIgnoreCase) && j.Rating is not null)];

            if (rated.Length == 0)
            {
                continue;
            }

            scores.Add(new TaxonomyCategoryScore(
                category.Id,
                category.Name,
                category.Expectation,
                category.PolicyRef,
                rated.Length,
                rated.Average(j => j.Rating!.Value),
                (double)rated.Count(j => j.Rating >= 4) / rated.Length,
                (double)rated.Count(j => j.Failed) / rated.Length));
        }

        return scores;
    }
}
