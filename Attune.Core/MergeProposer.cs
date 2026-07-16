namespace Attune.Core;

// The outcome of a merge attempt: a recombined child plus the two frontier members it came from and
// the common ancestor it was built against (for lineage + de-dup bookkeeping in the optimizer).
public sealed record MergeAttempt(ChatOptionsOverlay Child, int Id1, int Id2, int Ancestor);

// System-aware merge / crossover, mirroring gepa-ai/gepa (src/gepa/proposer/merge.py). Given two
// Pareto-frontier members that descend from a common ancestor but improved DIFFERENT components, it
// recombines them into one child carrying each lineage's own win — the third GEPA pillar that lets
// coordinate-ascent's per-component gains COMPOUND instead of compete. Pure + offline (no model call);
// the optimizer evaluates the returned child live and keeps it only if it beats its parents.
public static class MergeProposer
{
    // Transitive ancestor set of a member via the parent map (the seed has no parents).
    public static HashSet<int> Ancestors(int node, IReadOnlyList<IReadOnlyList<int>> parents)
    {
        HashSet<int> found = [];
        Walk(node);
        return found;

        void Walk(int n)
        {
            foreach (int p in parents[n])
            {
                if (found.Add(p))
                {
                    Walk(p);
                }
            }
        }
    }

    // GEPA's "desirable predictors" gate: at least one component where exactly one descendant still
    // matches the ancestor and the other diverged — i.e. the two lineages changed DIFFERENT things,
    // so a merge can actually combine them.
    public static bool HasDesirablePredictors(
        ChatOptionsOverlay ancestor, ChatOptionsOverlay x, ChatOptionsOverlay y, IReadOnlyList<string> toolNames)
    {
        foreach ((string? a, string? xv, string? yv) in ComponentValues(ancestor, x, y, toolNames))
        {
            bool ax = string.Equals(a, xv, StringComparison.Ordinal);
            bool ay = string.Equals(a, yv, StringComparison.Ordinal);
            if ((ax || ay) && !string.Equals(xv, yv, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Per-component crossover of two descendants against their ancestor, mirroring merge.py:
    //   - exactly one descendant changed a component vs the ancestor -> take the CHANGED value;
    //   - both changed it (conflict)                                 -> take the HIGHER-score descendant's;
    //   - neither changed it (equal)                                 -> take x's (== y's).
    // Skills are unioned across the three lineages so additions (from discovery) survive.
    public static ChatOptionsOverlay Crossover(
        ChatOptionsOverlay ancestor, ChatOptionsOverlay x, ChatOptionsOverlay y,
        double scoreX, double scoreY, IReadOnlyList<string> toolNames, Random rng)
    {
        string? instructions = Pick(ancestor.Instructions, x.Instructions, y.Instructions, scoreX, scoreY, rng);

        Dictionary<string, string>? toolDescriptions = null;
        foreach (string tool in toolNames)
        {
            string? chosen = Pick(Desc(ancestor, tool), Desc(x, tool), Desc(y, tool), scoreX, scoreY, rng);
            if (chosen is not null)
            {
                (toolDescriptions ??= new(StringComparer.OrdinalIgnoreCase))[tool] = chosen;
            }
        }

        List<Skill>? skills = null;
        foreach (string name in SkillNames(ancestor, x, y))
        {
            string? desc = Pick(SkillDesc(ancestor, name), SkillDesc(x, name), SkillDesc(y, name), scoreX, scoreY, rng);
            string? body = Pick(SkillBody(ancestor, name), SkillBody(x, name), SkillBody(y, name), scoreX, scoreY, rng);
            if (desc is null || body is null)
            {
                // Defensive: skill absent from the chosen lineage; fall back to any present definition.
                Skill? present = Find(x, name) ?? Find(y, name) ?? Find(ancestor, name);
                if (present is null)
                {
                    continue;
                }

                desc ??= present.Description;
                body ??= present.Body;
            }

            (skills ??= []).Add(new Skill(name, desc, body));
        }

        return ancestor with
        {
            Instructions = instructions,
            ToolDescriptions = toolDescriptions ?? ancestor.ToolDescriptions,
            Skills = skills is null ? ancestor.Skills : [.. skills]
        };
    }

    // Sample a mergeable triplet (i, j, ancestor) from the Pareto frontier, mirroring
    // find_common_ancestor_pair: two distinct frontier members that are not ancestors of each other,
    // a shared ancestor they BOTH outscore that changed different components and wasn't merged before.
    public static MergeAttempt? TryFind(
        IReadOnlyList<ChatOptionsOverlay> overlays,
        IReadOnlyList<IReadOnlyList<int>> parents,
        IReadOnlyList<double> aggScores,
        IReadOnlyList<int> frontier,
        IReadOnlyList<string> toolNames,
        ISet<(int, int, int)> alreadyMerged,
        Random rng,
        int maxAttempts = 10)
    {
        int[] candidates = [.. frontier.Distinct()];
        if (candidates.Length < 2)
        {
            return null;
        }

        for (int attempt = 0; attempt < maxAttempts; attempt++)
        {
            int i = candidates[rng.Next(candidates.Length)];
            int j = candidates[rng.Next(candidates.Length)];
            if (i == j)
            {
                continue;
            }

            if (j < i)
            {
                (i, j) = (j, i);
            }

            HashSet<int> ai = Ancestors(i, parents);
            HashSet<int> aj = Ancestors(j, parents);
            if (ai.Contains(j) || aj.Contains(i))
            {
                continue;
            }

            List<int> common = [];
            foreach (int anc in ai)
            {
                if (!aj.Contains(anc))
                {
                    continue;
                }

                if (alreadyMerged.Contains((i, j, anc)))
                {
                    continue;
                }

                if (aggScores[anc] > aggScores[i] || aggScores[anc] > aggScores[j])
                {
                    continue;
                }

                if (!HasDesirablePredictors(overlays[anc], overlays[i], overlays[j], toolNames))
                {
                    continue;
                }

                common.Add(anc);
            }

            if (common.Count == 0)
            {
                continue;
            }

            int ancestor = WeightedPick(common, aggScores, rng);
            ChatOptionsOverlay child = Crossover(
                overlays[ancestor], overlays[i], overlays[j], aggScores[i], aggScores[j], toolNames, rng);
            return new MergeAttempt(child, i, j, ancestor);
        }

        return null;
    }

    private static string? Pick(string? a, string? x, string? y, double scoreX, double scoreY, Random rng)
    {
        bool ax = string.Equals(a, x, StringComparison.Ordinal);
        bool ay = string.Equals(a, y, StringComparison.Ordinal);
        if ((ax || ay) && !string.Equals(x, y, StringComparison.Ordinal))
        {
            return ax ? y : x;
        }

        if (!ax && !ay)
        {
            return scoreX > scoreY ? x : scoreY > scoreX ? y : rng.Next(2) == 0 ? x : y;
        }

        return x;
    }

    private static IEnumerable<(string? A, string? X, string? Y)> ComponentValues(
        ChatOptionsOverlay a, ChatOptionsOverlay x, ChatOptionsOverlay y, IReadOnlyList<string> toolNames)
    {
        yield return (a.Instructions, x.Instructions, y.Instructions);
        foreach (string tool in toolNames)
        {
            yield return (Desc(a, tool), Desc(x, tool), Desc(y, tool));
        }

        foreach (string name in SkillNames(a, x, y))
        {
            yield return (SkillDesc(a, name), SkillDesc(x, name), SkillDesc(y, name));
            yield return (SkillBody(a, name), SkillBody(x, name), SkillBody(y, name));
        }
    }

    private static int WeightedPick(List<int> ids, IReadOnlyList<double> aggScores, Random rng)
    {
        double total = ids.Sum(id => Math.Max(aggScores[id], 0));
        if (total <= 0)
        {
            return ids[rng.Next(ids.Count)];
        }

        double threshold = rng.NextDouble() * total;
        double cumulative = 0;
        foreach (int id in ids)
        {
            cumulative += Math.Max(aggScores[id], 0);
            if (threshold < cumulative)
            {
                return id;
            }
        }

        return ids[^1];
    }

    private static string? Desc(ChatOptionsOverlay o, string tool) =>
        o.ToolDescriptions is not null && o.ToolDescriptions.TryGetValue(tool, out string? v) ? v : null;

    private static Skill? Find(ChatOptionsOverlay o, string name) =>
        o.Skills?.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    private static string? SkillDesc(ChatOptionsOverlay o, string name) => Find(o, name)?.Description;

    private static string? SkillBody(ChatOptionsOverlay o, string name) => Find(o, name)?.Body;

    private static IEnumerable<string> SkillNames(ChatOptionsOverlay a, ChatOptionsOverlay x, ChatOptionsOverlay y)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        foreach (ChatOptionsOverlay o in new[] { a, x, y })
        {
            if (o.Skills is null)
            {
                continue;
            }

            foreach (Skill s in o.Skills)
            {
                names.Add(s.Name);
            }
        }

        return names;
    }
}
