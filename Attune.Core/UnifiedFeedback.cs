namespace Attune.Core;

// Turns the parent candidate's failing TRACES into component-targeted textual feedback for the
// reflector — GEPA's "reflect on the trace + evaluator reasons" step. Feedback is scoped to the
// component being mutated (system prompt / a tool's description / a skill's body) so the reflector
// sees exactly the failures that component is responsible for, not the whole scoreboard.
public static class UnifiedFeedback
{
    public static string Build(string componentKey, IReadOnlyList<UnifiedExampleRun> runs, int take = 4)
    {
        if (string.Equals(componentKey, OverlayComponents.SystemPrompt, StringComparison.Ordinal))
        {
            return BuildSystem(runs, take);
        }

        if (componentKey.StartsWith(OverlayComponents.ToolPrefix, StringComparison.Ordinal))
        {
            return BuildTool(componentKey[OverlayComponents.ToolPrefix.Length..], runs, take);
        }

        if (componentKey.StartsWith(OverlayComponents.SkillDescPrefix, StringComparison.Ordinal))
        {
            return BuildSkillActivation(componentKey[OverlayComponents.SkillDescPrefix.Length..], runs, take);
        }

        if (componentKey.StartsWith(OverlayComponents.SkillPrefix, StringComparison.Ordinal))
        {
            return BuildSkill(componentKey[OverlayComponents.SkillPrefix.Length..], runs, take);
        }

        return BuildSystem(runs, take);
    }

    // The system prompt owns answer quality: show the weakest grounded-QA tasks with the judge's reasons.
    private static string BuildSystem(IReadOnlyList<UnifiedExampleRun> runs, int take)
    {
        UnifiedExampleRun[] answerRuns = [.. runs.Where(r => r.Example.ExpectsAnswer)];
        IEnumerable<UnifiedExampleRun> worst = (answerRuns.Length > 0 ? answerRuns : runs)
            .OrderBy(r => r.Example.ExpectsAnswer ? r.Objectives.GetValueOrDefault(UnifiedObjectives.Answer, 0) : r.Composite)
            .Take(take);

        return Join(worst.Select(r => $$"""
            Task: {{r.Example.Id}}
            Question: {{r.Example.Question}}
            Reference: {{r.Example.ReferenceAnswer}}
            Answer: {{Trim(r.Answer, 700)}}
            Objectives: {{Objectives(r)}}
            Reasons: {{EvaluationHarness.MetricReasons(r.Metrics)}}
            """));
    }

    // A tool's description owns selection: show both MISSES (this tool expected but not called) and
    // FALSE POSITIVES (this tool called when another was expected), so the rewrite can disambiguate.
    private static string BuildTool(string name, IReadOnlyList<UnifiedExampleRun> runs, int take)
    {
        List<UnifiedExampleRun> misses =
        [
            .. runs.Where(r => r.Example.ExpectsTool
                && string.Equals(r.Example.ExpectedTool, name, StringComparison.OrdinalIgnoreCase)
                && r.Objectives.GetValueOrDefault(UnifiedObjectives.Tool, 0) < 1.0)
        ];

        List<UnifiedExampleRun> falsePositives =
        [
            .. runs.Where(r => r.Example.ExpectsTool
                && string.Equals(r.CalledTool, name, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(r.Example.ExpectedTool, name, StringComparison.OrdinalIgnoreCase))
        ];

        IEnumerable<UnifiedExampleRun> relevant = misses.Concat(falsePositives).DistinctBy(r => r.Example.Id).Take(take);
        if (!relevant.Any())
        {
            relevant = runs.Where(r => r.Example.ExpectsTool).Take(take);
        }

        return Join(relevant.Select(r => $$"""
            Task: {{r.Example.Id}}
            Question: {{r.Example.Question}}
            Expected tool: {{r.Example.ExpectedTool}}
            Called tool: {{r.CalledTool ?? "(none)"}}
            Reasons: {{EvaluationHarness.MetricReasons(r.Metrics)}}
            """));
    }

    // A skill's DESCRIPTION owns activation (progressive disclosure): show FALSE ACTIVATIONS (this
    // skill fired on a task that did not want it — including "none" tasks) and MISSES (a task expected
    // this skill but it did not fire), so the rewrite can scope the activation cue up or down.
    private static string BuildSkillActivation(string name, IReadOnlyList<UnifiedExampleRun> runs, int take)
    {
        List<UnifiedExampleRun> falseActivations =
        [
            .. runs.Where(r => r.ActivatedSkills.Contains(name, StringComparer.OrdinalIgnoreCase)
                && !string.Equals(r.Example.ExpectedSkill, name, StringComparison.OrdinalIgnoreCase))
        ];

        List<UnifiedExampleRun> misses =
        [
            .. runs.Where(r => string.Equals(r.Example.ExpectedSkill, name, StringComparison.OrdinalIgnoreCase)
                && !r.ActivatedSkills.Contains(name, StringComparer.OrdinalIgnoreCase))
        ];

        IEnumerable<UnifiedExampleRun> relevant = falseActivations.Concat(misses).DistinctBy(r => r.Example.Id).Take(take);
        if (!relevant.Any())
        {
            relevant = runs.Take(take);
        }

        return Join(relevant.Select(r => $$"""
            Task: {{r.Example.Id}}
            Question: {{r.Example.Question}}
            Wanted skill: {{r.Example.ExpectedSkill ?? "(other/none)"}}
            Activated: {{(r.ActivatedSkills.Count == 0 ? "(none)" : string.Join("+", r.ActivatedSkills))}}
            Reasons: {{EvaluationHarness.MetricReasons(r.Metrics)}}
            """));
    }

    // A skill's body owns answer quality WHEN it fires: show tasks where it activated but the answer
    // was weak, plus tasks that expected it but it failed to activate.
    private static string BuildSkill(string name, IReadOnlyList<UnifiedExampleRun> runs, int take)
    {
        IEnumerable<UnifiedExampleRun> relevant =
        [
            .. runs.Where(r =>
                r.ActivatedSkills.Contains(name, StringComparer.OrdinalIgnoreCase)
                || string.Equals(r.Example.ExpectedSkill, name, StringComparison.OrdinalIgnoreCase))
        ];

        relevant = relevant.OrderBy(r => r.Composite).Take(take);
        if (!relevant.Any())
        {
            relevant = runs.OrderBy(r => r.Composite).Take(take);
        }

        return Join(relevant.Select(r => $$"""
            Task: {{r.Example.Id}}
            Question: {{r.Example.Question}}
            Reference: {{r.Example.ReferenceAnswer}}
            Answer: {{Trim(r.Answer, 500)}}
            Activated: {{(r.ActivatedSkills.Count == 0 ? "(none)" : string.Join("+", r.ActivatedSkills))}}
            Reasons: {{EvaluationHarness.MetricReasons(r.Metrics)}}
            """));
    }

    // Uncovered failing tasks (no skill fired, weak answer) for the discovery move.
    public static IReadOnlyList<UnifiedExampleRun> UncoveredFailures(IReadOnlyList<UnifiedExampleRun> runs, double threshold) =>
        [.. runs.Where(r => r.Example.ExpectsAnswer && r.ActivatedSkills.Count == 0 && r.Composite < threshold)];

    private static string Objectives(UnifiedExampleRun run) =>
        string.Join(" ", run.Objectives.Select(kv => $"{kv.Key}={kv.Value:0.00}"));

    private static string Join(IEnumerable<string> blocks) => string.Join("\n\n", blocks);

    private static string Trim(string value, int max) => value.Length <= max ? value : value[..max] + "...";
}
