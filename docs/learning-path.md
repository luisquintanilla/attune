# Learning path — the samples as a tutorial ladder

The [`samples/`](../samples/) are meant to be climbed in order, not cherry-picked. Each is a
standalone .NET 10 file-based app that shares `Attune.Core`, and each rung adds exactly one idea.
This page frames them as a course: for every sample you get **what you'll learn**, **why it
matters**, and **what to notice** when you run it.

> **Start offline.** Four samples — **01, 02, 03, and 11** — need no Azure account and no setup.
> Run those first to build the mental model for free. The live samples (which call Azure OpenAI)
> come after; see [`samples/README.md`](../samples/README.md) for the one-time secret setup.

Run every sample from the **repository root**:

```bash
dotnet run samples/01-overlay-roundtrip.cs
```

New to the ideas the samples demonstrate? Read [concepts.md](concepts.md) first — this ladder assumes
the vocabulary (overlay, composite, GEPA, progressive disclosure) it teaches.

---

## Rung 0 — Offline primitives (no Azure)

### 01 · `01-overlay-roundtrip.cs` — the artifact
- **Learn:** how a `ChatOptionsOverlay` is built, projected onto a real `ChatOptions` with
  `ToChatOptions()`, saved to JSON, and loaded back.
- **Why it matters:** the overlay is the thing the optimizer produces. Everything else moves it,
  scores it, or applies it. Understand the artifact and the rest follows.
- **Notice:** the round-trip is lossless — what you save is exactly what you re-load. That's what
  makes an optimized overlay a *reviewable, shippable* artifact (diff it in a PR).

### 02 · `02-logging-middleware.cs` — observe
- **Learn:** how to wrap any `IChatClient` with the built-in `UseLogging()` middleware to see the
  full request and response.
- **Why it matters:** this is the **observe** leg of the loop, and it's *middleware* — you compose
  it onto a client, you don't hand-roll it.
- **Notice:** the client under the middleware is a plain inline stub. Observability is a wrapper
  around *any* `IChatClient`, real or fake.

### 03 · `03-custom-evaluators.cs` — evaluate, the primitive
- **Learn:** how Attune's custom `ConsoleSignalsEvaluator` and `ExpectedToolEvaluator` turn a
  response into *metrics*, with no judge model involved.
- **Why it matters:** it shows the **deterministic** half of evaluation — cheap, offline, exactly
  reproducible — before any LLM-as-judge enters the picture.
- **Notice:** the evaluators run against *canned* responses. Evaluation is just a function from a
  response to a score; you can test it without a model.

---

## Rung 1 — Optimize one target (live)

### 04 · `04-instruction-optimization.cs` — target 1: instructions
- **Learn:** reflectively optimize the system prompt, reporting on a held-out validation split.
- **Why it matters:** your first end-to-end optimization loop, on the simplest target.
- **Notice:** the scenario set includes deliberately *hard/negative* items whose context does **not**
  contain the asked-for fact — so the evaluator can tell a faithful "the context doesn't state it"
  apart from a confident hallucination. Watch the optimized prompt learn to add the `[context]`
  citation (0% → 100% on the held-out set).

### 05 · `05-tool-optimization.cs` — target 2: tool descriptions
- **Learn:** rewrite *tool descriptions* (not their implementations) so the model selects and uses
  the right tool.
- **Why it matters:** it isolates the tool axis, complete with generic *distractor* tools
  (`lookup_stat`, `convert_units`, `get_city_info`) sitting next to the specific ones.
- **Notice:** with informative tool *names*, a capable model often already selects correctly — so the
  measurable win is **task adherence** (faithful use / parameter extraction), not the selection rate.
  Hold this thought; samples 13–14 turn it into a controlled experiment.

---

## Rung 2 — Deploy the winner

### 06 · `06-apply-optimized-overlay.cs` — deploy to a live client *(live)*
- **Learn:** load a saved overlay and apply it to a fresh, function-invoking client for a grounded,
  tool-using answer.
- **Why it matters:** this is the **deploy** leg — proof that the artifact from optimization is
  consumable by a plain `IChatClient` at runtime.
- **Notice:** the tool *implementations* are re-bound from the `ToolRegistry` at apply time; the
  overlay only carried names + descriptions.

### 11 · `11-foundry-config-export.cs` — deploy to Foundry *(offline)*
- **Learn:** project one overlay (all four targets) into Azure AI Foundry's `.agent_configs/<agent>/`
  layout — `metadata.yaml` + `instructions.md` + `tools.json` + `skills/<name>/SKILL.md`.
