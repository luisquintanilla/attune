# Attune samples

Standalone .NET 10 file-based apps, each showcasing one Attune feature. They share the
`Attune.Core` library through a `#:project` reference, so run them from the **repository
root**:

```bash
dotnet run samples/01-overlay-roundtrip.cs
```

Samples 01–03 are **offline** and need no cloud access. Samples 04–10 and 12 are
**live** and call Azure OpenAI. Sample 11 is **offline** as well.

| # | Sample | What it shows | Needs Azure? |
| --- | --- | --- | :---: |
| 01 | `01-overlay-roundtrip.cs` | Build a `ChatOptionsOverlay`, project it onto `ChatOptions`, save/load it, and verify the round-trip is lossless | No |
| 02 | `02-logging-middleware.cs` | Wrap an inline stub `IChatClient` with the built-in `UseLogging()` middleware to log the full request/response messages | No |
| 03 | `03-custom-evaluators.cs` | Author/run the custom `ConsoleSignalsEvaluator` and `ExpectedToolEvaluator` against canned responses (no judge model) | No |
| 04 | `04-instruction-optimization.cs` | Target 1: reflectively optimize the system instruction, reporting on a held-out validation split | Yes |
| 05 | `05-tool-optimization.cs` | Target 2: optimize tool descriptions against generic distractor tools | Yes |
| 06 | `06-apply-optimized-overlay.cs` | Load a saved overlay and apply it to a fresh function-invoking client for a grounded, tool-using answer | Yes |
| 08 | `08-otel-observability.cs` | Wrap a client with the built-in `UseOpenTelemetry()` middleware (`EnableSensitiveData`) + a console exporter to capture the trace and the chat-history trajectory of a tool-using call | Yes |
| 09 | `09-model-selection.cs` | Target 3: evaluate the same task across several model deployments and pick the best quality-to-cost option (cost = tokens) | Yes |
| 10 | `10-skill-optimization.cs` | Target 4: optimize reusable **skills** — improve a weak skill body and **discover** a brand-new skill — with progressive-disclosure activation | Yes |
| 11 | `11-foundry-config-export.cs` | Project one overlay (all four targets) into Foundry's `.agent_configs/<agent>/` layout — `metadata.yaml` + `instructions.md` + `tools.json` + `skills/<name>/SKILL.md` | No |
| 12 | `12-full-optimization.cs` | Unified all-in-one optimization (mini-GEPA): optimizes instructions + tool descriptions + skills together over ONE dataset with ONE multi-objective rubric, then a separate model sweep — writing ONE `optimized.json` + ONE `scoreboard.md`. LIVE (needs Azure OpenAI); run from repo root: `dotnet run samples/12-full-optimization.cs` | Yes |

## Prerequisites for the live samples (04–10, 12)

- **.NET 10 SDK**
- **`az login`** — authentication uses `DefaultAzureCredential`
- The three `Attune.Local.Spike` user secrets:

```bash
dotnet user-secrets set AzureOpenAI:Endpoint "<endpoint>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:SystemDeployment "<chat-deployment>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:JudgeDeployment "<judge-deployment>" --id Attune.Local.Spike
```

Samples 04–06 use tiny inline datasets and clean up any temp files they write. Sample 08
makes a single tool-using call and writes nothing; it additionally pulls the `OpenTelemetry` +
`OpenTelemetry.Exporter.Console` packages to print spans to the console. Sample 12 reads the
repository unified dataset and writes the git-ignored `optimized.json` / `scoreboard.md`
artifacts, so run it from the repository root.

Sample 09 searches a **model space**: set an optional comma-separated `AzureOpenAI:SystemDeployments`
secret (otherwise it falls back to the single `SystemDeployment` and has nothing to compare):

```bash
dotnet user-secrets set "AzureOpenAI:SystemDeployments" "gpt-4.1-mini,gpt-4.1" --id Attune.Local.Spike
```

Sample 10 reads the repository-root `skill-scenarios.json` (population items a baseline skill
covers, plus elevation items no baseline skill covers — the discovery target), so run it from
the repository root too.

Sample 11 is **offline** and self-contained: it writes a Foundry `.agent_configs/` tree to a
temp directory, prints it, and cleans up. Run it from anywhere.

