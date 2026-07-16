using Attune.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Attune.Tests;

// Pure, model-free tests for the unified (mini-GEPA) scoring, task schema, and component addressing.
public class UnifiedScoringTests
{
    private static readonly UnifiedWeights Weights = new();

    // A perfect grounded-answer trace (mirrors ScoringTests.Build) so EvaluationHarness.Score == 1.0.
    private static EvaluationResult PerfectAnswer(double? tokens = null)
    {
        List<EvaluationMetric> metrics =
        [
            new NumericMetric(F1Evaluator.F1MetricName, 1.0),
            new NumericMetric(EquivalenceEvaluator.EquivalenceMetricName, 5),
            new BooleanMetric(ConsoleSignalsEvaluator.CitationMetricName, true),
            new NumericMetric(ConsoleSignalsEvaluator.LatencyMetricName, 0),
            new NumericMetric(GroundednessEvaluator.GroundednessMetricName, 5),
        ];

        if (tokens is { } t)
        {
            metrics.Add(new NumericMetric(ConsoleSignalsEvaluator.TokensMetricName, t));
        }

        return new EvaluationResult([.. metrics]);
    }

    [Fact]
    public void AnswerOnlyTaskContributesOnlyAnswerObjective()
    {
        var task = new UnifiedScenario("a", "q", GroundingContext: "ctx", ReferenceAnswer: "ref");

        IReadOnlyDictionary<string, double> objectives = UnifiedScoring.ComputeObjectives(task, PerfectAnswer(), Weights);

        Assert.Equal(1.0, objectives[UnifiedObjectives.Answer], 3);
        Assert.False(objectives.ContainsKey(UnifiedObjectives.Tool));
        Assert.False(objectives.ContainsKey(UnifiedObjectives.Skill));
        Assert.False(objectives.ContainsKey(UnifiedObjectives.Tokens)); // no usage reported => skipped
        Assert.Equal(1.0, UnifiedScoring.Composite(objectives, Weights), 3);
    }

    [Fact]
    public void ToolTaskScoresToolAndTokensThenRenormalizes()
    {
        var task = new UnifiedScenario("t", "q", ExpectedTool: "lookup_population");
        var metrics = new EvaluationResult(
            new BooleanMetric(ExpectedToolEvaluator.MetricName, true),
            new NumericMetric(ConsoleSignalsEvaluator.TokensMetricName, 750)); // half of the 1500 budget

        IReadOnlyDictionary<string, double> objectives = UnifiedScoring.ComputeObjectives(task, metrics, Weights);

        Assert.Equal(1.0, objectives[UnifiedObjectives.Tool], 3);
        Assert.Equal(0.5, objectives[UnifiedObjectives.Tokens], 3);
        Assert.False(objectives.ContainsKey(UnifiedObjectives.Answer));
        Assert.False(objectives.ContainsKey(UnifiedObjectives.Skill));

        // (0.25*1 + 0.10*0.5) / (0.25 + 0.10) = 0.30 / 0.35
        Assert.Equal(0.30 / 0.35, UnifiedScoring.Composite(objectives, Weights), 4);
    }

    [Fact]
    public void CompositeRenormalizesOverApplicableObjectives()
    {
        // Only answer applies => composite equals the answer sub-score.
        Assert.Equal(1.0, UnifiedScoring.Composite(
            new Dictionary<string, double> { [UnifiedObjectives.Answer] = 1.0 }, Weights), 4);

        // answer + tokens: (0.50*0.5 + 0.10*1.0) / (0.50 + 0.10) = 0.35 / 0.60
        Assert.Equal(0.35 / 0.60, UnifiedScoring.Composite(
            new Dictionary<string, double>
            {
                [UnifiedObjectives.Answer] = 0.5,
                [UnifiedObjectives.Tokens] = 1.0,
            }, Weights), 4);
    }

