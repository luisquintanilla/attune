using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Attune.Core;

// One reflective mutation applied to one addressable component of the overlay, and whether it beat
// the incumbent. "discover" rows are new-skill synthesis moves.
public sealed record ComponentMutation(
    int Iteration,
    string ComponentKey,
    string Move,
    bool Accepted,
    double ScoreBefore,
    double ScoreAfter);

public sealed record UnifiedModelCandidate(
    string Deployment,
    UnifiedCandidateReport Report,
    double Composite,
    double AverageTokens,
    double NormalizedTokens,
    double Objective);

public sealed record ModelSweepResult(
    IReadOnlyList<UnifiedModelCandidate> Candidates,
    UnifiedModelCandidate Winner,
    ChatOptionsOverlay BestOverlay);

public sealed record FullOptimizationResult(
    UnifiedCandidateReport Baseline,
    UnifiedCandidateReport Best,
    IReadOnlyList<UnifiedCandidateReport> History,
    IReadOnlyList<ComponentMutation> Mutations,
    UnifiedCandidateReport ValidationBaseline,
    UnifiedCandidateReport ValidationBest,
    ChatOptionsOverlay BestOverlay);

// The all-in-one (mini-GEPA) optimizer. It optimizes the WHOLE ChatOptionsOverlay — instructions,
// per-tool descriptions, and per-skill activation cues + bodies — against ONE unified dataset and ONE
// multi-objective rubric, by adopting GEPA's *technique*: pick a component, reflect on its failing
// traces to mutate it, keep a per-instance Pareto population for parent diversity, a skill-discovery
// move, and system-aware MERGE that recombines two frontier members' different wins into one child.
// Every role is an IChatClient (system-under-test = the harness's pool; reflector = reflectorClient);
// the candidate is the overlay; the trace is the ChatResponse. Model selection is a SEPARATE outer
// sweep (SweepModelsAsync) because a deployment can't be reflectively rewritten. Reflection runs on
// TRAIN; validation stays strictly held out.
public sealed class AttuneGepaOptimizer(
    UnifiedEvaluationHarness harness,
    IChatClient reflectorClient,
    ToolRegistry? registry = null,
    int maxSkills = 6,
    int rounds = 1,
    int minibatch = 4,
    int seed = 1234,
    int maxMerges = 3)
{
    private const double DiscoveryThreshold = 0.75;

    public async Task<FullOptimizationResult> OptimizeAsync(
        ChatOptionsOverlay seedOverlay,
        IReadOnlyList<UnifiedScenario> train,
        IReadOnlyList<UnifiedScenario> validation,
        CancellationToken cancellationToken = default)
    {
        var random = new Random(seed);
        int iteration = 0;

        UnifiedCandidateReport baseline = await harness.EvaluateAsync(iteration, seedOverlay, train, cancellationToken);
        UnifiedEvaluationHarness.PrintCandidate("baseline (train)", baseline);

        UnifiedCandidateReport best = baseline;
        ChatOptionsOverlay bestOverlay = seedOverlay;
        int bestId = 0;
        List<UnifiedCandidateReport> history = [baseline];
        List<ComponentMutation> mutations = [];

        // Pareto population over TRAIN instances (validation stays held out for the final report).
        var population = new ParetoPopulation([.. train.Select(t => t.Id)]);
        List<(ChatOptionsOverlay Overlay, UnifiedCandidateReport Report)> members = [(seedOverlay, baseline)];
        // Lineage parallel to `members` (GEPA's parent_program_for_candidate): the seed has no parents,
        // a mutation/discovery child has one parent, a merge child has two. Drives ancestry for merge.
        List<int[]> parents = [[]];
        HashSet<(int, int, int)> mergedTriplets = [];
        population.Add(0, baseline.PerInstance());

        // Tool components = the registry tools that the seed actually enables.
        IReadOnlyList<string> toolNames = registry is null
            ? []
            : [.. registry.AllToolNames.Where(n =>
                seedOverlay.EnabledTools is not { Length: > 0 } enabled
                || enabled.Contains(n, StringComparer.OrdinalIgnoreCase))];

        for (int round = 1; round <= rounds; round++)
        {
            // Recompute components each round so newly discovered skills get their turn.
            foreach (string component in OverlayComponents.Keys(bestOverlay, toolNames))
            {
                // Parent from the Pareto front (diversity), then mutate exactly ONE component.
                int parentId = population.SampleParent(random);
                (ChatOptionsOverlay parentOverlay, UnifiedCandidateReport parentReport) = members[parentId];

                string? proposal = await ProposeAsync(component, parentOverlay, parentReport, iteration + 1, cancellationToken);
                string? currentText = OverlayComponents.Get(parentOverlay, component);
                if (string.IsNullOrWhiteSpace(proposal) || string.Equals(proposal, currentText, StringComparison.Ordinal))
                {
                    continue;
                }

                iteration++;
                ChatOptionsOverlay candidate = OverlayComponents.Set(parentOverlay, component, proposal);
                UnifiedCandidateReport report = await harness.EvaluateAsync(iteration, candidate, train, cancellationToken);
                history.Add(report);
                UnifiedEvaluationHarness.PrintCandidate($"iter {iteration}: mutate {OverlayComponents.Describe(component)} (train)", report);

                // GEPA-faithful: the honest per-move flag is "beat the PARENT" (not the global best),
                // so a real per-component win stays visible even when another component currently leads.
                bool accepted = report.Score > parentReport.Score;
                mutations.Add(new ComponentMutation(iteration, component, "mutate", accepted, parentReport.Score, report.Score));

                members.Add((candidate, report));
                parents.Add([parentId]);
                population.Add(members.Count - 1, report.PerInstance());

                // Final selection is the pool argmax over ALL evaluated candidates (independent of the
                // per-move accept flag), so a globally-best component/merge win is what gets returned.
                if (report.Score > best.Score)
                {
                    best = report;
                    bestOverlay = candidate;
                    bestId = members.Count - 1;
                }
            }

            // DISCOVER: synthesize a new skill for uncovered failing tasks (bounded by maxSkills).
            if ((bestOverlay.Skills?.Length ?? 0) < maxSkills)
            {
                IReadOnlyList<UnifiedExampleRun> uncovered = UnifiedFeedback.UncoveredFailures(best.Examples, DiscoveryThreshold);
                if (uncovered.Count > 0)
                {
                    Skill? discovered = await ProposeNewSkillAsync(uncovered, iteration + 1, cancellationToken);
                    if (discovered is not null && IsNovel(discovered, bestOverlay.Skills ?? []))
                    {
                        iteration++;
                        ChatOptionsOverlay candidate = bestOverlay with { Skills = [.. bestOverlay.Skills ?? [], discovered] };
                        UnifiedCandidateReport report = await harness.EvaluateAsync(iteration, candidate, train, cancellationToken);
                        history.Add(report);
                        UnifiedEvaluationHarness.PrintCandidate($"iter {iteration}: discover skill '{discovered.Name}' (train)", report);

                        bool accepted = report.Score > best.Score;
                        mutations.Add(new ComponentMutation(iteration, OverlayComponents.SkillKey(discovered.Name), "discover", accepted, best.Score, report.Score));
                        members.Add((candidate, report));
                        parents.Add([bestId]);
                        population.Add(members.Count - 1, report.PerInstance());

                        if (accepted)
                        {
                            best = report;
                            bestOverlay = candidate;
                            bestId = members.Count - 1;
                        }
                    }
                }
            }

            // MERGE: GEPA's 3rd pillar — recombine two Pareto-frontier members that improved DIFFERENT
            // components into one child carrying BOTH wins, so per-component gains compound (not compete).
            for (int m = 0; m < maxMerges; m++)
            {
                List<double> aggScores = [.. members.Select(x => x.Report.Score)];
                MergeAttempt? attempt = MergeProposer.TryFind(
                    [.. members.Select(x => x.Overlay)],
                    parents,
                    aggScores,
                    population.Frontier(),
                    toolNames,
                    mergedTriplets,
                    random);

                if (attempt is null)
                {
                    break;
                }

                mergedTriplets.Add((attempt.Id1, attempt.Id2, attempt.Ancestor));

                iteration++;
                UnifiedCandidateReport report = await harness.EvaluateAsync(iteration, attempt.Child, train, cancellationToken);
                history.Add(report);
                UnifiedEvaluationHarness.PrintCandidate($"iter {iteration}: merge #{attempt.Id1}+#{attempt.Id2} (train)", report);

                double parentBest = Math.Max(members[attempt.Id1].Report.Score, members[attempt.Id2].Report.Score);
                bool accepted = report.Score > parentBest;
                mutations.Add(new ComponentMutation(iteration, $"merge:{attempt.Id1}+{attempt.Id2}", "merge", accepted, parentBest, report.Score));

                members.Add((attempt.Child, report));
                parents.Add([attempt.Id1, attempt.Id2]);
                population.Add(members.Count - 1, report.PerInstance());

                if (report.Score > best.Score)
                {
                    best = report;
                    bestOverlay = attempt.Child;
                    bestId = members.Count - 1;
                }
            }
        }

        // Held-out validation: untouched seed vs the selected winner.
        UnifiedCandidateReport validationBaseline = await harness.EvaluateAsync(0, seedOverlay, validation, cancellationToken);
        UnifiedCandidateReport validationBest = await harness.EvaluateAsync(best.Iteration, bestOverlay, validation, cancellationToken);
        UnifiedEvaluationHarness.PrintCandidate("baseline (validation)", validationBaseline);
        UnifiedEvaluationHarness.PrintCandidate("best (validation)", validationBest);

        return new FullOptimizationResult(baseline, best, history, mutations, validationBaseline, validationBest, bestOverlay);
    }

    // Separate outer sweep over the Foundry "model_search_space" target: hold the optimized
    // instruction/tools/skills fixed and rank each deployment by composite quality vs token cost.
    // Reuses the Stage-4 objective/normalize so behavior matches the standalone model selector.
    public async Task<ModelSweepResult> SweepModelsAsync(
        ChatOptionsOverlay bestOverlay,
        IReadOnlyList<string> deployments,
        IReadOnlyList<UnifiedScenario> train,
        double lambda = 0.0,
        CancellationToken cancellationToken = default)
    {
        List<string> candidates = [.. deployments
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)];

        if (candidates.Count == 0)
        {
            throw new ArgumentException("At least one candidate deployment is required.", nameof(deployments));
        }

        List<(string Deployment, UnifiedCandidateReport Report)> raw = [];
        foreach (string deployment in candidates)
        {
            ChatOptionsOverlay overlay = bestOverlay with { Model = deployment };
            UnifiedCandidateReport report = await harness.EvaluateAsync(0, overlay, train, cancellationToken);
            raw.Add((deployment, report));
            Console.WriteLine($"model {deployment,-24} composite={report.Score:0.000} tokens={report.AverageTokens:0} answer={report.AnswerScore:0.000} tool={report.ToolScore:P0} skill={report.SkillScore:P0}");
        }

        double minTokens = raw.Min(r => r.Report.AverageTokens);
        double maxTokens = raw.Max(r => r.Report.AverageTokens);

        List<UnifiedModelCandidate> results = [.. raw.Select(r =>
        {
            double normalized = ModelSelectionOptimizer.Normalize(r.Report.AverageTokens, minTokens, maxTokens);
            double objective = ModelSelectionOptimizer.Objective(r.Report.Score, normalized, lambda);
            return new UnifiedModelCandidate(r.Deployment, r.Report, r.Report.Score, r.Report.AverageTokens, normalized, objective);
        })];

        UnifiedModelCandidate winner = results
            .OrderByDescending(r => r.Objective)
            .ThenBy(r => r.AverageTokens)
            .ThenByDescending(r => r.Composite)
            .First();

        return new ModelSweepResult(results, winner, bestOverlay with { Model = winner.Deployment });
    }

    private Task<string?> ProposeAsync(
        string component,
        ChatOptionsOverlay overlay,
        UnifiedCandidateReport report,
        int iteration,
        CancellationToken cancellationToken)
    {
        string feedback = UnifiedFeedback.Build(component, report.Examples, minibatch);

        if (string.Equals(component, OverlayComponents.SystemPrompt, StringComparison.Ordinal))
        {
            return ProposeInstructionAsync(overlay, feedback, iteration, cancellationToken);
        }

        if (component.StartsWith(OverlayComponents.ToolPrefix, StringComparison.Ordinal))
        {
            return ProposeToolDescriptionAsync(component[OverlayComponents.ToolPrefix.Length..], overlay, feedback, iteration, cancellationToken);
        }

        if (component.StartsWith(OverlayComponents.SkillDescPrefix, StringComparison.Ordinal))
        {
            return ProposeSkillDescriptionAsync(component[OverlayComponents.SkillDescPrefix.Length..], overlay, feedback, iteration, cancellationToken);
        }

        if (component.StartsWith(OverlayComponents.SkillPrefix, StringComparison.Ordinal))
        {
            return ProposeSkillBodyAsync(component[OverlayComponents.SkillPrefix.Length..], overlay, feedback, iteration, cancellationToken);
        }

        return Task.FromResult<string?>(null);
    }

    private async Task<string?> ProposeInstructionAsync(ChatOptionsOverlay overlay, string feedback, int iteration, CancellationToken cancellationToken)
    {
        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You improve the system instruction of an agent that answers grounded questions AND calls tools. Return only the replacement instruction inside <instructions>...</instructions>. No explanations."),
            new(ChatRole.User, $$"""
            Current instruction:
            <instructions>{{overlay.Instructions}}</instructions>

            Goal:
            When the task includes a Context block, answer using only that context, include the specific requested fact, and end with the literal citation marker [context]. When the task has no context, call the single most appropriate tool for it. Do not call a tool when the context already answers the question. Be concise.

            Failing or weak tasks (traces + evaluator reasons):
            {{feedback}}

            Propose a better general-purpose system instruction for the next candidate. Keep it under 120 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(messages, ReflectorOptions(5000 + iteration), cancellationToken);
        return ExtractTag(response.Text, "instructions", 1200);
    }

    private async Task<string?> ProposeToolDescriptionAsync(string name, ChatOptionsOverlay overlay, string feedback, int iteration, CancellationToken cancellationToken)
    {
        string current = OverlayComponents.Get(overlay, OverlayComponents.ToolKey(name)) ?? "(vague default, e.g. \"Returns a value.\")";
        string others = registry is null ? string.Empty : string.Join(", ", registry.AllToolNames.Where(n => !string.Equals(n, name, StringComparison.OrdinalIgnoreCase)));

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You improve ONE tool's description so a chat model selects THIS tool only when it is the right one, and never confuses it with the other tools. Return only the replacement description inside <description>...</description>. One sentence, no prose, no code fences."),
            new(ChatRole.User, $$"""
            Tool to describe: {{name}}
            Other tools it must be distinguished from: {{others}}

            Current description:
            <description>{{current}}</description>

            Selection failures (expected vs called, with reasons):
            {{feedback}}

            Write a specific one-sentence description that makes {{name}} the obvious choice for its own tasks and a poor match for the others.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(messages, ReflectorOptions(7000 + iteration), cancellationToken);
        return ExtractTag(response.Text, "description", 400);
    }

    private async Task<string?> ProposeSkillDescriptionAsync(string name, ChatOptionsOverlay overlay, string feedback, int iteration, CancellationToken cancellationToken)
    {
        Skill? skill = overlay.Skills?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (skill is null)
        {
            return null;
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You tune ONE skill's DESCRIPTION, which is its ACTIVATION CUE: the skill fires when a task's wording overlaps this description. Make it fire on THIS skill's class of task and abstain on every other task. Return only the replacement description inside <description>...</description>. No prose, no code fences."),
            new(ChatRole.User, $$"""
            Skill: {{skill.Name}}
            What it does when it fires (its body, FIXED here): {{skill.Body}}

            Current description (activation cue):
            <description>{{skill.Description}}</description>

            Activation failures (false activations = it fired on a task that did NOT want it, including "none" tasks; misses = a task expected it but it did not fire):
            {{feedback}}

            Rewrite the description so it activates ONLY for this skill's own class of task: keep the concrete trigger words unique to that class, and drop generic words that make it fire on unrelated tasks. One or two sentences.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(messages, ReflectorOptions(8500 + iteration), cancellationToken);
        return ExtractTag(response.Text, "description", 400);
    }

    private async Task<string?> ProposeSkillBodyAsync(string name, ChatOptionsOverlay overlay, string feedback, int iteration, CancellationToken cancellationToken)
    {
        Skill? skill = overlay.Skills?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (skill is null)
        {
            return null;
        }

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You refine the BODY (step-by-step guidance) of a reusable agent skill. Keep it focused on answering this class of task well. Return ONLY the replacement body inside <body>...</body>. Do not change the skill's name or purpose. No prose outside the tags."),
            new(ChatRole.User, $$"""
            Skill name: {{skill.Name}}
            Skill description (FIXED, do not restate): {{skill.Description}}

            Current body:
            <body>{{skill.Body}}</body>

            Tasks where this skill was involved but the answer was weak:
            {{feedback}}

            Rewrite the body so the model states the exact requested fact from the supplied context and includes the literal citation marker [context]. Keep it under 80 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(messages, ReflectorOptions(8000 + iteration), cancellationToken);
        return ExtractTag(response.Text, "body", 800);
    }

    private async Task<Skill?> ProposeNewSkillAsync(IReadOnlyList<UnifiedExampleRun> uncovered, int iteration, CancellationToken cancellationToken)
    {
        string samples = string.Join("\n", uncovered
            .Take(minibatch)
            .Select(e => $"- {e.Example.Question} (reference: {e.Example.ReferenceAnswer})"));

        List<ChatMessage> messages =
        [
            new(ChatRole.System, "You discover a NEW reusable agent skill from tasks that no existing skill handled. Return ONLY a JSON object inside <json>...</json> with keys \"name\" (kebab-case), \"description\", and \"body\". The description is the ACTIVATION CUE: pack it with the concrete trigger keywords a user would use for this class of task (synonyms too), because a skill activates when the task shares vocabulary with its description. The body is step-by-step guidance. No prose outside the tags."),
            new(ChatRole.User, $$"""
            These tasks had no skill and were answered poorly:
            {{samples}}

            Propose one skill that would help this whole class of task. The body must instruct the model to state the exact requested fact from the supplied context and include the literal citation marker [context]. Keep the body under 80 words.
            """)
        ];

        ChatResponse response = await reflectorClient.GetResponseAsync(messages, ReflectorOptions(9000 + iteration), cancellationToken);
        return ParseSkill(response.Text);
    }

    private static ChatOptions ReflectorOptions(int seed) => new()
    {
        Temperature = 0.0f,
        TopP = 1.0f,
        Seed = seed,
        MaxOutputTokens = 400,
        ResponseFormat = ChatResponseFormat.Text
    };

    // A discovered skill is novel if its name and description don't substantially overlap an existing one.
    private static bool IsNovel(Skill candidate, IReadOnlyList<Skill> existing)
    {
        foreach (Skill skill in existing)
        {
            if (string.Equals(skill.Name, candidate.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            HashSet<string> a = Tokenize($"{skill.Name} {skill.Description}");
            HashSet<string> b = Tokenize($"{candidate.Name} {candidate.Description}");
            if (a.Count > 0 && b.Count > 0)
            {
                double overlap = (double)a.Count(b.Contains) / Math.Min(a.Count, b.Count);
                if (overlap >= 0.6)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private static Skill? ParseSkill(string text)
    {
        Match match = Regex.Match(text, "<json>(.*?)</json>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string json = (match.Success ? match.Groups[1].Value : text)
            .Replace("```json", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("```", string.Empty, StringComparison.Ordinal)
            .Trim();

        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            string? name = GetString(root, "name");
            string? description = GetString(root, "description");
            string? body = GetString(root, "body");

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(description) || string.IsNullOrWhiteSpace(body))
            {
                return null;
            }

            return new Skill(name.Trim(), description.Trim(), body.Trim());
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? ExtractTag(string text, string tag, int max)
    {
        Match match = Regex.Match(text, $"<{tag}>(.*?)</{tag}>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        string value = (match.Success ? match.Groups[1].Value : text)
            .Replace("```", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Length > max ? value[..max] : value;
    }

    private static HashSet<string> Tokenize(string text)
    {
        HashSet<string> tokens = new(StringComparer.OrdinalIgnoreCase);
        foreach (string raw in Regex.Split(text.ToLowerInvariant(), "[^a-z0-9]+"))
        {
            if (raw.Length >= 3)
            {
                tokens.Add(raw);
            }
        }

        return tokens;
    }
}
