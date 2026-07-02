# Attune

## What it is

Attune is a local .NET spike for reflectively optimizing an `IChatClient` `ChatOptions` overlay. It runs candidate overlays against local scenarios and scores them with Microsoft.Extensions.AI.Evaluation.

This is an experiment, not a supported package.

## Prerequisites

- .NET 10 SDK
- An Azure OpenAI endpoint plus chat and judge deployments

## Setup

Configure local user secrets with placeholder values:

```bash
dotnet user-secrets set AzureOpenAI:Endpoint "<placeholder-endpoint>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:SystemDeployment "<placeholder-chat-deployment>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:JudgeDeployment "<placeholder-judge-deployment>" --id Attune.Local.Spike
```

Authentication uses `DefaultAzureCredential`, so run `az login` first if needed.

## Run

```bash
dotnet build Attune.Core/Attune.Core.csproj
dotnet run run.cs
```

The run prints before/after scores and writes local artifacts such as `optimized.json`, `optimized-tools.json`, `scoreboard.md`, and `scoreboard-tools.md`. These files are ignored by git.

## Optimization stages

Attune runs in two stages:

1. **Stage 1: instruction optimization** tunes the serializable `ChatOptions` overlay instructions for short grounded QA scenarios.
2. **Stage 2: tool description optimization** starts from the Stage 1 instructions, then rewrites local tool descriptions so the model selects the right tool for each question.

If `tool-scenarios.json` is present, the run continues into Stage 2. Remove or rename `tool-scenarios.json` to run Stage 1 only.

## Verified results

| Stage | Focus | Baseline | Optimized |
| --- | --- | ---: | ---: |
| Stage 1 | Instructions | 0.621 | 0.867 |
| Stage 2 | Tool descriptions | 0.838 | 0.950 |

Stage 2 uses a deterministic expected-tool check plus `ToolCallAccuracyEvaluator` and `TaskAdherenceEvaluator` from Microsoft.Extensions.AI.Evaluation.
