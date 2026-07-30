using System.Text.Json.Serialization;

namespace Attune.Core;

[JsonSourceGenerationOptions(
    WriteIndented = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ChatOptionsOverlay))]
[JsonSerializable(typeof(Skill))]
[JsonSerializable(typeof(Skill[]))]
[JsonSerializable(typeof(ScenarioExample[]))]
[JsonSerializable(typeof(ToolScenarioExample[]))]
[JsonSerializable(typeof(SkillScenarioExample[]))]
[JsonSerializable(typeof(UnifiedScenario[]))]
[JsonSerializable(typeof(BfclToolSpec[]))]
[JsonSerializable(typeof(BehaviorTaxonomy))]
internal sealed partial class AttuneJsonContext : JsonSerializerContext;