    [Theory]
    [InlineData(1500, 0.0)] // at budget => nothing saved
    [InlineData(3000, 0.0)] // over budget clamps to 0
    [InlineData(375, 0.75)] // a quarter of the budget
    public void TokenObjectiveIsClampedCheaperIsBetter(double total, double expected)
    {
        var task = new UnifiedScenario("t", "q", ExpectedTool: "lookup_population");
        var metrics = new EvaluationResult(
            new BooleanMetric(ExpectedToolEvaluator.MetricName, true),
            new NumericMetric(ConsoleSignalsEvaluator.TokensMetricName, total));

        IReadOnlyDictionary<string, double> objectives = UnifiedScoring.ComputeObjectives(task, metrics, Weights);

        Assert.Equal(expected, objectives[UnifiedObjectives.Tokens], 3);
    }

    [Fact]
    public void ZeroTokensAreTreatedAsNoUsage()
    {
        var task = new UnifiedScenario("t", "q", ExpectedTool: "lookup_population");
        var metrics = new EvaluationResult(
            new BooleanMetric(ExpectedToolEvaluator.MetricName, true),
            new NumericMetric(ConsoleSignalsEvaluator.TokensMetricName, 0));

        IReadOnlyDictionary<string, double> objectives = UnifiedScoring.ComputeObjectives(task, metrics, Weights);

        Assert.False(objectives.ContainsKey(UnifiedObjectives.Tokens));
    }

    [Fact]
    public void SkillObjectiveReflectsActivation()
    {
        var task = new UnifiedScenario("s", "q", GroundingContext: "ctx", ReferenceAnswer: "ref", ExpectedSkill: "elevation-summary");

        IReadOnlyDictionary<string, double> fired = UnifiedScoring.ComputeObjectives(
            task,
            Combine(PerfectAnswer(), new BooleanMetric(ExpectedSkillEvaluator.ActivatedMetricName, true)),
            Weights);
        IReadOnlyDictionary<string, double> missed = UnifiedScoring.ComputeObjectives(
            task,
            Combine(PerfectAnswer(), new BooleanMetric(ExpectedSkillEvaluator.ActivatedMetricName, false)),
            Weights);

        Assert.Equal(1.0, fired[UnifiedObjectives.Skill], 3);
        Assert.Equal(0.0, missed[UnifiedObjectives.Skill], 3);
    }

    [Fact]
    public void NoneSkillTaskRoutesIntoSkillObjectiveAndPenalizesActivation()
    {
        // A context-free task marked expectedSkill:"none" still expects a skill decision (to abstain),
        // so it routes into the skill objective: 1.0 when nothing fired, 0.0 when a skill over-fired.
        var task = new UnifiedScenario("n", "q", ExpectedTool: "none", ExpectedSkill: "none");
        Assert.True(task.ExpectsSkill);

        IReadOnlyDictionary<string, double> abstained = UnifiedScoring.ComputeObjectives(
            task, new EvaluationResult(new BooleanMetric(ExpectedSkillEvaluator.ActivatedMetricName, true)), Weights);
        IReadOnlyDictionary<string, double> overFired = UnifiedScoring.ComputeObjectives(
            task, new EvaluationResult(new BooleanMetric(ExpectedSkillEvaluator.ActivatedMetricName, false)), Weights);

        Assert.Equal(1.0, abstained[UnifiedObjectives.Skill], 3);
        Assert.Equal(0.0, overFired[UnifiedObjectives.Skill], 3);
    }

    [Fact]
    public void ScenarioHelpersReflectPresentFields()
    {
        var answer = new UnifiedScenario("a", "q", GroundingContext: "ctx", ReferenceAnswer: "ref", Split: "validation");
        Assert.True(answer.ExpectsAnswer);
        Assert.True(answer.HasContext);
        Assert.True(answer.IsValidation);
        Assert.False(answer.ExpectsTool);
        Assert.False(answer.ExpectsSkill);

        var tool = new UnifiedScenario("t", "q", ExpectedTool: "lookup_population");
        Assert.True(tool.ExpectsTool);
        Assert.False(tool.ExpectsAnswer);
        Assert.False(tool.HasContext);
        Assert.False(tool.IsValidation);
    }

    private static EvaluationResult Combine(EvaluationResult result, EvaluationMetric extra)
    {
        List<EvaluationMetric> metrics = [.. result.Metrics.Values, extra];
        return new EvaluationResult([.. metrics]);
    }
}

