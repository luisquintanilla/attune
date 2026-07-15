using System.Collections.Concurrent;
using Microsoft.Extensions.AI;

namespace Attune.Core;

// Resolves the system IChatClient for a candidate's chosen Model (deployment). The factory is
// supplied by the caller (which owns the Azure client), so Attune.Core stays provider-agnostic.
// Clients are built lazily and cached per deployment name. When a candidate has no Model, the
// default deployment is used.
public sealed class SystemClientPool(Func<string, IChatClient> factory, string defaultDeployment, bool ownsClients = true) : IDisposable
{
    private readonly ConcurrentDictionary<string, IChatClient> _clients = new(StringComparer.OrdinalIgnoreCase);

    public string DefaultDeployment { get; } = defaultDeployment;

    public IChatClient Get(string? deployment)
    {
        string name = string.IsNullOrWhiteSpace(deployment) ? DefaultDeployment : deployment!;
        return _clients.GetOrAdd(name, factory);
    }

    // A trivial pool that always returns the same client regardless of Model. Preserves the
    // single-deployment path for the samples/optimizers that don't search over models. The pool
    // does not own the client (the caller keeps its `using`).
    public static SystemClientPool Single(IChatClient client) =>
        new(_ => client, string.Empty, ownsClients: false);

    public void Dispose()
    {
        if (!ownsClients)
        {
            return;
        }

        foreach (IChatClient client in _clients.Values.Distinct())
        {
            client.Dispose();
        }
    }
}
