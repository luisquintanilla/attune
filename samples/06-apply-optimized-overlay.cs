#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 06 - apply an optimized overlay to a fresh client (LIVE, needs Azure).
//
// This closes the loop: an optimizer produces a ChatOptionsOverlay (instructions + tool
// descriptions + enabled tools + tool-choice); you save it, and later a *fresh* client
// loads and applies it. Here we save a known-good overlay, reload it, project it onto a
// ChatOptions (with tools built from the registry), and let the function-invoking client
// actually call the tool and produce a grounded final answer.
//
// Prerequisites: `az login`, plus the three Attune.Local.Spike user-secrets. Run from
// the repo root: dotnet run samples/06-apply-optimized-overlay.cs

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

const string UserSecretsId = "Attune.Local.Spike";
AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"system={settings.SystemDeployment}");

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());

// A fresh client with automatic tool calling, so the applied overlay produces a real,
// grounded answer end-to-end.
using IChatClient system = new ChatClientBuilder(
        azure.GetChatClient(settings.SystemDeployment).AsIChatClient())
    .UseFunctionInvocation()
    .Build();

// A "known-good" overlay, as an optimizer would have produced and saved.
var optimized = new ChatOptionsOverlay(
    Instructions: "You answer questions about cities. Call a tool when one applies, then answer in one sentence and end with the marker [context].",
    ToolDescriptions: new Dictionary<string, string>
    {
        ["lookup_population"] = "Return the population count for a given place name.",
        ["get_timezone"] = "Return the UTC timezone for a given city name.",
        ["convert_distance"] = "Convert a numeric distance between km, miles, and meters.",
    },
    EnabledTools: ["lookup_population", "get_timezone", "convert_distance"],
    ToolChoice: "auto");

// Save, then reload from disk on the "fresh" side to prove the artifact is portable.
string path = Path.Combine(Path.GetTempPath(), $"attune-optimized-{Guid.NewGuid():N}.json");
await optimized.SaveAsync(path);
ChatOptionsOverlay deployed = await ChatOptionsOverlay.LoadAsync(path);
File.Delete(path);

// Apply the overlay: build the enabled tools from the registry and resolve the mode.
ToolRegistry registry = ToolRegistry.CreateDefault();
IReadOnlyList<AITool> tools = registry.BuildTools(deployed);
ChatOptions options = deployed.ToChatOptions(tools, ToolRegistry.ResolveToolMode(deployed.ToolChoice));
Console.WriteLine($"applied overlay: tools=[{string.Join(", ", tools.Select(t => t.Name))}] instructions=\"{deployed.Instructions}\"");

var messages = new[] { new ChatMessage(ChatRole.User, "How many people live in Metroville?") };
ChatResponse response = await system.GetResponseAsync(messages, options);

Console.WriteLine($"\nfinal answer: {response.Text}");
