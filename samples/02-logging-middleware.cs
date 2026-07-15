#:project ../Attune.Core/Attune.Core.csproj
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.Logging.Console@10.0.0

using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

// Attune sample 02 - built-in UseLogging() middleware (OFFLINE, no Azure).
//
// Microsoft.Extensions.AI ships composable IChatClient middleware. UseLogging() wraps any
// client and logs the full request (messages + options) and response through a standard
// ILoggerFactory - no hand-rolled decorator required. Here we wrap a canned stub so you
// can see the seam without spending tokens. This replaces Attune's earlier bespoke
// "ObservedChatClient"; see the repo README "Design notes" for the why.

using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder
    .SetMinimumLevel(LogLevel.Trace)  // Trace shows the full message content; Debug shows the invocation only.
    .AddConsole());

using IChatClient stub = new CannedChatClient();
using IChatClient client = new ChatClientBuilder(stub)
    .UseLogging(loggerFactory)
    .Build();

var messages = new[] { new ChatMessage(ChatRole.User, "How many people live in Metroville?") };
ChatResponse response = await client.GetResponseAsync(messages);

Console.WriteLine($"\nresponse text : {response.Text}");

// An inline canned IChatClient: returns a fixed grounded answer plus usage numbers.
sealed class CannedChatClient : IChatClient
{
    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var message = new ChatMessage(ChatRole.Assistant, "Metroville has 812,000 residents. [context]");
        var response = new ChatResponse(message)
        {
            Usage = new UsageDetails
            {
                InputTokenCount = 42,
                OutputTokenCount = 11,
                TotalTokenCount = 53,
            },
        };

        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ChatResponse response = await GetResponseAsync(messages, options, cancellationToken);
        yield return new ChatResponseUpdate(ChatRole.Assistant, response.Text);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
