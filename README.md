# Attune

## What it is

Attune is a local .NET spike for reflectively optimizing an `IChatClient` `ChatOptions` overlay. It runs candidate overlays against local scenarios and scores them with Microsoft.Extensions.AI.Evaluation. It optimizes four axes of the overlay — **instructions, tool descriptions, model selection, and skills** — in a small, standalone, file-based form. Those axes are analogous to the ones Microsoft Foundry's Agent Optimizer tunes.

This is an experiment, not a supported package.

## New to prompt optimization? Start here

If "reflectively optimizing an `IChatClient` overlay" doesn't mean much yet, that's exactly the reason
to read **[docs/concepts.md](docs/concepts.md)** first. It teaches the *why* and the *how* from scratch
— the problem, GEPA, evaluation hygiene, and the design rationale — with a diagram per idea. Then climb
the **[learning path](docs/learning-path.md)**, an offline-first tour of the samples.

**The 30-second mental model.** A language model's behavior is a function of a few *text* decision
variables: its **instructions**, its **tool descriptions**, its **model**, and its reusable **skills**
— the four axes Attune optimizes, analogous to those Azure AI Foundry's [Agent Optimizer](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview#optimization-targets)
tunes. Attune packs those into one serializable `ChatOptionsOverlay`, then runs a small **observe →
evaluate → optimize → deploy** loop that rewrites the overlay from evaluation feedback and reports the
winner on held-out data. The optimized overlay is a plain artifact you can diff in a PR and ship.

![The Attune optimization loop around one IChatClient: observe with Microsoft.Extensions.AI logging and
OpenTelemetry middleware, evaluate with Microsoft.Extensions.AI.Evaluation on a held-out split, optimize
with the GEPA reflect-mutate-evaluate-select loop that rewrites the overlay, and deploy by applying the
overlay to a live client and exporting Foundry configs — then measure again.](docs/assets/loop.svg)

Every leg of that loop is a sample you can run:

| Loop leg | What it does | Samples |
| --- | --- | --- |
| **Observe** | capture traces, tokens, the message trajectory | 02 (logging), 08 (OpenTelemetry) |
| **Evaluate** | turn responses into scores on a held-out split | 03 (custom evaluators), 04 / 05 (per-target) |
| **Optimize** | reflect on failures, rewrite the overlay | the GEPA loop; 12 (unified) |
| **Deploy** | apply the winning overlay | 06 (live client), 11 (Foundry export) |

**Docs:** [concepts.md](docs/concepts.md) (the why + the how) · [learning-path.md](docs/learning-path.md)
(samples as a tutorial ladder) · [composition.md](docs/composition.md) (composing with ASSERT + ACS —
measure / optimize / govern) · [methodology-bfcl.md](docs/methodology-bfcl.md) (the benchmark
ablation) · [samples/README.md](samples/README.md) (the sample index).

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

For model selection (sample 09), optionally set a comma-separated search space of deployments; it falls back to the single `SystemDeployment` when unset:

```bash
dotnet user-secrets set "AzureOpenAI:SystemDeployments" "<deployment-a>,<deployment-b>" --id Attune.Local.Spike
```

Authentication uses `DefaultAzureCredential`, so run `az login` first if needed.

## Run

The unified all-in-one optimizer is a LIVE sample (needs Azure OpenAI) under [`samples/`](samples/README.md):

```bash
dotnet build Attune.Core/Attune.Core.csproj
dotnet run samples/12-full-optimization.cs
```

Run it from the repository root: it optimizes instructions, tool descriptions, and skills together over one dataset with one multi-objective rubric, then runs a separate model sweep and writes one `optimized.json` plus one `scoreboard.md`. These files are ignored by git.

## Samples

The [`samples/`](samples/README.md) directory holds focused, standalone .NET 10 file-based apps — six **offline** (no Azure) samples and ten **live** ones — each showcasing one feature, from the overlay artifact through the four optimization targets, unified optimization, a Foundry `.agent_configs/` export, a two-arm BFCL benchmark ablation, and the ASSERT + ACS composition arc (samples 15–17; see [composition.md](docs/composition.md)). See [`samples/README.md`](samples/README.md) for the index and run commands.

