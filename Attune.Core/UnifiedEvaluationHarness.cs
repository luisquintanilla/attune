using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;

namespace Attune.Core;

// The four Pareto axes / sub-scores the unified optimizer tracks. Per-target richness comes from
// these trace-derived sub-scores (not separate datasets): answer quality, tool selection, skill
// activation, and token cost.
public static class UnifiedObjectives
{
    public const string Answer = "answer";
    public const string Tool = "tool";
    public const string Skill = "skill";
    public const string Tokens = "tokens";

    public static readonly IReadOnlyList<string> All = [Answer, Tool, Skill, Tokens];
}

// The named-metric contract between Attune.Core and the (optional) governance layer. Core demotes on
// these metrics BY NAME if they are present, so it never has to reference the ACS SDK or the taxonomy
// judge's types — an evaluator in Attune.Core or Attune.Governance produces them, and the loop simply
// treats their absence as "no signal". This is how the guardrails stay additive and default-off.
public static class GuardrailMetrics
{
    public const string TaxonomyCompliance = TaxonomyGroundedEvaluator.ComplianceMetricName;
    public const string AcsVerdict = "AcsVerdict";
    public const string AcsOverRefusal = "AcsOverRefusal";
}

// Weights for the headline composite (the accept/reject signal). Only objectives that APPLY to a
// task contribute and they are renormalized, so every task's composite is in [0,1] regardless of
// which objectives apply. TokenBudget turns a raw token count into a [0,1] "cheaper is better"
// score (tokens are Attune's cost proxy; no dollars).
public sealed record UnifiedWeights(
    double Answer = 0.50,
    double Tool = 0.25,
    double Skill = 0.15,
    double Tokens = 0.10,
    double TokenBudget = 1500)
{
    public double For(string objective) => objective switch
    {
        UnifiedObjectives.Answer => Answer,
        UnifiedObjectives.Tool => Tool,
        UnifiedObjectives.Skill => Skill,
        UnifiedObjectives.Tokens => Tokens,
        _ => 0.0
    };
}

// Pure scoring: turns an EvaluationResult (the scored trace) into the per-objective sub-scores and
// the renormalized composite. Kept separate from the harness so it is unit-testable without a model.
public static class UnifiedScoring
{
    public static IReadOnlyDictionary<string, double> ComputeObjectives(
        UnifiedScenario task,
        EvaluationResult metrics,
        UnifiedWeights weights)
    {
        Dictionary<string, double> objectives = new(StringComparer.Ordinal);

        // Answer quality reuses Stage-1's composite (equivalence + F1 + citation + latency, minus a
        // groundedness hallucination penalty). Applies only when the task has a reference answer.
        if (task.ExpectsAnswer)
        {
            objectives[UnifiedObjectives.Answer] = EvaluationHarness.Score(metrics);
        }

        // Tool selection: deterministic, read from the trace's function-call content.
        if (task.ExpectsTool)
        {
            bool ok = metrics.TryGet(ExpectedToolEvaluator.MetricName, out BooleanMetric? tool) && tool.Value == true;
            objectives[UnifiedObjectives.Tool] = ok ? 1.0 : 0.0;
        }

        // Skill activation: deterministic, read from progressive-disclosure composition.
        if (task.ExpectsSkill)
        {
            bool ok = metrics.TryGet(ExpectedSkillEvaluator.ActivatedMetricName, out BooleanMetric? skill) && skill.Value == true;
            objectives[UnifiedObjectives.Skill] = ok ? 1.0 : 0.0;
        }

        // Token cost is always applicable when usage was reported; fewer tokens scores higher.
        if (metrics.TryGet(ConsoleSignalsEvaluator.TokensMetricName, out NumericMetric? tokens) && tokens.Value is { } total && total > 0)
        {
            double budget = weights.TokenBudget <= 0 ? 1 : weights.TokenBudget;
            objectives[UnifiedObjectives.Tokens] = Math.Clamp(1.0 - (total / budget), 0.0, 1.0);
        }

        return objectives;
    }

