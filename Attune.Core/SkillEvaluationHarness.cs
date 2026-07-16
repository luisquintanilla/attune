using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Attune.Core;

// Carries the intended skill and the skills that actually activated (progressive disclosure) so
// ExpectedSkillEvaluator can score activation correctness without any model call.
public sealed class ExpectedSkillContext(string? expectedSkill, IReadOnlyList<string> activatedSkills)
    : EvaluationContext("ExpectedSkill", $"expected={expectedSkill ?? "(none)"} activated=[{string.Join(", ", activatedSkills)}]")
{
    public string? ExpectedSkill { get; } = expectedSkill;

    public IReadOnlyList<string> ActivatedSkills { get; } = activatedSkills;
}

// Deterministic check on progressive-disclosure activation, with a symmetric failure surface so the
// axis is optimizer-movable (the reflector tunes skilldesc:<name>):
//   expected == null  -> Unknown (discovery target; never penalizes).
//   expected == "none"-> abstain sentinel: pass iff NO skill fired (skill-side BFCL irrelevance).
//   expected == X     -> pass iff X fired AND no unexpected skill fired (penalizes over-activation).
public sealed class ExpectedSkillEvaluator : IEvaluator
{
    public const string ActivatedMetricName = "ExpectedSkillActivated";

    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [ActivatedMetricName];

    public ValueTask<EvaluationResult> EvaluateAsync(
        IEnumerable<ChatMessage> messages,
        ChatResponse modelResponse,
        ChatConfiguration? chatConfiguration = null,
        IEnumerable<EvaluationContext>? additionalContext = null,
        CancellationToken cancellationToken = default)
    {
        ExpectedSkillContext? context = additionalContext?.OfType<ExpectedSkillContext>().FirstOrDefault();
        string? expected = context?.ExpectedSkill;

        if (string.IsNullOrWhiteSpace(expected))
        {
            var unknown = new BooleanMetric(ActivatedMetricName, value: null, reason: "No skill was expected for this task (discovery target).")
            {
                Interpretation = new EvaluationMetricInterpretation(EvaluationRating.Unknown, failed: false, reason: "Activation not applicable.")
            };

            return ValueTask.FromResult(new EvaluationResult(unknown));
        }

        IReadOnlyList<string> activated = context!.ActivatedSkills;
        bool expectsNone = string.Equals(expected, "none", StringComparison.OrdinalIgnoreCase);

        bool ok;
        string reason;
        if (expectsNone)
        {
            ok = activated.Count == 0;
            reason = ok
                ? "Correctly activated no skill (none applied)."
                : $"No skill applied, but activated [{string.Join(", ", activated)}].";
        }
        else
        {
            bool fired = activated.Contains(expected, StringComparer.OrdinalIgnoreCase);
            string[] extra = [.. activated.Where(s => !string.Equals(s, expected, StringComparison.OrdinalIgnoreCase))];
            ok = fired && extra.Length == 0;
            reason = ok
                ? $"Only the expected skill '{expected}' activated."
                : !fired
                    ? $"The expected skill '{expected}' did not activate."
                    : $"Expected only '{expected}', but also activated [{string.Join(", ", extra)}].";
        }

        var metric = new BooleanMetric(ActivatedMetricName, ok, reason)
        {
            Interpretation = new EvaluationMetricInterpretation(
                ok ? EvaluationRating.Good : EvaluationRating.Poor,
                failed: !ok,
                reason: expectsNone
                    ? (ok ? "Correctly abstained." : "A skill fired when none applied.")
                    : (ok ? "Exactly the expected skill fired." : "Wrong, missing, or over-activated skill."))
        };

        return ValueTask.FromResult(new EvaluationResult(metric));
    }
}

public sealed record SkillExampleRun(
    SkillScenarioExample Example,
    string Answer,
    IReadOnlyList<string> ActivatedSkills,
    long LatencyMilliseconds,
    EvaluationResult Metrics,
    double Score);

public sealed record SkillCandidateReport(
    int Iteration,
    ChatOptionsOverlay Overlay,
    IReadOnlyList<SkillExampleRun> Examples,
    double Score)
{
    public double AverageEquivalence => AverageNumeric(EquivalenceEvaluator.EquivalenceMetricName);
    public double AverageF1 => AverageNumeric(F1Evaluator.F1MetricName);
    public double AverageGroundedness => AverageNumeric(GroundednessEvaluator.GroundednessMetricName);
    public double CitationRate => Examples.Count == 0 ? 0 : Examples.Average(e => CandidateReport.BoolMetric(ToRun(e), ConsoleSignalsEvaluator.CitationMetricName) ? 1.0 : 0.0);
    public double AverageTokens => AverageNumeric(ConsoleSignalsEvaluator.TokensMetricName);

    // Activation rate is measured only over items that name an expected skill (discovery items are excluded).
    public double ExpectedSkillActivationRate
    {
        get
        {
            SkillExampleRun[] expecting = [.. Examples.Where(e => e.Example.ExpectsSkill)];
            return expecting.Length == 0 ? 0 : expecting.Average(e =>
                e.Metrics.TryGet(ExpectedSkillEvaluator.ActivatedMetricName, out BooleanMetric? m) && m.Value == true ? 1.0 : 0.0);
        }
    }

    private double AverageNumeric(string metricName) =>
        Examples.Count == 0 ? 0 : Examples.Average(e => CandidateReport.NumericMetric(ToRun(e), metricName));

    // CandidateReport's static metric helpers take an ExampleRun; adapt without re-running anything.
    private static ExampleRun ToRun(SkillExampleRun run) =>
        new(new ScenarioExample(run.Example.Id, run.Example.Question, run.Example.GroundingContext, run.Example.ReferenceAnswer), run.Answer, run.LatencyMilliseconds, run.Metrics, run.Score);
}

