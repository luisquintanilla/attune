# Concepts — the *why* and *how* behind Attune

New to prompt optimization? Start here. This document teaches the ideas Attune is built on, in
plain language, before you touch any code. You do not need an Azure account to follow along — the
[offline samples](learning-path.md) let you watch most of this happen on your own machine.

**What you'll learn**

- Why language-model behavior is brittle, and what "optimizing a prompt" actually means.
- The mental model: an agent's behavior is a *function of four things you can tune*.
- How the **GEPA** optimizer improves those four things by *reflecting on its own failures*.
- Why **evaluation** — not the optimizer — is the real engine, and how to keep it honest.
- The design choices that make the result reviewable, reproducible, and provider-agnostic.

> **A note on scope.** Attune is a small, standalone .NET spike — a *teaching testbed*, not a
> supported package. It is inspired by [Azure AI Foundry's **Agent
> Optimizer**](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview)
> so the concepts you learn here transfer directly to that product.

---

## 1. The problem: prompts are brittle, and hand-tuning doesn't scale

When you build something with a language model, the model's behavior depends on a pile of text you
wrote by hand: the system prompt, the descriptions of the tools it can call, the little skill
snippets you paste in. Change one word and the behavior shifts — sometimes better, sometimes worse,
often in ways you didn't intend. It works on the five examples you tried, then fails on the sixth.

The usual response is to *tweak the wording and try again*. That's fine for five examples. It falls
apart when you have fifty, or when "better" is a trade-off (more accurate but slower, more cautious
but less helpful). You are doing gradient descent by hand, with your eyeballs as the loss function.

**Prompt optimization** replaces the eyeballs with a measurable objective and an automatic search.
You define what "good" means (a *metric*), collect a handful of representative examples (a
*dataset*), and let a program search the space of prompts for you — keeping the versions that score
higher on data they haven't already been tuned against.

This idea has a lineage. **[DSPy](https://dspy.ai)** ("Declarative Self-improving Python", from
Stanford) reframed the whole activity: instead of *prompting* a model, you *program* it — you
declare what each step should do, then let an **optimizer** compile good prompts against a metric.
Attune is **DSPy-inspired**: it brings that evaluation-driven philosophy to .NET and the
`IChatClient` abstraction. (It doesn't call DSPy; it adapts the ideas.)

---

## 2. The mental model: behavior is a function of four tunable things

Here's the whole idea in one line:

> **behavior = f( instructions, tool descriptions, model, skills )**

Each of those four inputs is a **decision variable** — something you can change to steer the
model — and together they're the four **axes Attune optimizes** (analogous to those Azure AI Foundry's
Agent Optimizer tunes). Attune gathers all four into a single, serializable record called a **`ChatOptionsOverlay`**:

![Four axes — instructions, tool descriptions, model selection, and skills — map onto fields of a
ChatOptionsOverlay record, which ToChatOptions() projects onto a real Microsoft.Extensions.AI
ChatOptions that runs on any IChatClient provider.](assets/overlay-targets.svg)

*The four axes map onto fields of one small record; `ToChatOptions()` turns it into a real
`ChatOptions` you can run on any provider.*

