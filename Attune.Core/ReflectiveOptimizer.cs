using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Attune.Core;

public sealed record OptimizationResult(CandidateReport Baseline, CandidateReport Best, IReadOnlyList<CandidateReport> History);

public sealed class ReflectiveOptimizer(EvaluationHarness harness, IChatClient reflectorClient)
{
    public const string BaselineInstruction = "Answer the question briefly.";

    public async Task<OptimizationResult> OptimizeAsync(
        IReadOnlyList<ScenarioExample> examples,
        int iterations = 8,
        CancellationToken cancellationToken = default)
    {
        ChatOptionsOverlay current = new(BaselineInstruction);
        CandidateReport baseline = await harness.EvaluateAsync(0, current, examples, cancellationToken);
        CandidateReport best = baseline;
        List<CandidateReport> history = [baseline];

        PrintCandidate("baseline", baseline);

        for (int iteration = 1; iteration <= iterations; iteration++)
        {
            string improved = await ProposeInstructionAsync(best, iteration, cancellationToken);
            ChatOptionsOverlay candidate = new(improved, best.Overlay.ToolDescriptions, best.Overlay.EnabledTools, best.Overlay.ToolChoice);
            CandidateReport report = await harness.EvaluateAsync(iteration, candidate, examples, cancellationToken);
            history.Add(report);
            PrintCandidate($"candidate {iteration}", report);

            if (report.Score >= best.Score)
            {
                best = report;
            }
        }

        return new OptimizationResult(baseline, best, history);
    }

    private async Task<string> ProposeInstructionAsync(CandidateReport best, int iteration, CancellationToken cancellationToken)
    {
        string failures = string.Join("\n\n", best.Examples
            .OrderBy(e => e.Score)
            .Take(4)
            .Select(e => $$"""
            Example: {{e.Example.Id}}
            Question: {{e.Example.Question}}
            Reference: {{e.Example.ReferenceAnswer}}
            Answer: {{TrimForPrompt(e.Answer, 900)}}
            Score: {{e.Score:0.000}}
            Metrics and reasons: {{EvaluationHarness.MetricReasons(e.Metrics)}}
            """));

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You improve system instructions for a grounded question-answering chat client. Return only the replacement instruction inside <instructions>...</instructions>. Do not include explanations."),
            new(ChatRole.User, $$"""
            Current instruction:
            <instructions>{{best.Overlay.Instructions}}</instructions>

            Goal:
            Answer using only the supplied context, be concise, include the specific facts needed by the question, and include the literal citation marker [context]. Do not mention unsupported facts.

            Current evaluation failures or weak spots:
            {{failures}}

            Propose a better general-purpose system instruction for the next candidate. Keep it under 120 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(
            messages,
            new ChatOptions
            {
                Temperature = 0.0f,
                TopP = 1.0f,
                Seed = 5000 + iteration,
                MaxOutputTokens = 300,
                ResponseFormat = ChatResponseFormat.Text
            },
            cancellationToken);

        string instruction = ExtractInstruction(response.Text);
        return string.IsNullOrWhiteSpace(instruction) ? best.Overlay.Instructions ?? BaselineInstruction : instruction;
    }

    public static void PrintCandidate(string label, CandidateReport report)
    {
        Console.WriteLine($"\n== {label} | score={report.Score:0.000} f1={report.AverageF1:0.000} grounded={report.AverageGroundedness:0.000} cited={report.CitationRate:P0} latency_ms={report.AverageLatencyMs:0} ==");
        foreach (ExampleRun run in report.Examples)
        {
            Console.WriteLine($"{run.Example.Id,-18} score={run.Score:0.000} f1={CandidateReport.NumericMetric(run, Microsoft.Extensions.AI.Evaluation.NLP.F1Evaluator.F1MetricName):0.000} grounded={CandidateReport.NumericMetric(run, Microsoft.Extensions.AI.Evaluation.Quality.GroundednessEvaluator.GroundednessMetricName):0.0} cited={CandidateReport.BoolMetric(run, ConsoleSignalsEvaluator.CitationMetricName)} latency_ms={run.LatencyMilliseconds}");
        }
    }

    private static string ExtractInstruction(string text)
    {
        Match match = Regex.Match(text, "<instructions>(.*?)</instructions>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string value = match.Success ? match.Groups[1].Value : text;
        value = value.Replace("```", string.Empty, StringComparison.Ordinal).Trim();
        return value.Length > 1200 ? value[..1200] : value;
    }

    private static string TrimForPrompt(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