// Stage-3 harness: evaluates a skill set with progressive disclosure. It reuses the Stage-1 quality
// evaluators (F1 + Equivalence + Groundedness guardrail + citation/latency/tokens) and adds a
// deterministic ExpectedSkillEvaluator. The effective instruction is composed per task by the
// SkillComposer, so only the matching skills' bodies are injected.
public sealed class SkillEvaluationHarness
{
    private readonly CompositeEvaluator _evaluator = new(
        new F1Evaluator(),
        new EquivalenceEvaluator(),
        new ConsoleSignalsEvaluator(),
        new GroundednessEvaluator(),
        new ExpectedSkillEvaluator());

    private readonly SystemClientPool _systemClients;
    private readonly ChatConfiguration _judgeConfiguration;
    private readonly SkillComposer _composer;

    public SkillEvaluationHarness(SystemClientPool systemClients, IChatClient judgeClient, SkillComposer composer)
    {
        _systemClients = systemClients;
        _judgeConfiguration = new ChatConfiguration(judgeClient);
        _composer = composer;
    }

    // Convenience for the single-deployment path.
    public SkillEvaluationHarness(IChatClient systemClient, IChatClient judgeClient, SkillComposer composer)
        : this(SystemClientPool.Single(systemClient), judgeClient, composer)
    {
    }

    public async Task<SkillCandidateReport> EvaluateAsync(
        int iteration,
        ChatOptionsOverlay overlay,
        IReadOnlyList<SkillScenarioExample> examples,
        CancellationToken cancellationToken = default)
    {
        IChatClient systemClient = _systemClients.Get(overlay.Model);
        List<SkillExampleRun> runs = [];

        foreach (SkillScenarioExample example in examples)
        {
            // Progressive disclosure: compose the instruction for THIS task; only matching bodies inject.
            SkillComposition composition = _composer.Compose(overlay.Instructions, overlay.Skills, example.Question);
            ChatOptions options = (overlay with { Instructions = composition.Instructions }).ToChatOptions();

            List<ChatMessage> messages =
            [
                new ChatMessage(ChatRole.User, $$"""
                Context:
                {{example.GroundingContext}}

                Question:
                {{example.Question}}
                """)
            ];

            Stopwatch stopwatch = Stopwatch.StartNew();
            ChatResponse response = await systemClient.GetResponseAsync(messages, options, cancellationToken);
            stopwatch.Stop();

            EvaluationResult metrics = await _evaluator.EvaluateAsync(
                messages,
                response,
                _judgeConfiguration,
                [
                    new F1EvaluatorContext(example.ReferenceAnswer),
                    new EquivalenceEvaluatorContext(example.ReferenceAnswer),
                    new GroundednessEvaluatorContext(example.GroundingContext),
                    new RuntimeEvaluationContext(
                        stopwatch.ElapsedMilliseconds,
                        response.Usage?.InputTokenCount,
                        response.Usage?.OutputTokenCount,
                        response.Usage?.TotalTokenCount),
                    new ExpectedSkillContext(example.ExpectedSkill, composition.ActivatedSkills)
                ],
                cancellationToken);

            double score = Score(metrics, example.ExpectsSkill);
            runs.Add(new SkillExampleRun(example, response.Text.Trim(), composition.ActivatedSkills, stopwatch.ElapsedMilliseconds, metrics, score));
        }

        double aggregate = runs.Count == 0 ? 0 : runs.Average(r => r.Score);
        return new SkillCandidateReport(iteration, overlay, runs, aggregate);
    }

    // Quality reuses Stage-1's composite; items that name an expected skill blend in an activation term
    // so progressive-disclosure misses are penalized. Discovery items (no expected skill) score on pure
    // quality, so a genuinely helpful discovered skill shows up as a quality lift.
    public static double Score(EvaluationResult metrics, bool expectsSkill)
    {
        double quality = EvaluationHarness.Score(metrics);
        if (!expectsSkill)
        {
            return quality;
        }

        bool activated = metrics.TryGet(ExpectedSkillEvaluator.ActivatedMetricName, out BooleanMetric? m) && m.Value == true;
        return (0.85 * quality) + (0.15 * (activated ? 1.0 : 0.0));
    }

    public static void PrintCandidate(string label, SkillCandidateReport report)
    {
        Console.WriteLine($"\n== {label} | score={report.Score:0.000} equiv={report.AverageEquivalence:0.000} f1={report.AverageF1:0.000} grounded={report.AverageGroundedness:0.000} cited={report.CitationRate:P0} skill_fired={report.ExpectedSkillActivationRate:P0} tokens={report.AverageTokens:0} ==");
        foreach (SkillExampleRun run in report.Examples)
        {
            string activated = run.ActivatedSkills.Count == 0 ? "(none)" : string.Join("+", run.ActivatedSkills);
            Console.WriteLine($"{run.Example.Id,-16} score={run.Score:0.000} equiv={CandidateReport.NumericMetric(ToRun(run), EquivalenceEvaluator.EquivalenceMetricName):0.0} f1={CandidateReport.NumericMetric(ToRun(run), F1Evaluator.F1MetricName):0.000} cited={CandidateReport.BoolMetric(ToRun(run), ConsoleSignalsEvaluator.CitationMetricName)} activated={activated}");
        }
    }

    private static ExampleRun ToRun(SkillExampleRun run) =>
        new(new ScenarioExample(run.Example.Id, run.Example.Question, run.Example.GroundingContext, run.Example.ReferenceAnswer), run.Answer, run.LatencyMilliseconds, run.Metrics, run.Score);
}
