using System.Diagnostics;
using Microsoft.Extensions.AI;

namespace Attune.Core;

public sealed class ObservedChatClient(IChatClient inner, string modelLabel, TextWriter? log = null) : IChatClient
{
    private readonly TextWriter _log = log ?? Console.Out;

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        ChatResponse response = await inner.GetResponseAsync(messages, options, cancellationToken);
        stopwatch.Stop();

        bool cited = response.Text.Contains("[context]", StringComparison.OrdinalIgnoreCase);
        string usage = response.Usage is null
            ? "tokens=n/a"
            : $"tokens=in:{response.Usage.InputTokenCount?.ToString() ?? "?"} out:{response.Usage.OutputTokenCount?.ToString() ?? "?"} total:{response.Usage.TotalTokenCount?.ToString() ?? "?"}";

        await _log.WriteLineAsync($"observe model={modelLabel} latency_ms={stopwatch.ElapsedMilliseconds} {usage} cited={cited.ToString().ToLowerInvariant()}");
        return response;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (ChatResponseUpdate update in inner.GetStreamingResponseAsync(messages, options, cancellationToken))
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => inner.GetService(serviceType, serviceKey);

    public void Dispose() => inner.Dispose();
}
