# Methodology — the BFCL native-vs-opaque ablation

This doc teaches the *experimental design* behind Attune's tool-selection benchmark. It pairs with
[`bfcl-slice-provenance.md`](../bfcl-slice-provenance.md), which covers attribution, licensing, and
the exact rows. Read this one for the *why*; read that one for the *what* and *where-from*.

The lesson generalizes well beyond Attune: **when a metric looks flat, the honest question is whether
there's any signal left to move — and a controlled ablation is how you find out.**

---

## The setup

Attune's tool axis rewrites *tool descriptions* so a model selects the right function. To test it on
something real (not hand-written rows), Attune borrows a small, curated slice of the **[Berkeley
Function-Calling Leaderboard](https://gorilla.cs.berkeley.edu/leaderboard.html)** (BFCL, from
[`ShishirPatil/gorilla`](https://github.com/ShishirPatil/gorilla/tree/main/berkeley-function-call-leaderboard),
Apache-2.0). The slice is one coherent domain — quantitative computation (geometry + number theory +
kinematics) — chosen because its functions are genuinely *confusable* (`math_gcd` vs. `math_hcf`;
`geometry_area_triangle` vs. `math_triangle_area_heron`). Confusable functions are exactly where a
better description could help.

The slice ships in **two arms** that are identical except for one thing — the tool **name** channel:

![A controlled ablation on a BFCL slice. Both arms share the same questions and ground truth and
differ only in the tool name channel. In the native arm, self-describing names like
math_triangle_area_heron let the model pick the right tool from the name alone, so the tool axis
saturates near 1.00 and description-tuning is a no-op. In the opaque arm, names are remapped to
uninformative ids fn_01 to fn_13, so only the description carries signal; the reflective loop rewrites
the descriptions and the tool score moves from about 0.14 to 0.62.](assets/bfcl-ablation.svg)

---

## Arm 1 — native names: the "no headroom" control

In the **native** arm, the tools keep their sanitized BFCL names (`math_triangle_area_heron`,
`geometry_area_circle`, …). A capable model reads `math_triangle_area_heron`, sees a question about a
triangle with three side lengths, and picks it correctly — **from the name alone**, even though the
seed *description* is deliberately vague (`"Returns a value."`).

The consequence: the tool axis **saturates at ceiling** (held-out tool score ≈ 1.00 → ≈ 1.00).
Optimizing descriptions is a **no-op**, because there was no headroom to begin with.

> **This is the key insight.** A flat metric can mean two very different things: *the optimizer isn't
> working*, or *there's nothing left to optimize*. The native arm is the **control** that
> distinguishes them. It also explains, in hindsight, why an earlier hand-built tool axis looked
> flat — it was already **saturated, not broken**.

---

## Arm 2 — opaque names: the "headroom" arm

The **opaque** arm changes exactly one thing: every function is renamed to an uninformative id
(`fn_01`…`fn_13`). Same questions, same ground-truth semantics, same everything else — only the name
channel is destroyed. Now the model *cannot* cheat off the name; at baseline all 13 tools look
identical (`"Returns a value."`), and selection collapses.

With the name channel removed, the **description becomes the only signal**. Attune's reflective loop
rewrites those descriptions from selection feedback, and the tool axis **moves**: tool score ≈ 0.14 →
0.62 (composite 0.327 → 0.640). *That* is the optimizer earning its keep, made visible by removing
the crutch.

---

## Why this is a clean ablation

An **ablation** removes one variable to isolate its effect. Here, holding the questions and
ground-truth fixed while toggling *only* the name channel isolates the contribution of the tool
**description**:

- If descriptions didn't matter, the opaque arm couldn't recover — but it does (0.14 → 0.62).
- If names weren't already doing the work in the native arm, optimizing descriptions there would
  help — but it can't, because the axis is saturated.

Together the two arms answer a sharper question than either could alone: **not "does description
optimization help?" but "*when* does it help?"** Answer: when the tool's name doesn't already give the
selection away.

### An honest caveat about the opaque arm

The opaque arm is measured **in-sample** (train == validation), because BFCL "multiple" provides
essentially one distinct question per function, so a leakage-free held-out *selection* split that also
covers the trained functions isn't possible on this data. So the opaque arm is a **recovery /
capability** test — *can the loop discover discriminating descriptions from feedback?* — **not** a
generalization claim. The **native** arm keeps the honest held-out split. Naming this limitation is
part of the methodology: an experiment you can't over-claim from is worth more than one you can.

---

## The transferable lesson

1. **A flat metric is a question, not a verdict.** Before concluding "the optimizer is broken," ask
   whether there's any signal left to move.
2. **Build a control that has no headroom on purpose.** It tells you what "saturated" looks like.
3. **Ablate one channel at a time.** Change exactly one variable so the result is attributable.
4. **State what your design can and can't claim.** In-sample recovery ≠ held-out generalization; say
   so.

For the exact rows, the `fn_NN` → native legend, the pinned upstream commit, and the reproducible
fetch script, see [`bfcl-slice-provenance.md`](../bfcl-slice-provenance.md).