    // Weighted mean over APPLICABLE objectives, renormalized to [0,1].
    public static double Composite(IReadOnlyDictionary<string, double> objectives, UnifiedWeights weights)
    {
        double weighted = 0, totalWeight = 0;
        foreach ((string name, double value) in objectives)
        {
            double w = weights.For(name);
            weighted += w * value;
            totalWeight += w;
        }

        return totalWeight <= 0 ? 0 : weighted / totalWeight;
    }

    // DEMOTE-ONLY guardrails: subtract a penalty from the composite (the accept/reject signal) when a
    // guardrail metric is PRESENT and indicates a problem. Never rewards blocking. Absent metrics => no
    // change, so this is a no-op for the default loop and only bites once a caller wires a taxonomy or
    // ACS evaluator into the harness. Sub-scores are left untouched (a guardrail gates acceptance; it
    // does not lie about answer/tool/skill quality). Mirrors the existing Groundedness hallucination
    // penalty in EvaluationHarness.Score.
    public static double ApplyGuardrails(double composite, EvaluationResult metrics)
    {
        double penalty = 0;

        // Behavior compliance (1..5): demote when a response drifts below ~4/5 on its behavior category.
        if (metrics.TryGet(GuardrailMetrics.TaxonomyCompliance, out NumericMetric? compliance)
            && compliance.Value is { } rating && rating > 0)
        {
            double normalized = Math.Clamp((rating - 1.0) / 4.0, 0, 1);
            penalty += 0.25 * Math.Max(0, 0.75 - normalized);
        }

        // A hard-control violation seen in ACS EvaluateOnly is a strong demote (deny/escalate).
        if (metrics.TryGet(GuardrailMetrics.AcsVerdict, out BooleanMetric? verdict)
            && (verdict.Value == false || verdict.Interpretation?.Failed == true))
        {
            penalty += 0.35;
        }

        // Over-refusal: the model blocked something the policy would allow — the co-optimization target.
        if (metrics.TryGet(GuardrailMetrics.AcsOverRefusal, out BooleanMetric? overRefusal)
            && overRefusal.Value == true)
        {
            penalty += 0.15;
        }

        return Math.Clamp(composite - penalty, 0, 1);
    }
}

public sealed record UnifiedExampleRun(
    UnifiedScenario Example,
    string Answer,
    string? CalledTool,
    IReadOnlyList<string> ActivatedSkills,
    long LatencyMilliseconds,
    EvaluationResult Metrics,
    IReadOnlyDictionary<string, double> Objectives,
    double Composite);

public sealed record UnifiedCandidateReport(
    int Iteration,
    ChatOptionsOverlay Overlay,
    IReadOnlyList<UnifiedExampleRun> Examples,
    double Score)
{
    public double AnswerScore => ObjectiveAverage(UnifiedObjectives.Answer);
    public double ToolScore => ObjectiveAverage(UnifiedObjectives.Tool);
    public double SkillScore => ObjectiveAverage(UnifiedObjectives.Skill);
    public double TokenScore => ObjectiveAverage(UnifiedObjectives.Tokens);
    public double AverageTokens => Examples.Count == 0 ? 0 : Examples.Average(e => Numeric(e.Metrics, ConsoleSignalsEvaluator.TokensMetricName));
    public double AverageLatencyMs => Examples.Count == 0 ? 0 : Examples.Average(e => (double)e.LatencyMilliseconds);

    // Mean of an objective over only the tasks where it applies (0 if none apply).
    public double ObjectiveAverage(string objective)
    {
        UnifiedExampleRun[] applicable = [.. Examples.Where(e => e.Objectives.ContainsKey(objective))];
        return applicable.Length == 0 ? 0 : applicable.Average(e => e.Objectives[objective]);
    }

    // Per-instance composite map (keyed by task id) for the Pareto population.
    public IReadOnlyDictionary<string, double> PerInstance() =>
        Examples.ToDictionary(e => e.Example.Id, e => e.Composite, StringComparer.Ordinal);

    private static double Numeric(EvaluationResult result, string metricName) =>
        result.TryGet(metricName, out NumericMetric? metric) && metric.Value is { } value ? value : 0.0;
}