## Optimization targets

Attune optimizes four axes of the overlay — analogous to the targets Microsoft Foundry's [Agent Optimizer](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview#optimization-targets) tunes — each mapped onto a serializable `ChatOptionsOverlay`:

| Foundry target | Foundry config | Attune | Sample |
| --- | --- | --- | --- |
| **Instruction tuning** — rewrite the system prompt | `instructions.md` | `ReflectiveOptimizer` → `overlay.Instructions` | 04 |
| **Tool optimization** — improve tool/param *descriptions* (not types/defaults) | `tools.json` | `ToolReflectiveOptimizer` → `overlay.ToolDescriptions` | 05 |
| **Model selection** — pick the best model for quality-to-cost | `model_search_space` | `ModelSelectionOptimizer` → `overlay.Model` | 09 |
| **Skill improvement** — refine each skill's *body* (descriptions fixed); also **discover** new skills | `skills/` (`SKILL.md`) | `SkillReflectiveOptimizer` → `overlay.Skills` | 10 |

Attune also mirrors Foundry's **two-model split**: the *evaluation* model that scores answers is Attune's judge client, and the *optimization* model that proposes candidates is Attune's reflector client.

Every target **optimizes on a training split and reports on a held-out validation split**, so the headline numbers are not measured on the data the optimizer tuned against. Tag any scenario with `"split": "validation"` to hold it out; everything else is training data.

1. **Instruction optimization** tunes the overlay instructions for short grounded QA scenarios. The scenario set includes deliberate *hard/negative* items whose context does **not** contain the asked-for fact, so the evaluators can tell a faithful "the context does not state it" answer apart from a confident hallucination.
2. **Tool description optimization** starts from the instructions, then rewrites local tool descriptions so the model selects the right tool and extracts correct parameters. The registry also exposes generic *distractor* tools (`lookup_stat`, `convert_units`, `get_city_info`) next to the specific ones.
3. **Model selection** holds the instruction/tools/skills fixed and evaluates the same scenarios across several model deployments, choosing the winner by a tunable objective `quality − λ·normalizedTokens`. Cost is measured in **tokens** (a cost proxy — no dollars); the full quality-vs-tokens table is printed so you can apply your own token→$ mapping.
4. **Skill optimization** treats reusable, named instruction fragments ("skills") as a target. It **improves** a pre-authored skill's *body* (its description stays fixed) and **discovers** brand-new skills for recurring failures no skill covered, deduping and capping the skill count to guard against runaway prompt growth. Skills apply by **progressive disclosure**: the model always sees the skill catalog (name + description), but a skill's full body is injected only when the task matches its description.

Sample 12 (`samples/12-full-optimization.cs`) runs a unified all-in-one optimization (mini-GEPA): instructions, tool descriptions, and skills are optimized together over one dataset with one multi-objective rubric, then model selection runs as a separate sweep. It writes one `optimized.json` and one `scoreboard.md`. Samples 09 and 10 still demonstrate standalone model selection and skills. Sample 11 (`11-foundry-config-export.cs`, offline) projects one overlay into Foundry's `.agent_configs/<agent>/` layout (`metadata.yaml` + `instructions.md` + `tools.json` + `skills/<name>/SKILL.md`), making the mapping in the table above concrete.

### Unified optimization (mini-GEPA)

Attune can also optimize everything at once instead of running four standalone targets. The unified loop follows the convergent pattern from GEPA and Foundry: **one dataset + one end-to-end multi-objective rubric**, not per-target datasets or rubrics. Per-target richness comes from trace-derived objective sub-scores and textual feedback.

A candidate is the whole `ChatOptionsOverlay`: instructions, per-tool descriptions, and per-skill bodies are named components. The loop selects a component, reflects on failing traces to mutate it, accepts changes when the composite score improves, and keeps a small Pareto population for diversity. Model selection stays outside as a separate sweep ranked by composite score + token cost, because models cannot be reflectively mutated.

