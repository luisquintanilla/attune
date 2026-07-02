using System.Text.Json.Serialization;

namespace Attune.Core;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ChatOptionsOverlay))]
[JsonSerializable(typeof(ScenarioExample[]))]
[JsonSerializable(typeof(ToolScenarioExample[]))]
internal sealed partial class AttuneJsonContext : JsonSerializerContext;