// Component addressing: the mini-GEPA loop mutates one keyed component at a time over the immutable overlay.
public class OverlayComponentsTests
{
    [Fact]
    public void KeysEnumerateSystemToolsAndSkills()
    {
        var overlay = new ChatOptionsOverlay(
            Instructions: "i",
            EnabledTools: ["lookup_population"],
            Skills: [new Skill("elevation-summary", "d", "b")]);

        IReadOnlyList<string> keys = OverlayComponents.Keys(overlay);

        Assert.Contains(OverlayComponents.SystemPrompt, keys);
        Assert.Contains("tool:lookup_population", keys);
        Assert.Contains("skill:elevation-summary", keys);
        Assert.Contains("skilldesc:elevation-summary", keys); // the activation cue is its own component
    }

    [Fact]
    public void GetAndSetSkillDescriptionAddressTheActivationCue()
    {
        var original = new ChatOptionsOverlay(Skills: [new Skill("elevation-summary", "old cue", "body")]);
        Assert.Equal("old cue", OverlayComponents.Get(original, "skilldesc:elevation-summary"));

        ChatOptionsOverlay updated = OverlayComponents.Set(original, "skilldesc:elevation-summary", "new cue");

        Assert.Equal("old cue", OverlayComponents.Get(original, "skilldesc:elevation-summary")); // original intact
        Assert.Equal("new cue", OverlayComponents.Get(updated, "skilldesc:elevation-summary"));
        Assert.Equal("body", updated.Skills![0].Body); // body untouched by a description edit
    }

    [Fact]
    public void SkillDescriptionAndBodyAreIndependentComponents()
    {
        var original = new ChatOptionsOverlay(Skills: [new Skill("s", "cue0", "body0")]);
        ChatOptionsOverlay descOnly = OverlayComponents.Set(original, "skilldesc:s", "cue1");
        ChatOptionsOverlay both = OverlayComponents.Set(descOnly, "skill:s", "body1");

        Assert.Equal("cue1", OverlayComponents.Get(both, "skilldesc:s"));
        Assert.Equal("body1", OverlayComponents.Get(both, "skill:s"));
    }

    [Fact]
    public void SetUnknownSkillDescriptionIsNoOp()
    {
        var original = new ChatOptionsOverlay(Skills: [new Skill("elevation-summary", "d", "b")]);
        ChatOptionsOverlay updated = OverlayComponents.Set(original, "skilldesc:missing", "x");

        Assert.Same(original, updated);
    }

    [Fact]
    public void SetSystemPromptIsImmutable()
    {
        var original = new ChatOptionsOverlay(Instructions: "a");
        ChatOptionsOverlay updated = OverlayComponents.Set(original, OverlayComponents.SystemPrompt, "b");

        Assert.Equal("a", OverlayComponents.Get(original, OverlayComponents.SystemPrompt));
        Assert.Equal("b", OverlayComponents.Get(updated, OverlayComponents.SystemPrompt));
    }

    [Fact]
    public void SetToolDescriptionDoesNotMutateOriginal()
    {
        var original = new ChatOptionsOverlay(EnabledTools: ["lookup_population"]);
        ChatOptionsOverlay updated = OverlayComponents.Set(original, "tool:lookup_population", "count the residents of a place");

        Assert.Null(original.ToolDescriptions);
        Assert.Equal("count the residents of a place", OverlayComponents.Get(updated, "tool:lookup_population"));
    }

    [Fact]
    public void SetSkillBodyKeepsDescriptionAndOriginalIntact()
    {
        var original = new ChatOptionsOverlay(Skills: [new Skill("elevation-summary", "d", "old body")]);
        ChatOptionsOverlay updated = OverlayComponents.Set(original, "skill:elevation-summary", "new body");

        Assert.Equal("old body", OverlayComponents.Get(original, "skill:elevation-summary"));
        Assert.Equal("new body", OverlayComponents.Get(updated, "skill:elevation-summary"));
        Assert.Equal("d", updated.Skills![0].Description); // description is fixed
    }

    [Fact]
    public void SetUnknownSkillIsNoOp()
    {
        var original = new ChatOptionsOverlay(Skills: [new Skill("elevation-summary", "d", "b")]);
        ChatOptionsOverlay updated = OverlayComponents.Set(original, "skill:missing", "x");

        Assert.Same(original, updated);
    }
}
