using Attune.Core;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Attune.Tests;

public class SkillEvaluatorTests
{
    private static async Task<BooleanMetric> EvaluateActivationAsync(string? expected, params string[] activated)
    {
        EvaluationResult result = await new ExpectedSkillEvaluator().EvaluateAsync(
            [new ChatMessage(ChatRole.User, "q")],
            new ChatResponse(new ChatMessage(ChatRole.Assistant, "a")),
            additionalContext: [new ExpectedSkillContext(expected, activated)]);

        Assert.True(result.TryGet(ExpectedSkillEvaluator.ActivatedMetricName, out BooleanMetric? metric));
        return metric!;
    }

    [Fact]
    public async Task ExpectedSkillActivated_True()
    {
        BooleanMetric metric = await EvaluateActivationAsync("population-summary", "population-summary");
        Assert.True(metric.Value);
    }

    [Fact]
    public async Task ExpectedSkillActivated_False_WhenWrongSkillFires()
    {
        BooleanMetric metric = await EvaluateActivationAsync("population-summary", "elevation-summary");
        Assert.False(metric.Value);
        Assert.True(metric.Interpretation!.Failed);
    }

    [Fact]
    public async Task ExpectedSkillActivated_Unknown_ForDiscoveryItems()
    {
        // Items with no expected skill (discovery targets) must not penalize activation.
        BooleanMetric metric = await EvaluateActivationAsync(expected: null);
        Assert.Null(metric.Value);
        Assert.Equal(EvaluationRating.Unknown, metric.Interpretation!.Rating);
        Assert.False(metric.Interpretation.Failed);
    }

    [Fact]
    public async Task ExpectedSkillActivated_False_WhenOverActivated()
    {
        // The expected skill fired, but so did an unwanted one: over-activation must fail the axis.
        BooleanMetric metric = await EvaluateActivationAsync("population-summary", "population-summary", "general-lookup");
        Assert.False(metric.Value);
        Assert.True(metric.Interpretation!.Failed);
    }

    [Fact]
    public async Task ExpectedNone_True_WhenNothingFires()
    {
        // Skill-side BFCL irrelevance: the win on a "none" task is to abstain (no skill fires).
        BooleanMetric metric = await EvaluateActivationAsync("none");
        Assert.True(metric.Value);
        Assert.False(metric.Interpretation!.Failed);
    }

    [Fact]
    public async Task ExpectedNone_False_WhenAnySkillFires()
    {
        BooleanMetric metric = await EvaluateActivationAsync("none", "general-lookup");
        Assert.False(metric.Value);
        Assert.True(metric.Interpretation!.Failed);
    }

    private static EvaluationResult Metrics(double f1, double equivalence, bool cited, double latencyMs, double groundedness, bool skillActivated) =>
        new(
            new NumericMetric(F1Evaluator.F1MetricName, f1),
            new NumericMetric(EquivalenceEvaluator.EquivalenceMetricName, equivalence),
            new BooleanMetric(ConsoleSignalsEvaluator.CitationMetricName, cited),
            new NumericMetric(ConsoleSignalsEvaluator.LatencyMetricName, latencyMs),
            new NumericMetric(GroundednessEvaluator.GroundednessMetricName, groundedness),
            new BooleanMetric(ExpectedSkillEvaluator.ActivatedMetricName, skillActivated));

    [Fact]
    public void DiscoveryItemScoresPureQuality()
    {
        EvaluationResult perfect = Metrics(1.0, 5, true, 0, 5, skillActivated: false);
        // expectsSkill = false => activation term is ignored, so it equals the Stage-1 quality (1.0).
        Assert.Equal(1.0, SkillEvaluationHarness.Score(perfect, expectsSkill: false), 3);
    }

    [Fact]
    public void ExpectedSkillMissBlendsDownButDoesNotZero()
    {
        EvaluationResult perfectQuality = Metrics(1.0, 5, true, 0, 5, skillActivated: false);
        double activated = SkillEvaluationHarness.Score(Metrics(1.0, 5, true, 0, 5, skillActivated: true), expectsSkill: true);
        double missed = SkillEvaluationHarness.Score(perfectQuality, expectsSkill: true);

        Assert.Equal(1.0, activated, 3);   // 0.85 * 1.0 + 0.15 * 1
        Assert.Equal(0.85, missed, 3);     // 0.85 * 1.0 + 0.15 * 0
        Assert.True(activated > missed);
    }
}
