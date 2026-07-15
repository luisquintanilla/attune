#:property UserSecretsId=Attune.Local.Spike
#:project ../Attune.Core/Attune.Core.csproj
#:package Azure.AI.OpenAI@2.9.0-beta.1
#:package Azure.Identity@1.21.0
#:package Microsoft.Extensions.AI@10.7.0
#:package Microsoft.Extensions.AI.OpenAI@10.7.0

// Attune sample 09 - Model selection (LIVE, needs Azure OpenAI).
//
// The Foundry "model_search_space" target: holding the instruction/tools/skills fixed,
// evaluate the SAME task across several model deployments and pick the best quality-to-cost
// option. Cost is TOKENS (Attune's cost proxy - no dollars); the objective is
//   quality - lambda * normalizedTokens   (lambda = 0 -> pure quality).
// The full quality-vs-tokens table is printed so you can apply your own token->$ mapping.
//
// Prerequisites: `az login`, the three Attune.Local.Spike user-secrets, and - to actually
// search - a comma-separated AzureOpenAI:SystemDeployments secret, e.g.:
//   dotnet user-secrets set "AzureOpenAI:SystemDeployments" "gpt-4.1-mini,gpt-4.1" --id Attune.Local.Spike
// Run from the repo root:
//   dotnet run samples/09-model-selection.cs

using Attune.Core;
using Azure.AI.OpenAI;
using Azure.Identity;
using Microsoft.Extensions.AI;

// lambda trades quality against tokens. 0 = pick the highest quality regardless of cost;
// larger values prefer cheaper (fewer-token) models when quality is close.
const double Lambda = 0.3;
const string UserSecretsId = "Attune.Local.Spike";

AttuneSettings settings = AttuneSettings.Load(UserSecretsId);
Console.WriteLine($"judge={settings.JudgeDeployment} deployments=[{string.Join(", ", settings.SystemDeployments)}]");

if (settings.SystemDeployments.Count < 2)
{
    Console.WriteLine(
        "\nOnly one system deployment is configured, so there is nothing to search. Set a few:\n" +
        "  dotnet user-secrets set \"AzureOpenAI:SystemDeployments\" \"gpt-4.1-mini,gpt-4.1\" --id Attune.Local.Spike\n" +
        "The sample will still run and report the single deployment.");
}

AzureOpenAIClient azure = new(settings.Endpoint, new DefaultAzureCredential());
using IChatClient judge = azure.GetChatClient(settings.JudgeDeployment).AsIChatClient();

// The pool lazily builds + caches one IChatClient per candidate deployment. The harness resolves
// the system client from each candidate overlay's Model via this pool; the judge stays fixed.
using var pool = new SystemClientPool(
    deployment => azure.GetChatClient(deployment).AsIChatClient(),
    settings.SystemDeployment);

// Small grounded-QA set (model selection varies the MODEL, not the data). All items are used.
const string dataset = """
[
  { "id": "photosynthesis",
    "question": "What do plants primarily use to make food during photosynthesis?",
    "groundingContext": "During photosynthesis, plants use sunlight, water, and carbon dioxide to produce glucose and oxygen.",
    "referenceAnswer": "They use sunlight, water, and carbon dioxide to make glucose and release oxygen. [context]" },
  { "id": "comet-tail",
    "question": "Why does a comet's tail point away from the Sun?",
    "groundingContext": "A comet's tail is pushed outward by the solar wind and radiation pressure, so it always points away from the Sun regardless of the comet's direction of travel.",
    "referenceAnswer": "Because the solar wind and radiation pressure push it outward, so it always points away from the Sun. [context]" },
  { "id": "antibiotics",
    "question": "Why should antibiotics not be used to treat viral infections?",
    "groundingContext": "Antibiotics kill bacteria, but they have no effect on viruses. Using them for viral infections does not help and can promote antibiotic resistance.",
    "referenceAnswer": "Because antibiotics only kill bacteria, not viruses, and misuse can promote resistance. [context]" }
]
""";

string path = Path.Combine(Path.GetTempPath(), $"attune-model-{Guid.NewGuid():N}.json");
await File.WriteAllTextAsync(path, dataset);
IReadOnlyList<ScenarioExample> examples = await ScenarioLoader.LoadAsync(path);
File.Delete(path);
Console.WriteLine($"examples={examples.Count} lambda={Lambda}\n");

// A known-good fixed instruction (the thing model selection holds constant).
ChatOptionsOverlay baseOverlay = new(
    Instructions: "Answer the question using ONLY the supplied context. Be concise, include the specific fact requested, and end with the literal marker [context]. If the context lacks the answer, say so.");

var harness = new EvaluationHarness(pool, judge);
var optimizer = new ModelSelectionOptimizer(harness, Lambda);
ModelSelectionResult result = await optimizer.OptimizeAsync(baseOverlay, settings.SystemDeployments, examples);

ModelSelectionOptimizer.PrintTable(result, Lambda);

Console.WriteLine($"\nApply the winning model to the overlay: overlay.Model = \"{result.Winner.Deployment}\"");
Console.WriteLine("Tokens are the cost proxy; map tokens -> $ with your own per-1K price table.");
