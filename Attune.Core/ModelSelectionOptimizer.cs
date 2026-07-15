using Microsoft.Extensions.AI;

namespace Attune.Core;

public sealed record ModelCandidateResult(
    string Deployment,
    CandidateReport Report,
    double Quality,
    double AverageTokens,
    double NormalizedTokens,
    double Objective);

public sealed record ModelSelectionResult(
    IReadOnlyList<ModelCandidateResult> Candidates,
    ModelCandidateResult Winner,
    ChatOptionsOverlay BestOverlay);

// Stage-4 optimizer over the Foundry "model_search_space" target. Holding the best
// instruction/tools/skills fixed, it evaluates each candidate deployment on the train split and
// picks the winner by a tunable quality-to-cost objective:  quality - lambda * normalizedTokens.
// Cost is TOKENS (Attune's cost proxy, no dollars); lambda trades quality against tokens
// (lambda = 0 -> pure quality). The full table is emitted so a user can apply their own token->$ map.
public sealed class ModelSelectionOptimizer(EvaluationHarness harness, double lambda = 0.0)
{
    public async Task<ModelSelectionResult> OptimizeAsync(
        ChatOptionsOverlay baseOverlay,
        IReadOnlyList<string> deployments,
        IReadOnlyList<ScenarioExample> trainExamples,
        CancellationToken cancellationToken = default)
    {
        List<string> candidates = [.. deployments
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        if (candidates.Count == 0)
        {
            throw new ArgumentException("At least one candidate deployment is required.", nameof(deployments));
        }

        List<(string Deployment, CandidateReport Report)> raw = [];
        foreach (string deployment in candidates)
        {
            ChatOptionsOverlay overlay = baseOverlay with { Model = deployment };
            CandidateReport report = await harness.EvaluateAsync(0, overlay, trainExamples, cancellationToken);
            raw.Add((deployment, report));
            Console.WriteLine($"model {deployment,-24} quality={report.Score:0.000} tokens={report.AverageTokens:0} equiv={report.AverageEquivalence:0.000} cited={report.CitationRate:P0} latency_ms={report.AverageLatencyMs:0}");
        }

        // Min-max normalize tokens across candidates so lambda is comparable regardless of absolute counts.
        double minTokens = raw.Min(r => r.Report.AverageTokens);
        double maxTokens = raw.Max(r => r.Report.AverageTokens);

        List<ModelCandidateResult> results = [.. raw.Select(r =>
        {
            double normalized = Normalize(r.Report.AverageTokens, minTokens, maxTokens);
            double objective = Objective(r.Report.Score, normalized, lambda);
            return new ModelCandidateResult(r.Deployment, r.Report, r.Report.Score, r.Report.AverageTokens, normalized, objective);
        })];

        // Winner: highest objective; ties break toward fewer tokens (cheaper), then quality.
        ModelCandidateResult winner = results
            .OrderByDescending(r => r.Objective)
            .ThenBy(r => r.AverageTokens)
            .ThenByDescending(r => r.Quality)
            .First();

        ChatOptionsOverlay bestOverlay = baseOverlay with { Model = winner.Deployment };
        return new ModelSelectionResult(results, winner, bestOverlay);
    }

    // Quality-to-cost objective: higher is better. lambda = 0 -> pure quality; larger lambda
    // penalizes token-heavy (costlier) models more.
    public static double Objective(double quality, double normalizedTokens, double lambda) =>
        quality - (lambda * normalizedTokens);

    // Min-max to [0,1]; when all candidates share the same token count there is nothing to trade off.
    public static double Normalize(double value, double min, double max) =>
        max - min <= 0 ? 0.0 : (value - min) / (max - min);

    public static void PrintTable(ModelSelectionResult result, double lambda)
    {
        Console.WriteLine($"\n== model selection (objective = quality - {lambda:0.###} * normalizedTokens) ==");
        Console.WriteLine($"{"deployment",-26} {"quality",8} {"tokens",8} {"norm_tok",9} {"objective",10}");
        foreach (ModelCandidateResult c in result.Candidates.OrderByDescending(c => c.Objective))
        {
            string marker = ReferenceEquals(c, result.Winner) ? "  <- winner" : string.Empty;
            Console.WriteLine($"{c.Deployment,-26} {c.Quality,8:0.000} {c.AverageTokens,8:0} {c.NormalizedTokens,9:0.000} {c.Objective,10:0.000}{marker}");
        }

        Console.WriteLine($"\nselected model: {result.Winner.Deployment} (quality={result.Winner.Quality:0.000}, tokens={result.Winner.AverageTokens:0})");
    }
}
