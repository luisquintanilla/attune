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
}
