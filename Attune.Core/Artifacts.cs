using System.Globalization;
using System.Text;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Attune.Core;

public static class Artifacts
{
    public static async Task WriteScoreboardAsync(string path, OptimizationResult result, CancellationToken cancellationToken = default)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Attune Scoreboard");
        builder.AppendLine();
        builder.AppendLine("## Candidate summary (training)");
        builder.AppendLine();
        builder.AppendLine("| Iteration | Score | Equivalence | F1 | Groundedness | Citation rate | Avg latency ms |");
        builder.AppendLine("|---:|---:|---:|---:|---:|---:|---:|");
        foreach (CandidateReport report in result.History)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"| {report.Iteration} | {report.Score:0.000} | {report.AverageEquivalence:0.000} | {report.AverageF1:0.000} | {report.AverageGroundedness:0.000} | {report.CitationRate:0.000} | {report.AverageLatencyMs:0} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Before / after (held-out validation)");
        builder.AppendLine();
        AppendDetails(builder, "Baseline (validation)", result.ValidationBaseline);
        AppendDetails(builder, "Optimized (validation)", result.ValidationBest);

        await File.WriteAllTextAsync(path, builder.ToString(), cancellationToken);
    }

    private static void AppendDetails(StringBuilder builder, string title, CandidateReport report)
    {
        builder.AppendLine($"### {title}");
        builder.AppendLine();
        builder.AppendLine($"Instruction: `{Escape(report.Overlay.Instructions ?? string.Empty)}`");
        builder.AppendLine();
        builder.AppendLine("| Example | Score | Equivalence | F1 | Groundedness | Cited | Latency ms | Answer |");
        builder.AppendLine("|---|---:|---:|---:|---:|---:|---:|---|");
        foreach (ExampleRun run in report.Examples)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"| {run.Example.Id} | {run.Score:0.000} | {CandidateReport.NumericMetric(run, EquivalenceEvaluator.EquivalenceMetricName):0.000} | {CandidateReport.NumericMetric(run, F1Evaluator.F1MetricName):0.000} | {CandidateReport.NumericMetric(run, GroundednessEvaluator.GroundednessMetricName):0.000} | {CandidateReport.BoolMetric(run, ConsoleSignalsEvaluator.CitationMetricName)} | {run.LatencyMilliseconds} | {Escape(run.Answer)} |");
        }
        builder.AppendLine();
    }

    private static string Escape(string value) => value.Replace("|", "\\|", StringComparison.Ordinal).Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);

    public static async Task WriteToolScoreboardAsync(string path, ToolOptimizationResult result, CancellationToken cancellationToken = default)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Attune Tool Scoreboard");
        builder.AppendLine();
        builder.AppendLine("## Candidate summary (training)");
        builder.AppendLine();
        builder.AppendLine("| Iteration | Score | Expected tool rate | Tool call accuracy | Task adherence | Avg latency ms |");
        builder.AppendLine("|---:|---:|---:|---:|---:|---:|");
        foreach (ToolCandidateReport report in result.History)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"| {report.Iteration} | {report.Score:0.000} | {report.ExpectedToolRate:0.000} | {report.ToolCallAccuracyRate:0.000} | {report.AverageTaskAdherence:0.000} | {report.AverageLatencyMs:0} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Before / after (held-out validation)");
        builder.AppendLine();
        AppendToolDetails(builder, "Baseline (validation)", result.ValidationBaseline);
        AppendToolDetails(builder, "Optimized (validation)", result.ValidationBest);

        await File.WriteAllTextAsync(path, builder.ToString(), cancellationToken);
    }

    private static void AppendToolDetails(StringBuilder builder, string title, ToolCandidateReport report)
    {
        builder.AppendLine($"### {title}");
        builder.AppendLine();
        if (report.Overlay.ToolDescriptions is { Count: > 0 } descriptions)
        {
            builder.AppendLine("Tool descriptions:");
            foreach (KeyValuePair<string, string> pair in descriptions)
            {
                builder.AppendLine($"- `{pair.Key}`: {Escape(pair.Value)}");
            }
        }
        else
        {
            builder.AppendLine("Tool descriptions: _(vague defaults)_");
        }

        builder.AppendLine();
        builder.AppendLine("| Example | Expected tool | Called tool | Score | Latency ms |");
        builder.AppendLine("|---|---|---|---:|---:|");
        foreach (ToolExampleRun run in report.Examples)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"| {run.Example.Id} | {run.Example.ExpectedTool} | {run.CalledTool} | {run.Score:0.000} | {run.LatencyMilliseconds} |");
        }

        builder.AppendLine();
    }

    // The ONE scoreboard for the all-in-one optimizer: training history + per-component mutations +
    // the separate model sweep + held-out before/after + the final overlay. Companion to the single
    // optimized.json (no per-target fragments).
    public static async Task WriteUnifiedScoreboardAsync(
        string path,
        FullOptimizationResult result,
        ModelSweepResult? modelSweep = null,
        UnifiedCandidateReport? finalValidation = null,
        CancellationToken cancellationToken = default)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# Attune Unified Scoreboard (mini-GEPA)");
        builder.AppendLine();
        builder.AppendLine("One overlay, one dataset, one multi-objective rubric. Composite is the weighted, renormalized headline; the objective columns are the trace-derived Pareto axes (answer quality, tool selection, skill activation, and tokens as the cost proxy).");
        builder.AppendLine();

        builder.AppendLine("## Candidate history (training)");
        builder.AppendLine();
        builder.AppendLine("| Iteration | Composite | Answer | Tool | Skill | Avg tokens |");
        builder.AppendLine("|---:|---:|---:|---:|---:|---:|");
        foreach (UnifiedCandidateReport report in result.History)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"| {report.Iteration} | {report.Score:0.000} | {report.AnswerScore:0.000} | {report.ToolScore:0.000} | {report.SkillScore:0.000} | {report.AverageTokens:0} |");
        }

        builder.AppendLine();
        builder.AppendLine("## Component mutations");
        builder.AppendLine();
        builder.AppendLine("| Iteration | Component | Move | Accepted | Before | After |");
        builder.AppendLine("|---:|---|---|:--:|---:|---:|");
        foreach (ComponentMutation mutation in result.Mutations)
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"| {mutation.Iteration} | `{mutation.ComponentKey}` | {mutation.Move} | {(mutation.Accepted ? "yes" : "no")} | {mutation.ScoreBefore:0.000} | {mutation.ScoreAfter:0.000} |");
        }

        if (modelSweep is not null)
        {
            builder.AppendLine();
            builder.AppendLine("## Model sweep (separate outer loop, training)");
            builder.AppendLine();
            builder.AppendLine("| Deployment | Composite | Avg tokens | Norm tokens | Objective | Winner |");
            builder.AppendLine("|---|---:|---:|---:|---:|:--:|");
            foreach (UnifiedModelCandidate candidate in modelSweep.Candidates.OrderByDescending(c => c.Objective))
            {
                string winner = ReferenceEquals(candidate, modelSweep.Winner) ? "yes" : string.Empty;
                builder.AppendLine(CultureInfo.InvariantCulture, $"| {candidate.Deployment} | {candidate.Composite:0.000} | {candidate.AverageTokens:0} | {candidate.NormalizedTokens:0.000} | {candidate.Objective:0.000} | {winner} |");
            }
        }

        builder.AppendLine();
        builder.AppendLine("## Before / after (held-out validation)");
        builder.AppendLine();
        AppendUnifiedDetails(builder, "Baseline (validation)", result.ValidationBaseline);
        AppendUnifiedDetails(builder, "Optimized (validation)", result.ValidationBest);
        if (finalValidation is not null)
        {
            AppendUnifiedDetails(builder, "Optimized + model sweep (validation)", finalValidation);
        }

        builder.AppendLine("## Final overlay");
        builder.AppendLine();
        AppendOverlay(builder, result.BestOverlay, modelSweep?.Winner.Deployment);

        await File.WriteAllTextAsync(path, builder.ToString(), cancellationToken);
    }

    private static void AppendUnifiedDetails(StringBuilder builder, string title, UnifiedCandidateReport report)
    {
        builder.AppendLine($"### {title}");
        builder.AppendLine();
        builder.AppendLine(CultureInfo.InvariantCulture, $"Composite **{report.Score:0.000}** - answer {report.AnswerScore:0.000}, tool {report.ToolScore:P0}, skill {report.SkillScore:P0}, avg tokens {report.AverageTokens:0}");
        builder.AppendLine();
        builder.AppendLine("| Task | Composite | Answer | Tool | Skill | Called | Answer text |");
        builder.AppendLine("|---|---:|---:|---:|---:|---|---|");
        foreach (UnifiedExampleRun run in report.Examples)
        {
            builder.AppendLine(CultureInfo.InvariantCulture,
                $"| {run.Example.Id} | {run.Composite:0.000} | {Objective(run, UnifiedObjectives.Answer)} | {Objective(run, UnifiedObjectives.Tool)} | {Objective(run, UnifiedObjectives.Skill)} | {run.CalledTool ?? "-"} | {Escape(TrimText(run.Answer, 160))} |");
        }

        builder.AppendLine();
    }

    private static void AppendOverlay(StringBuilder builder, ChatOptionsOverlay overlay, string? model)
    {
        builder.AppendLine(CultureInfo.InvariantCulture, $"Model: `{model ?? overlay.Model ?? "(default)"}`");
        builder.AppendLine();
        builder.AppendLine($"Instruction: `{Escape(overlay.Instructions ?? string.Empty)}`");
        builder.AppendLine();

        if (overlay.ToolDescriptions is { Count: > 0 } descriptions)
        {
            builder.AppendLine("Tool descriptions:");
            foreach (KeyValuePair<string, string> pair in descriptions)
            {
                builder.AppendLine($"- `{pair.Key}`: {Escape(pair.Value)}");
            }

            builder.AppendLine();
        }

        if (overlay.Skills is { Length: > 0 } skills)
        {
            builder.AppendLine("Skills:");
            foreach (Skill skill in skills)
            {
                builder.AppendLine($"- **{skill.Name}** - {Escape(skill.Description)}: {Escape(skill.Body)}");
            }

            builder.AppendLine();
        }
    }

    private static string Objective(UnifiedExampleRun run, string name) =>
        run.Objectives.TryGetValue(name, out double value) ? value.ToString("0.00", CultureInfo.InvariantCulture) : "-";

    private static string TrimText(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