- **Why it matters:** it makes the Attune-to-Foundry mapping concrete, and it's **offline** — a
  zero-setup way to see how the four axes land in Azure AI Foundry (the analogous product).
- **Notice:** each overlay field maps to exactly one Foundry file. The overlay *is* the config, in a
  different shape.

---

## Rung 3 — The remaining targets + richer observability (live)

### 08 · `08-otel-observability.cs` — observe, for real
- **Learn:** wrap a client with `UseOpenTelemetry()` (`EnableSensitiveData`) plus a console exporter
  to capture GenAI-semantic spans and the chat-history trajectory of a tool-using call.
- **Why it matters:** the production-grade **observe** leg — standard OpenTelemetry, not a bespoke
  decorator.
- **Notice:** you get the *trajectory* of a tool call, not just the final message. That's the raw
  material a human uses to debug behavior.

### 09 · `09-model-selection.cs` — target 3: model selection
- **Learn:** evaluate the same task across several model deployments and pick the best
  quality-to-cost option, where cost = tokens.
- **Why it matters:** model choice is a decision variable too — but one you *can't reflectively
  rewrite*, so it's a separate sweep.
- **Notice:** the full quality-vs-tokens table is printed. Cost is tokens, never dollars — bring your
  own price table. Tune λ in `quality − λ·tokens` to shift the trade-off.

### 10 · `10-skill-optimization.cs` — target 4: skills
- **Learn:** optimize reusable **skills** — improve a weak skill *body* and **discover** a brand-new
  skill — with progressive-disclosure activation.
- **Why it matters:** skills are the richest target: two levers per skill (its activation *cue* and
  its *body*) plus a *discovery* move for gaps nothing covered.
- **Notice:** the catalog (names + descriptions) is always in the prompt, but a body is injected only
  when its description matches the task ([progressive disclosure](concepts.md#progressive-disclosure-how-skills-stay-cheap)).

---

## Rung 4 — Put it together (live)

### 12 · `12-full-optimization.cs` — the unified mini-GEPA
- **Learn:** optimize instructions + tool descriptions + skills **together** over one dataset with
  one multi-objective rubric, then run model selection as a separate sweep — writing one
  `optimized.json` + one `scoreboard.md`.
- **Why it matters:** this is the whole loop in one run, and the closest mirror of how Foundry's
  Agent Optimizer works: **one dataset, one rubric, whole-config candidates**.
- **Notice:** the per-iteration log (`mutate description of tool 'X'` — accepted/rejected, score
  before → after) *is* the GEPA loop from [§4 of concepts.md](concepts.md#4-gepa-in-plain-language),
  scrolling past in real time.

---

## Rung 5 — Harden on a real benchmark, and run an ablation (live)

Samples 13 and 14 are a **matched pair** — the same BFCL slice, the same questions, differing only in
the tool *name* channel. Run both and compare; that comparison is the lesson (see
[methodology-bfcl.md](methodology-bfcl.md)).

### 13 · `13-bfcl-tool-selection.cs` — the native arm
- **Learn:** run the tool axis against a curated slice of the **Berkeley Function-Calling Leaderboard**
  (BFCL), reusing the *same* mini-GEPA optimizer and harness.
- **Why it matters:** it swaps hand-written rows for a real, recognized benchmark.
- **Notice:** with self-describing names (`math_triangle_area_heron`), the model picks correctly from
  the **name** alone — the axis **saturates**, and description-tuning is a near no-op. That flat line
  is a *finding*, not a bug.

### 14 · `14-bfcl-tool-selection-opaque.cs` — the opaque arm (the ablation)
- **Learn:** run the identical slice with every tool renamed to an uninformative id
  (`fn_01`…`fn_13`), so the **description** is the only selection signal.
- **Why it matters:** this is a deliberate **ablation** — remove the name channel and watch the
  optimizer earn its keep. The tool score moves (≈ 0.14 → 0.62).
- **Notice:** comparing 13 and 14 isolates *when* tool-description optimization helps: only when the
  name doesn't already give the answer away. That's a transferable experimental-design lesson.

---

## A note on the numbering

The samples run **01–06** and **08–14**. There is **no sample 07** — the number is intentionally
unused, not missing. Samples **13** and **14** are the BFCL pair added most recently. If you're
scanning [`samples/README.md`](../samples/README.md), that's the index of record.

---

*Next: the [BFCL methodology](methodology-bfcl.md) doc unpacks the native-vs-opaque ablation that
samples 13 and 14 run — a small, reusable lesson in experimental design.*
