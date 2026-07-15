#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0
#:package OpenTelemetry@1.16.0
#:package OpenTelemetry.Exporter.Console@1.16.0

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;
using OpenTelemetry;
using OpenTelemetry.Trace;

// Attune sample 08 - OpenTelemetry tracing + trajectory capture (LIVE, needs Azure OpenAI).
//
// Instead of a hand-rolled observer, Microsoft.Extensions.AI ships UseOpenTelemetry(), which
// emits GenAI-semantic spans for every model call. With EnableSensitiveData = true it also
// records the actual message content (system / user / assistant tool-call / tool-result /
// final answer) on the span - i.e. the chat-history "trajectory". We wire an OpenTelemetry
// SDK TracerProvider with a console exporter and make ONE tool-using call so you can read the
// captured trace end-to-end. This is the idiomatic replacement for Attune's earlier bespoke
// "ObservedChatClient"; see the repo README "Design notes".
//
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets. Run from the
// repo root: dotnet run samples/08-otel-observability.cs

const string UserSecretsId = "Attune.Local.Spike";
const string SourceName = "Attune.Samples.Otel";

AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment}");

// The OpenTelemetry pipeline: listen to the ActivitySource the middleware emits on and
// print each span (with its gen_ai.* tags/events) to the console.
using TracerProvider tracer = Sdk.CreateTracerProviderBuilder()
    .AddSource(SourceName)
    .AddConsoleExporter()
    .Build();

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());

// UseFunctionInvocation lets the model actually call the tool; UseOpenTelemetry emits the
// spans, and EnableSensitiveData records the message content (the trajectory).
using IChatClient client = new ChatClientBuilder(
        azure.GetChatClient(settings.SystemDeployment).AsIChatClient())
    .UseFunctionInvocation()
    .UseOpenTelemetry(sourceName: SourceName, configure: o => o.EnableSensitiveData = true)
    .Build();

// One tool-using overlay applied via the same seam samples 01/06 use.
ToolRegistry registry = ToolRegistry.CreateDefault();
var overlay = new ChatOptionsOverlay(
    Instructions: "You answer questions about cities. Call a tool when one applies, then answer in one sentence and end with the marker [context].",
    ToolDescriptions: new Dictionary<string, string>
    {
        ["lookup_population"] = "Return the population count for a given place name.",
    },
    EnabledTools: ["lookup_population"],
    ToolChoice: "auto");

IReadOnlyList<AITool> tools = registry.BuildTools(overlay);
ChatOptions options = overlay.ToChatOptions(tools, ToolRegistry.ResolveToolMode(overlay.ToolChoice));

var messages = new[] { new ChatMessage(ChatRole.User, "How many people live in Metroville?") };
ChatResponse response = await client.GetResponseAsync(messages, options);

Console.WriteLine($"\nfinal answer: {response.Text}");
Console.WriteLine("\n(Above: the console exporter printed one Activity per model call; with");
Console.WriteLine("EnableSensitiveData the gen_ai.* events carry the full message trajectory.)");