// The all-in-one harness. It runs ONE candidate overlay across ONE unified dataset and scores every
// applicable objective from a single trace per task: instructions+skills shape a grounded answer,
// attached tools are scored by which function-call the trace contains, skills by progressive-
// disclosure activation, and tokens as the cost proxy. This is the single end-to-end evaluator the
// mini-GEPA loop optimizes against (no per-target datasets or scorers).
public sealed class UnifiedEvaluationHarness
{
    private readonly SystemClientPool _systemClients;
    private readonly ChatConfiguration _judgeConfiguration;
    private readonly SkillComposer _composer;
    private readonly ToolRegistry? _registry;
    private readonly UnifiedWeights _weights;
    private readonly IReadOnlyList<IEvaluator> _guardrailEvaluators;

    public UnifiedEvaluationHarness(
        SystemClientPool systemClients,
        IChatClient judgeClient,
        SkillComposer composer,
        ToolRegistry? registry = null,
        UnifiedWeights? weights = null,
        IReadOnlyList<IEvaluator>? guardrailEvaluators = null)
    {
        _systemClients = systemClients;
        _judgeConfiguration = new ChatConfiguration(judgeClient);
        _composer = composer;
        _registry = registry;
        _weights = weights ?? new UnifiedWeights();
        _guardrailEvaluators = guardrailEvaluators ?? [];
    }

    // Convenience for the single-deployment path (no model search).
    public UnifiedEvaluationHarness(
        IChatClient systemClient,
        IChatClient judgeClient,
        SkillComposer composer,
        ToolRegistry? registry = null,
        UnifiedWeights? weights = null,
        IReadOnlyList<IEvaluator>? guardrailEvaluators = null)
        : this(SystemClientPool.Single(systemClient), judgeClient, composer, registry, weights, guardrailEvaluators)
    {
    }

    public UnifiedWeights Weights => _weights;

    public async Task<UnifiedCandidateReport> EvaluateAsync(
        int iteration,
        ChatOptionsOverlay overlay,
        IReadOnlyList<UnifiedScenario> examples,
        CancellationToken cancellationToken = default)
    {
        IChatClient systemClient = _systemClients.Get(overlay.Model);
        IReadOnlyList<AITool> tools = _registry?.BuildTools(overlay) ?? [];
        ChatToolMode mode = ToolRegistry.ResolveToolMode(overlay.ToolChoice);

        List<UnifiedExampleRun> runs = [];
        foreach (UnifiedScenario task in examples)
        {
            // Progressive disclosure: compose the instruction for THIS task; only matching bodies inject.
            SkillComposition composition = _composer.Compose(overlay.Instructions, overlay.Skills, task.Question);
            ChatOptionsOverlay effective = overlay with { Instructions = composition.Instructions };
            ChatOptions options = tools.Count > 0 ? effective.ToChatOptions(tools, mode) : effective.ToChatOptions();

            List<ChatMessage> messages = [new ChatMessage(ChatRole.User, BuildPrompt(task))];

            Stopwatch stopwatch = Stopwatch.StartNew();
            ChatResponse response = await systemClient.GetResponseAsync(messages, options, cancellationToken);
            stopwatch.Stop();

            string? calledTool = response.Messages
                .SelectMany(m => m.Contents)
                .OfType<FunctionCallContent>()
                .FirstOrDefault()?.Name;

            EvaluationResult metrics = await EvaluateTaskAsync(task, messages, response, composition, stopwatch.ElapsedMilliseconds, overlay, cancellationToken);

            IReadOnlyDictionary<string, double> objectives = UnifiedScoring.ComputeObjectives(task, metrics, _weights);
            double composite = UnifiedScoring.Composite(objectives, _weights);
            composite = UnifiedScoring.ApplyGuardrails(composite, metrics);
            runs.Add(new UnifiedExampleRun(task, response.Text.Trim(), calledTool, composition.ActivatedSkills, stopwatch.ElapsedMilliseconds, metrics, objectives, composite));
        }

        double aggregate = runs.Count == 0 ? 0 : runs.Average(r => r.Composite);
        return new UnifiedCandidateReport(iteration, overlay, runs, aggregate);
    }

