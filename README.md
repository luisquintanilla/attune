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

The full two-stage pipeline is a standalone file-based app under [`samples/`](samples/README.md):

```bash
dotnet build Attune.Core/Attune.Core.csproj
dotnet run samples/07-full-pipeline.cs
```

Run it from the repository root: it reads `scenarios.json` / `tool-scenarios.json` and writes local artifacts such as `optimized.json`, `optimized-tools.json`, `scoreboard.md`, and `scoreboard-tools.md`. These files are ignored by git.

## Samples

The [`samples/`](samples/README.md) directory holds focused, standalone .NET 10 file-based apps — three **offline** (no Azure) primitives and four **live** samples — each showcasing one feature, from the overlay artifact through the full optimization pipeline. See [`samples/README.md`](samples/README.md) for the index and run commands.

## Optimization stages

Attune runs in two stages, and both **optimize on a training split and report on a held-out validation split**, so the headline numbers are not measured on the data the optimizer tuned against. Tag any scenario with `"split": "validation"` to hold it out; everything else is training data.

1. **Stage 1: instruction optimization** tunes the serializable `ChatOptions` overlay instructions for short grounded QA scenarios. The scenario set includes deliberate *hard/negative* items whose context does **not** contain the asked-for fact, so the evaluators can tell a faithful "the context does not state it" answer apart from a confident hallucination.
2. **Stage 2: tool description optimization** starts from the Stage 1 instructions, then rewrites local tool descriptions so the model selects the right tool and extracts correct parameters. The registry also exposes generic *distractor* tools (`lookup_stat`, `convert_units`, `get_city_info`) next to the specific ones.

If `tool-scenarios.json` is present, the run continues into Stage 2. Remove or rename `tool-scenarios.json` to run Stage 1 only.

## Scoring

Stage 1 scores each answer with a composite: **Equivalence** (answer vs reference — the primary discriminating signal) + **F1** + a required **`[context]` citation** + a small **latency** term, with **Groundedness demoted to a hallucination guardrail** that only subtracts when an answer drifts off the supplied context. Groundedness sits at ~5/5 on easy grounded items, so weighting it directly added no optimization signal; the guardrail instead bites on the hard/negative items.

Stage 2 scores with a deterministic expected-tool check plus `ToolCallAccuracyEvaluator` and `TaskAdherenceEvaluator` from Microsoft.Extensions.AI.Evaluation.

## Verified results (held-out validation)

| Stage | Focus | Baseline | Optimized |
| --- | --- | ---: | ---: |
| Stage 1 | Instructions | 0.682 | 0.898 |
| Stage 2 | Tool descriptions | 0.863 | 0.938 |

Numbers are measured on the held-out validation split and vary run to run with a live judge. What actually moves:

- **Stage 1**: the optimized instruction reliably adds the `[context]` citation (0% → 100% on the held-out set) and answers the hard/negative items by stating the context does not contain the fact instead of guessing. On the training split, baseline Equivalence/Groundedness are ~4.5/4.75 (pulled down by the hard items) and rise to ~5.0 after optimization.
- **Stage 2**: with informative tool *names*, a capable model already selects the correct tool ~100% of the time — even from vague default descriptions and with distractors present — so expected-tool rate is not the bottleneck. The measurable, held-out win is **task adherence** (faithful tool use / parameter extraction), which improves from ~2.25 to ~3.75 (of 5).

## Design notes

### Why an overlay instead of raw `ChatOptions`?

The optimizer's job is to search over a small set of *decision variables* — the system instruction, per-tool descriptions, which tools are enabled, and the tool-choice mode — and to persist the winner as a reviewable artifact. `ChatOptionsOverlay` is exactly that: a small, serializable record that `ToChatOptions()` projects onto a real `ChatOptions`. It is not a replacement for `ChatOptions` — it *produces* one.

Raw `ChatOptions` doesn't fit that role:

- **It isn't serializable as a decision.** `ChatOptions.Tools` is a list of `AITool` / `AIFunction` instances, each wrapping a live .NET delegate — you can't round-trip that to JSON, diff it in a PR, or hand it to a fresh process. The overlay stores only tool *names* + *descriptions* and re-binds the implementations from `ToolRegistry` at apply time (see sample 06).
- **It mixes the search space with fixed decoding.** Temperature, seed, and max tokens are held constant inside `ToChatOptions()` so candidates stay comparable; they are not what the optimizer tunes. Keeping them out of the search space is deliberate.
- **Stage 2 tunes descriptions, not implementations.** The overlay carries `ToolDescriptions` while the actual functions live in `ToolRegistry`, so optimizing "how a tool is described to the model" never risks changing "what the tool does."

Honest caveat: the overlay duplicates a couple of fields that also exist on `ChatOptions` (instructions, tool-choice), and it fixes decoding rather than searching it. Both are intentional trade-offs for a serializable, reviewable, reproducible artifact.

### Observability vs. evaluation

Attune separates two concerns that are easy to conflate:

- **Observability** — what happened on the wire (latency, tokens, the message trajectory) — is handled by the **built-in `Microsoft.Extensions.AI` middleware**: `UseLogging()` for full request/response logging (sample 02) and `UseOpenTelemetry()` with `EnableSensitiveData` for GenAI-semantic spans plus the captured chat history (sample 08). These are richer and more idiomatic than a hand-rolled decorator, so an earlier bespoke `ObservedChatClient` was removed in favor of them.
- **Evaluation** — does the answer earn score? — lives in the evaluators and harness. The `[context]` citation check and latency are turned into *metrics* by `ConsoleSignalsEvaluator` and the harness's own stopwatch, independent of any logging middleware. Observability is for humans reading traces; evaluation is the signal the optimizer actually optimizes.