The design anchor is `IChatClient` as the vehicle. The system-under-test, reflector, and judge are all `IChatClient`; the trace is the `ChatResponse` (`FunctionCallContent`, `UsageDetails`); runtime consumption is a plain `IChatClient` plus `overlay.ToChatOptions()`. Attune adopts GEPA's technique, not a new agent framework.

Mapping note: GEPA candidate `dict[str,str]` ↔ Attune `ChatOptionsOverlay`; GEPA one train/val set + scalar metric + per-component textual feedback ↔ Attune one unified dataset + composite rubric + per-objective sub-scores; Foundry one JSONL dataset + one evaluator suite + whole-config candidates in a single run.


## Scoring

Instruction (and skill) answers are scored with a composite: **Equivalence** (answer vs reference — the primary discriminating signal) + **F1** + a required **`[context]` citation** + a small **latency** term, with **Groundedness demoted to a hallucination guardrail** that only subtracts when an answer drifts off the supplied context. Groundedness sits at ~5/5 on easy grounded items, so weighting it directly added no optimization signal; the guardrail instead bites on the hard/negative items.

Tool selection is scored with a deterministic expected-tool check plus `ToolCallAccuracyEvaluator` and `TaskAdherenceEvaluator` from Microsoft.Extensions.AI.Evaluation. **Token usage** is captured on every run (via `UsageDetails`) and surfaced as a `TokensTotal` metric — Attune's cost proxy for model selection.

## Verified results (held-out validation)

| Target | Focus | Baseline | Optimized |
| --- | --- | ---: | ---: |
| Instructions | System prompt | 0.682 | 0.898 |
| Tools | Tool descriptions | 0.863 | 0.938 |

Numbers are measured on the held-out validation split and vary run to run with a live judge. What actually moves:

- **Instructions**: the optimized instruction reliably adds the `[context]` citation (0% → 100% on the held-out set) and answers the hard/negative items by stating the context does not contain the fact instead of guessing. On the training split, baseline Equivalence/Groundedness are ~4.5/4.75 (pulled down by the hard items) and rise to ~5.0 after optimization.
- **Tools**: with informative tool *names*, a capable model already selects the correct tool ~100% of the time — even from vague default descriptions and with distractors present — so expected-tool rate is not the bottleneck. The measurable, held-out win is **task adherence** (faithful tool use / parameter extraction), which improves from ~2.25 to ~3.75 (of 5).
- **Model selection** and **skills** are demonstrated live by samples 09 and 10; their numbers depend on the deployments and skill set you supply, so they are not pinned here.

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

### Model selection: `Model` is a search decision, and cost is tokens

`overlay.Model` is deliberately **not** projected into `ToChatOptions()` — it selects *which client* runs the candidate, not a decoding parameter. The harness resolves the system client from `overlay.Model` through a small `SystemClientPool` (a `Func<string, IChatClient>` the caller supplies, so `Attune.Core` stays provider-agnostic and single-deployment callers keep a one-client fast path). Cost is reported as **tokens**, never dollars: token usage is a stable, provider-neutral proxy, and a reader can multiply by their own per-1K price table. The objective `quality − λ·normalizedTokens` makes the quality/cost trade-off explicit and tunable (λ = 0 → pure quality).

### Skills: progressive disclosure, improve *and* discover

A `Skill` is a named instruction fragment with a fixed `Description` (its activation cue) and a refinable `Body`. Activation uses **progressive disclosure**: the composed instruction always advertises the whole skill *catalog* (names + descriptions) so the model knows what exists, but only the *bodies* of skills whose description matches the task are injected — keeping prompts small. The v1 activator is a deterministic token-overlap check behind an `ISkillActivator` seam (swap in an embedding/LLM activator later without touching the harness). The optimizer both **improves** existing skill bodies (never their descriptions) from failures where they fired, and **discovers** new skills for recurring failures nothing covered — deduping by name/description overlap and capping the total count to respect the token-growth trade-off.