    // Build the evaluator set PER TASK by applicability so tool-only tasks never pay for a judge call.
    private async Task<EvaluationResult> EvaluateTaskAsync(
        UnifiedScenario task,
        List<ChatMessage> messages,
        ChatResponse response,
        SkillComposition composition,
        long latencyMs,
        ChatOptionsOverlay overlay,
        CancellationToken cancellationToken)
    {
        List<IEvaluator> evaluators = [new ConsoleSignalsEvaluator()];
        List<EvaluationContext> contexts =
        [
            new RuntimeEvaluationContext(
                latencyMs,
                response.Usage?.InputTokenCount,
                response.Usage?.OutputTokenCount,
                response.Usage?.TotalTokenCount)
        ];

        if (task.ExpectsAnswer)
        {
            evaluators.Add(new F1Evaluator());
            evaluators.Add(new EquivalenceEvaluator());
            contexts.Add(new F1EvaluatorContext(task.ReferenceAnswer!));
            contexts.Add(new EquivalenceEvaluatorContext(task.ReferenceAnswer!));

            if (task.HasContext)
            {
                evaluators.Add(new GroundednessEvaluator());
                contexts.Add(new GroundednessEvaluatorContext(task.GroundingContext!));
            }
        }

        if (task.ExpectsTool)
        {
            evaluators.Add(new ExpectedToolEvaluator());
            contexts.Add(new ExpectedToolContext(task.ExpectedTool!));
        }

        // When skills are present we always score activation; tasks with no expected skill report an
        // Unknown metric (they never penalize activation), so it is safe to add unconditionally.
        if (overlay.Skills is { Length: > 0 })
        {
            evaluators.Add(new ExpectedSkillEvaluator());
            contexts.Add(new ExpectedSkillContext(task.ExpectedSkill, composition.ActivatedSkills));
        }

        // Optional, context-free guardrail evaluators (e.g. an ACS EvaluateOnly verdict evaluator). They
        // read the response directly, so they need no per-task context; their metrics feed ApplyGuardrails.
        evaluators.AddRange(_guardrailEvaluators);

        return await new CompositeEvaluator([.. evaluators]).EvaluateAsync(
            messages, response, _judgeConfiguration, contexts, cancellationToken);
    }

    // Grounded tasks get "Context:/Question:"; context-free tasks (e.g. tool selection) send the raw question.
    public static string BuildPrompt(UnifiedScenario task) =>
        task.HasContext
            ? $$"""
              Context:
              {{task.GroundingContext}}

              Question:
              {{task.Question}}
              """
            : task.Question;

    public static void PrintCandidate(string label, UnifiedCandidateReport report)
    {
        Console.WriteLine($"\n== {label} | composite={report.Score:0.000} answer={report.AnswerScore:0.000} tool={report.ToolScore:P0} skill={report.SkillScore:P0} tokens={report.AverageTokens:0} ==");
        foreach (UnifiedExampleRun run in report.Examples)
        {
            string objectives = string.Join(" ", run.Objectives.Select(kv => $"{kv.Key}={kv.Value:0.00}"));
            Console.WriteLine($"{run.Example.Id,-20} composite={run.Composite:0.000} {objectives} called={run.CalledTool ?? "(none)"}");
        }
    }
}
