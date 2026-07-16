namespace Attune.Core;

// Tracks a fixed-axis population of candidate scores for mini-GEPA parent selection.
// GEPA needs the per-instance winners, not only the best aggregate candidate, so this keeps
// every member's aligned score vector and derives the frontier from instance-level leadership.
public sealed class ParetoPopulation
{
    private const double Epsilon = 1e-9;

    private readonly Dictionary<string, int> instanceIndex;
    private readonly Dictionary<int, double[]> members = [];
    private readonly int instanceCount;

    public ParetoPopulation(IReadOnlyList<string> instanceIds)
    {
        instanceIndex = new Dictionary<string, int>(StringComparer.Ordinal);

        for (int i = 0; i < instanceIds.Count; i++)
        {
            instanceIndex[instanceIds[i]] = i;
        }

        instanceCount = instanceIds.Count;
    }

    public int Count => members.Count;

    public void Add(int memberId, IReadOnlyDictionary<string, double> perInstanceScores)
    {
        double[] scores = new double[instanceCount];
        foreach ((string instanceId, double score) in perInstanceScores)
        {
            if (instanceIndex.TryGetValue(instanceId, out int index))
            {
                scores[index] = score;
            }
        }

        members[memberId] = scores;
    }

    public IReadOnlyList<double> BestPerInstance()
    {
        double[] best = new double[instanceCount];
        if (members.Count == 0)
        {
            return best;
        }

        Array.Fill(best, double.NegativeInfinity);
        foreach (double[] scores in members.Values)
        {
            for (int i = 0; i < best.Length; i++)
            {
                best[i] = Math.Max(best[i], scores[i]);
            }
        }

        return best;
    }

    public IReadOnlyList<int> Frontier()
    {
        double[] best = [.. BestPerInstance()];
        SortedSet<int> frontier = [];

        foreach ((int memberId, double[] scores) in members)
        {
            for (int i = 0; i < scores.Length; i++)
            {
                if (scores[i] >= best[i] - Epsilon)
                {
                    frontier.Add(memberId);
                    break;
                }
            }
        }

        return [.. frontier];
    }

    public int SampleParent(Random random)
    {
        if (members.Count == 0)
        {
            throw new InvalidOperationException("Cannot sample from an empty population.");
        }

        double[] best = [.. BestPerInstance()];
        List<(int MemberId, int Weight)> weights = [];
        int totalWeight = 0;

        foreach ((int memberId, double[] scores) in members)
        {
            int weight = 0;
            for (int i = 0; i < scores.Length; i++)
            {
                if (scores[i] >= best[i] - Epsilon)
                {
                    weight++;
                }
            }

            weights.Add((memberId, weight));
            totalWeight += weight;
        }

        if (totalWeight == 0)
        {
            int index = random.Next(members.Count);
            return members.Keys.ElementAt(index);
        }

        double threshold = random.NextDouble() * totalWeight;
        double cumulative = 0.0;
        foreach ((int memberId, int weight) in weights)
        {
            cumulative += weight;
            if (threshold < cumulative)
            {
                return memberId;
            }
        }

        return weights[^1].MemberId;
    }
}
