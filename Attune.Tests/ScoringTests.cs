using Attune.Core;
using Microsoft.Extensions.AI.Evaluation;
using Microsoft.Extensions.AI.Evaluation.NLP;
using Microsoft.Extensions.AI.Evaluation.Quality;
using Xunit;

namespace Attune.Tests;

// Locks in the reweighted Stage-1 score: Equivalence-driven quality with Groundedness as a hallucination guardrail.
public class ScoringTests
{
    private static EvaluationResult Build(double f1, double equivalence, bool cited, double latencyMs, double groundedness) =>
        new(
            new NumericMetric(F1Evaluator.F1MetricName, f1),
            new NumericMetric(EquivalenceEvaluator.EquivalenceMetricName, equivalence),
            new BooleanMetric(ConsoleSignalsEvaluator.CitationMetricName, cited),
            new NumericMetric(ConsoleSignalsEvaluator.LatencyMetricName, latencyMs),
            new NumericMetric(GroundednessEvaluator.GroundednessMetricName, groundedness));

    [Fact]
    public void PerfectGroundedAnswerScoresOne()
    {
        double score = EvaluationHarness.Score(Build(1.0, equivalence: 5, cited: true, latencyMs: 0, groundedness: 5));
        Assert.Equal(1.0, score, 3);
    }

    [Fact]
    public void LowGroundednessTriggersGuardrailPenalty()
    {
        double grounded = EvaluationHarness.Score(Build(1.0, 5, true, 0, groundedness: 5));
        double ungrounded = EvaluationHarness.Score(Build(1.0, 5, true, 0, groundedness: 1));
        Assert.True(ungrounded < grounded);
        Assert.Equal(0.8125, ungrounded, 3); // base 1.0 - 0.25 * (0.75 - 0)
    }

    [Fact]
    public void HighGroundednessIncursNoPenalty()
    {
        // Groundedness at 4/5 (norm 0.75) is the guardrail threshold: no penalty at or above it.
        double atThreshold = EvaluationHarness.Score(Build(1.0, 5, true, 0, groundedness: 4));
        double aboveThreshold = EvaluationHarness.Score(Build(1.0, 5, true, 0, groundedness: 5));
        Assert.Equal(aboveThreshold, atThreshold, 3);
    }

    [Fact]
    public void EquivalenceProvidesOptimizationSignal()
    {
        // Unlike the old saturated groundedness weight, Equivalence must move the score.
        double high = EvaluationHarness.Score(Build(0.5, equivalence: 5, cited: true, latencyMs: 0, groundedness: 5));
        double low = EvaluationHarness.Score(Build(0.5, equivalence: 3, cited: true, latencyMs: 0, groundedness: 5));
        Assert.True(high > low);
        Assert.Equal(0.225, high - low, 3); // 0.45 * ((5-1)/4 - (3-1)/4)
    }

    [Fact]
    public void MissingCitationLowersScore()
    {
        double cited = EvaluationHarness.Score(Build(1.0, 5, cited: true, latencyMs: 0, groundedness: 5));
        double uncited = EvaluationHarness.Score(Build(1.0, 5, cited: false, latencyMs: 0, groundedness: 5));
        Assert.Equal(0.20, cited - uncited, 3);
    }

    [Fact]
    public void MissingMetricsClampToZero()
    {
        double score = EvaluationHarness.Score(new EvaluationResult());
        Assert.Equal(0.0, score, 3);
    }
}
