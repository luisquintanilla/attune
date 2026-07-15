# Attune samples

Standalone .NET 10 file-based apps, each showcasing one Attune feature. They share the
`Attune.Core` library through a `#:project` reference, so run them from the **repository
root**:

```bash
dotnet run samples/01-overlay-roundtrip.cs
```

Samples 01–03 are **offline** and need no cloud access. Samples 04–08 are **live** and
call Azure OpenAI.

| # | Sample | What it shows | Needs Azure? |
| --- | --- | --- | :---: |
| 01 | `01-overlay-roundtrip.cs` | Build a `ChatOptionsOverlay`, project it onto `ChatOptions`, save/load it, and verify the round-trip is lossless | No |
| 02 | `02-logging-middleware.cs` | Wrap an inline stub `IChatClient` with the built-in `UseLogging()` middleware to log the full request/response messages | No |
| 03 | `03-custom-evaluators.cs` | Author/run the custom `ConsoleSignalsEvaluator` and `ExpectedToolEvaluator` against canned responses (no judge model) | No |
| 04 | `04-instruction-optimization.cs` | Stage 1: reflectively optimize the system instruction, reporting on a held-out validation split | Yes |
| 05 | `05-tool-optimization.cs` | Stage 2: optimize tool descriptions against generic distractor tools | Yes |
| 06 | `06-apply-optimized-overlay.cs` | Load a saved overlay and apply it to a fresh function-invoking client for a grounded, tool-using answer | Yes |
| 07 | `07-full-pipeline.cs` | The end-to-end two-stage pipeline (the former root `run.cs`) | Yes |
| 08 | `08-otel-observability.cs` | Wrap a client with the built-in `UseOpenTelemetry()` middleware (`EnableSensitiveData`) + a console exporter to capture the trace and the chat-history trajectory of a tool-using call | Yes |

## Prerequisites for the live samples (04–08)

- **.NET 10 SDK**
- **`az login`** — authentication uses `DefaultAzureCredential`
- The three `Attune.Local.Spike` user secrets:

```bash
dotnet user-secrets set AzureOpenAI:Endpoint "<endpoint>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:SystemDeployment "<chat-deployment>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:JudgeDeployment "<judge-deployment>" --id Attune.Local.Spike
```

Samples 04–06 use tiny inline datasets and clean up any temp files they write. Sample 07
reads the repository datasets (`scenarios.json` / `tool-scenarios.json`) and writes the
git-ignored `optimized*.json` / `scoreboard*.md` artifacts, so run it from the repository
root. Sample 08 makes a single tool-using call and writes nothing; it additionally pulls the
`OpenTelemetry` + `OpenTelemetry.Exporter.Console` packages to print spans to the console.