| Target (Foundry's name) | What you're tuning | Overlay field |
| --- | --- | --- |
| **Instruction tuning** | the system prompt | `Instructions` |
| **Tool optimization** | how each tool is *described* to the model (not what it does) | `ToolDescriptions` |
| **Model selection** | which model gives the best quality for the cost | `Model` |
| **Skill improvement** | reusable instruction fragments the model can pull in on demand | `Skills[]` |

The overlay is deliberately *just data* — a small JSON object you can diff in a pull request, store,
and re-load in a fresh process. That single choice is what makes everything downstream reviewable.
We come back to why it matters in [§7](#7-design-rationale).

---

## 3. The optimization loop: observe → evaluate → optimize → deploy

Optimization isn't a one-shot "make it better" button. It's a **loop** you go around repeatedly, and
every leg of the loop runs over the same `IChatClient` — the vendor-neutral chat interface from
[`Microsoft.Extensions.AI`](https://learn.microsoft.com/en-us/dotnet/ai/ichatclient).

![The optimization loop: observe with Microsoft.Extensions.AI logging and OpenTelemetry middleware,
evaluate with Microsoft.Extensions.AI.Evaluation, optimize with the GEPA reflect-mutate-evaluate-select
loop, and deploy by applying the overlay and exporting Foundry configs — then measure again.](assets/loop.svg)

*Four legs, one `IChatClient`. The arrow back from deploy to observe is the point: you keep going
around.*

- **Observe** — capture what actually happened on the wire: the messages, the tokens, the latency,
  the tool calls. Attune uses the built-in `UseLogging()` and `UseOpenTelemetry()` middleware
  (samples [02](../samples/02-logging-middleware.cs) and [08](../samples/08-otel-observability.cs)).
- **Evaluate** — turn a response into a *score* with
  [`Microsoft.Extensions.AI.Evaluation`](https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries)
  (samples 03–05). This is the engine; [§5](#5-why-evaluation-is-the-engine) is all about it.
- **Optimize** — search for a better overlay. Attune's optimizer is a compact **GEPA** loop
  (sample [12](../samples/12-full-optimization.cs)); [§4](#4-gepa-in-plain-language) explains it.
- **Deploy** — apply the winning overlay to a fresh client (sample
  [06](../samples/06-apply-optimized-overlay.cs)) or export it into Foundry's `.agent_configs/`
  layout (sample [11](../samples/11-foundry-config-export.cs)).

---

## 4. GEPA in plain language

**GEPA** stands for **Genetic-Pareto**. It comes from the 2025 paper [*"GEPA: Reflective Prompt
Evolution Can Outperform Reinforcement Learning"*](https://arxiv.org/abs/2507.19457) (Agrawal et
al.), with a reference implementation at [`gepa-ai/gepa`](https://github.com/gepa-ai/gepa). Its one
big idea:

> Instead of nudging a prompt with a numeric reward, **let a language model *read the failing
> transcripts* and write, in words, why they failed — then use that diagnosis to rewrite the prompt.**

That natural-language diagnosis plays the role a gradient plays in normal machine learning (the GEPA
paper calls it *actionable side information*). Because the feedback is rich text rather than a single
number, GEPA needs far fewer trials than reinforcement-learning approaches to make progress.

Attune implements a compact version of GEPA's *technique* — a "mini-GEPA" — as a loop over the
overlay:

![The GEPA cycle: reflect on failing traces to produce per-component textual feedback, mutate exactly
one overlay component, evaluate the candidate on the training split, and select it if it beats its
parent — adding it to a Pareto population that keeps each instance's winner so parent sampling stays
diverse.](assets/gepa-cycle.svg)

*One candidate is the whole overlay; each turn of the loop rewrites exactly one component.*

1. **Reflect** — read the parent candidate's *failing* traces and produce feedback scoped to one
   component. Feedback for a tool's description shows the *misses* and *false positives* for that
   tool; feedback for the system prompt shows the weakest answers with the judge's reasons. The
   optimizer sees exactly the failures that component is responsible for.
2. **Mutate** — rewrite exactly **one** component (the system prompt, *or* one tool's description,
   *or* one skill). Changing one thing at a time keeps the signal clean and never clobbers the
   others.
3. **Evaluate** — score the new candidate on the **training** split with the composite rubric
   ([§5](#5-why-evaluation-is-the-engine)).
4. **Select** — keep the candidate if it beats *its parent*, and add it to a **Pareto population**.

### The Pareto population, and why diversity matters

A naive optimizer keeps only the single best-scoring candidate. That's a trap: the candidate with
the best *average* score may be mediocre on a subset of examples that some other candidate nails.
Collapse to one winner too early and you get stuck in a local optimum.

GEPA instead keeps a **Pareto population** — it remembers, for *each individual example*, which
candidate scored best on it. A candidate earns its place by being the champion of *some* examples,
even if its average is unremarkable. When the loop needs a parent to mutate, it samples from this
diverse frontier. (GEPA can also do a *system-aware merge*, recombining two frontier members that
win on complementary examples into one child.)

> **Try it.** Sample 12 prints each accepted mutation as it happens (`mutate description of tool
> 'fn_07'`, accepted/rejected, score before → after), so you can watch the loop climb.

---

## 5. Why evaluation is the engine

The optimizer is only as good as the score it's chasing. If your metric is sloppy, the optimizer
will cheerfully find prompts that game it. Two disciplines keep the score honest.

### 5a. Split your data: train vs. held-out validation

Don't grade the optimizer on its own homework.

![One labelled dataset split into a training portion, where the GEPA loop tunes repeatedly, and a
held-out validation portion, where the headline number is measured once — so it reflects honest
generalization rather than memorization.](assets/train-val-split.svg)

*Tune on **train**; report on **validation**, which the optimizer never saw while tuning.*

Attune tunes on the training split and reports the headline numbers on a **held-out validation**
split it never optimized against. In Attune you mark any example with `"split": "validation"` to hold
it out; everything else is training data. The verified results in the README (instructions 0.682 →
0.898, tools 0.863 → 0.938) are all measured on that held-out split — otherwise they'd be
meaningless.

### 5b. Score with a composite rubric — and know which parts are judged

A single metric rarely captures "good." Attune scores an answer with a **composite**:

![The composite rubric. An answer score sums Equivalence (the primary signal), F1, a required
[context] citation, and a small latency term, with a Groundedness guardrail that only subtracts when
an answer drifts off-context. That answer score feeds a unified composite in the zero-to-one range —
a weighted mean over the objectives that apply to each task: Answer, Tool, Skill, and a Tokens cost
proxy. Some evaluators are deterministic; others are LLM-as-judge.](assets/composite-scoring.svg)

*Answer quality is itself a composite; it then feeds a task-level composite alongside tool, skill,
and cost objectives.*

- **Equivalence** — is the answer equivalent to the reference? This is the primary discriminating
  signal. It's an *LLM-as-judge* metric from
  [`Microsoft.Extensions.AI.Evaluation.Quality`](https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries):
  a separate **judge** model scores the answer.
- **F1** — token overlap with the reference (a deterministic NLP metric).
- **`[context]` citation** — did the answer cite the grounding it was given? A cheap, deterministic
  check.
- **latency** — a small term; faster is better, all else equal.
- **Groundedness — as a guardrail, not a headline.** Groundedness (another judge metric) sits near
  5/5 on easy grounded items, so rewarding it directly added no optimization signal. Attune demotes
  it to a **guardrail** that only *subtracts* when an answer drifts off the supplied context — so it
  bites exactly on the hard/negative items where a model is tempted to hallucinate.

Those combine into an **Answer** objective, which then joins the other objectives that apply to a
task — **Tool** (did it pick the right tool?), **Skill** (did the right skill fire?), and **Tokens**
(a cost proxy — fewer is better) — in a **weighted mean, renormalized to [0, 1]**. Only the
objectives that *apply* to a task count toward its score.

### 5c. Two kinds of judge, and the two-model split

Notice that some evaluators are **deterministic** (expected-tool checks, the citation check, token
counts) — cheap, offline, exactly reproducible — while others are **LLM-as-judge** (Equivalence,
Groundedness) — richer, but they cost a model call and vary run to run. Use each where it fits.

This is also why Attune (like Foundry) uses **two models**: an **evaluation/judge** model that
*scores* answers, and an **optimization/reflector** model that *proposes* rewrites. They're both just
`IChatClient`s; keeping them distinct mirrors Foundry's own eval-model / optimization-model split.

**Cost is measured in tokens, never dollars.** Token usage is a stable, provider-neutral proxy; a
reader can multiply by their own price table. The model-selection objective `quality − λ·tokens`
makes the quality-versus-cost trade-off explicit and tunable (λ = 0 → pure quality).

---

## 6. Observability vs. evaluation

These two are easy to conflate, and Attune keeps them firmly apart:

![From one IChatClient call, observability captures what happened on the wire — latency, tokens, the
message trajectory — through UseLogging and UseOpenTelemetry middleware, for humans reading traces;
evaluation asks whether the answer earned score, through evaluators and a harness, and is the signal
the optimizer maximizes.](assets/observability-vs-evaluation.svg)

- **Observability** answers *"what happened?"* — latency, tokens, the message trajectory. It's for a
  **human reading a trace**, and Attune gets it from the standard middleware (`UseLogging()`,
  `UseOpenTelemetry()`).
- **Evaluation** answers *"did the answer earn score?"* — it's the **signal the optimizer
  maximizes**, and it lives in the evaluators and harness.

You need both, but for different reasons. Confusing "I can see the trace" with "I measured the
quality" is one of the most common mistakes in this space.

---

## 7. Design rationale

### Why an overlay instead of raw `ChatOptions`?

The optimizer's job is to search over a few *decision variables* and persist the winner as a
**reviewable artifact**. A raw `ChatOptions` can't play that role: its `Tools` are live .NET
delegates you can't round-trip to JSON, diff in a PR, or hand to a fresh process. The
`ChatOptionsOverlay` stores only the tool *names* and *descriptions* and re-binds the real
implementations at apply time — so optimizing "how a tool is *described*" never risks changing "what
the tool *does*." Decoding settings (temperature, seed) are held fixed inside `ToChatOptions()` so
candidates stay comparable; they're not part of the search space.

### Why `IChatClient` as the anchor?

Every role in the loop — the system under test, the reflector, the judge — is an `IChatClient`, and
the trace is just the `ChatResponse`. Because
[`IChatClient`](https://learn.microsoft.com/en-us/dotnet/ai/ichatclient) is provider-neutral, the
whole loop is provider-agnostic: swap OpenAI for Azure OpenAI for a local model without touching the
optimizer. Attune adopts GEPA's *technique*, not a new agent framework.

### Progressive disclosure: how skills stay cheap

A **skill** is a named instruction fragment with a fixed *description* (its activation cue) and a
refinable *body*. Skills apply by **progressive disclosure**:

![Progressive disclosure: the model always sees the full skill catalog — each skill's name and
one-line description — but only the body of a skill whose description matches the task is injected
into the system prompt. Unmatched skills stay as one-line catalog entries so the prompt stays
small.](assets/progressive-disclosure.svg)

*Advertise every skill by name; inject a skill's full body only when it's relevant.*

The model always sees the skill **catalog** (names + descriptions) so it knows what exists, but only
the *bodies* of skills whose description matches the task get injected — keeping the prompt small.
This is why the **description** is the optimizable lever for *activation* (Attune rewrites it via the
`skilldesc:` component), while the **body** is the lever for *answer quality once a skill fires*
(the `skill:` component). The optimizer both **improves** existing skill bodies and **discovers**
brand-new skills for recurring failures nothing covered — capping the total count so prompts don't
grow without bound.

---

## Glossary

- **Overlay (`ChatOptionsOverlay`)** — a small, serializable record of the four decision variables
  (instructions, tool descriptions, model, skills). `ToChatOptions()` projects it onto a real
  `ChatOptions`. The reviewable artifact the optimizer produces.
- **Decision variable / axis** — one tunable input to model behavior; Attune's four axes are
  analogous to those Azure AI Foundry's Agent Optimizer tunes.
- **GEPA (Genetic-Pareto)** — an optimizer that reflects on failing traces in natural language,
  mutates one component, and keeps a Pareto population of candidates.
- **Reflect / mutate / evaluate / select** — the four steps of the GEPA loop.
- **Reflector (optimization model)** — the `IChatClient` that *proposes* rewrites.
- **Judge (evaluation model)** — the `IChatClient` that *scores* answers (LLM-as-judge).
- **Composite** — a weighted mean of the objectives (Answer, Tool, Skill, Tokens) that apply to a
  task, in [0, 1].
- **Equivalence / F1 / Groundedness** — evaluators. Equivalence and Groundedness are LLM-as-judge
  (from `Microsoft.Extensions.AI.Evaluation.Quality`); F1 is a deterministic NLP metric.
- **Guardrail** — a term that only *subtracts* (Groundedness), catching drift rather than rewarding
  the easy case.
- **Train / validation split** — data the optimizer tunes on vs. held-out data it's reported on.
- **Pareto population / frontier** — the set of candidates that each win on *some* example subset,
  kept for diversity.
- **Progressive disclosure** — advertise every skill's name + description; inject a body only when
  its description matches the task.
- **Cost as tokens** — Attune's provider-neutral cost proxy (never dollars).

---

## Further reading

**GEPA & the DSPy lineage**
- [GEPA paper (Agrawal et al., 2025), arXiv:2507.19457](https://arxiv.org/abs/2507.19457)
- [`gepa-ai/gepa` — reference implementation](https://github.com/gepa-ai/gepa)
- [DSPy](https://dspy.ai) and [`dspy.GEPA` optimizer docs](https://dspy.ai/api/optimizers/GEPA/overview/)

**Azure AI Foundry — Agent Optimizer** (the analogous Azure feature)
- [Agent Optimizer overview (preview)](https://learn.microsoft.com/en-us/azure/foundry/agents/concepts/agent-optimizer-overview)
- [How-to: optimize agents with Agent Optimizer](https://learn.microsoft.com/en-us/azure/foundry/agents/how-to/optimize-agent-targets)

**Composing with ASSERT + ACS** (measure / optimize / govern — see [composition.md](composition.md))
- ASSERT — [overview](https://responsibleai.github.io/ASSERT/) · [repo](https://github.com/responsibleai/ASSERT) · ["written intent → executable evals"](https://commandline.microsoft.com/assert-written-intent-executable-evals/)
- ACS — ["Agent Control Specification: runtime governance"](https://commandline.microsoft.com/agent-control-specification-runtime-governance/) · [agent-governance-toolkit](https://github.com/microsoft/agent-governance-toolkit/blob/main/policy-engine/README.md)

**Microsoft.Extensions.AI**
- [`IChatClient` conceptual doc](https://learn.microsoft.com/en-us/dotnet/ai/ichatclient)
- [Microsoft.Extensions.AI overview](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai)
- [Microsoft.Extensions.AI.Evaluation libraries](https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries)

**BFCL** (the tool-selection benchmark Attune borrows a slice of — see
[methodology-bfcl.md](methodology-bfcl.md))
- [Berkeley Function-Calling Leaderboard](https://gorilla.cs.berkeley.edu/leaderboard.html)
- [`ShishirPatil/gorilla` — code & data (Apache-2.0)](https://github.com/ShishirPatil/gorilla/tree/main/berkeley-function-call-leaderboard)

---

*Ready to see it run? Follow the [learning path](learning-path.md) — an offline-first tour of the
samples, one concept at a time.*
