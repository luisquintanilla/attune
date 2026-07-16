# BFCL slice - provenance & attribution

`bfcl-scenarios.json` / `bfcl-tools.json` (native) and `bfcl-opaque-scenarios.json` /
`bfcl-opaque-tools.json` (opaque) are a small, curated slice of the **Berkeley Function-Calling
Leaderboard (BFCL)**, used to give Attune's *tool-selection* axis a real, recognized benchmark
instead of hand-written rows. The two variants share the same questions and ground-truth semantics
and differ only in the tool NAME channel - see [Two arms](#two-arms-native-vs-opaque) below.

## Source

- **Repository:** [`ShishirPatil/gorilla`](https://github.com/ShishirPatil/gorilla)
- **Path:** `berkeley-function-call-leaderboard/bfcl_eval/data/`
- **Pinned commit:** `6ea57973c7a6097fd7c5915698c54c17c5b1b6c8` (`main` @ 2026-07-16)
- **License:** Apache-2.0 (see the upstream `LICENSE`). This slice redistributes a small subset of
  the BFCL questions/function schemas under those terms, with attribution.
- **Files sourced:** `BFCL_v4_multiple.json`, `BFCL_v4_multiple.json` (under `possible_answer/` for
  ground truth), and `BFCL_v4_irrelevance.json`.

Regenerate deterministically with:

```
python3 scripts/fetch-bfcl-slice.py
```

The script pins the commit above and selects a FIXED set of row ids, so it reproduces this exact
slice (row order is grouped selection-then-irrelevance; the loader partitions by `split`). It emits
**four** files: the native pair and the opaque pair.

## Two arms (native vs opaque)

The same rows are shipped in two variants; the ONLY difference is the tool NAME channel. Together
they isolate *when* tool-description optimization helps.

- **Native arm** (`bfcl-scenarios.json` / `bfcl-tools.json`) - sanitized BFCL names
  (`math_triangle_area_heron`). Held-out split (14 train / 7 validation). A capable model
  (gpt-4.1-mini) selects correctly from the self-descriptive **name** alone even though the
  description is vague, so the tool axis **saturates at ceiling** and description-optimization is a
  **no-op** (measured: held-out tool ~1.00 -> ~1.00). This is the "no headroom" control - and it
  explains why the earlier hand-built tool axis looked flat: it was already saturated, not broken.
- **Opaque arm** (`bfcl-opaque-scenarios.json` / `bfcl-opaque-tools.json`) - every name is remapped
  to an uninformative id (`fn_01..fn_13`, legend below). Now the ONLY selection signal is the
  (initially vague) **description**, so at baseline all 13 tools look identical and the model cannot
  select. This is the "headroom" arm: Attune's reflective loop rewrites the descriptions from
  selection feedback and the tool axis **moves** (measured: tool **0.143 -> 0.619**, composite
  0.327 -> 0.640). Remapping the surface name is a deliberate, documented **ablation** that isolates
  the tool-DESCRIPTION channel; the questions and ground-truth semantics are unchanged BFCL.

**Why the opaque arm is measured in-sample (train == val).** BFCL "multiple" provides essentially
one distinct question per function (the handful of 2-row functions are near-duplicates), so a
leakage-free held-out SELECTION split that also *covers* the trained functions is impossible on this
data. The opaque arm is therefore a **recovery / capability** test (can the loop discover
discriminating descriptions from feedback?), not a generalization claim; the native arm keeps the
honest held-out split.

### Opaque legend (`fn_NN` = native sanitized name)

| opaque | native (sanitized) | | opaque | native (sanitized) |
|---|---|---|---|---|
| `fn_01` | `geometry_area_circle` | | `fn_08` | `math_lcm` |
| `fn_02` | `geometry_area_triangle` | | `fn_09` | `math_triangle_area_heron` |
| `fn_03` | `geometry_calculate_cone_volume` | | `fn_10` | `math_roots_quadratic` |
| `fn_04` | `geometry_circumference` | | `fn_11` | `kinematics_calculate_displacement` |
| `fn_05` | `geometry_rectangle_calculate` | | `fn_12` | `kinematics_calculate_speed_from_rest` |
| `fn_06` | `math_gcd` | | `fn_13` | `kinematics_final_velocity` |
| `fn_07` | `math_hcf` | | | |

## What was curated, and why

BFCL rows each carry their own candidate `function[]`, but Attune optimizes the descriptions of a
**fixed** tool registry. So the slice is built around ONE coherent domain - **quantitative
computation** (geometry + number theory + kinematics) - chosen because its functions are genuinely
confusable, which is exactly the headroom the tool axis needs:

- `math_gcd` vs `math_hcf` - literally the same concept ("greatest common divisor" /
  "highest common factor"), different names.
- `geometry_area_triangle` (base + height) vs `math_triangle_area_heron` (three side lengths) -
  same output, disambiguated only by the inputs described.
- `kinematics_calculate_displacement` / `_calculate_speed_from_rest` / `_final_velocity` - three
  near-neighbour motion calculators.

### Design decisions

1. **Fixed tool union, offered on every call.** All 13 functions are offered for *every* question
   (native BFCL "multiple" shows only 2-3 candidates, which makes selection easy). Disambiguating
   among 13 near-synonyms is the hard part - and the reason the axis has room to move.
2. **Names sanitized (`.` -> `_`).** OpenAI function names must match `^[a-zA-Z0-9_-]+$`, so BFCL's
   dotted names (`geometry.area_circle`) are sanitized to `geometry_area_circle`, exactly as BFCL's
   own evaluation harness does. The sanitized name is both the registered tool name and the
   ground-truth `expectedTool`.
3. **Descriptions seeded VAGUE.** Every tool ships with `"Returns a value."` - the real BFCL
   description is NOT shipped in the seed (it is recorded below for reference only). That vagueness
   is the optimizer's headroom: the reflective loop rewrites `tool:<name>` from selection feedback,
   and the tool axis climbs as the descriptions become discriminative.
4. **Declaration-only stubs.** The eval harness reads the first `FunctionCallContent.Name` without
   executing it, so tools are offered as parameterless stub `AIFunction`s. Parameters are dropped;
   name-level selection is scored. (Full BFCL parameter-value AST matching is out of scope here.)
5. **Irrelevance = out-of-domain abstain.** The 8 `expectedTool:"none"` rows are BFCL irrelevance
   questions from clearly *non*-quantitative domains (travel, movies, dining, biology, sports,
   time, stock news), so "call no tool" is genuinely correct against the whole registry. Scored
   judge-free by `ExpectedToolEvaluator` (win = the model abstained).

## Rows in the slice (21 total: 14 train / 7 validation)

### Selection rows (13) - `expectedTool` = sanitized ground-truth function

| BFCL id | split | expectedTool |
|---|---|---|
| `multiple_1` | train | `math_triangle_area_heron` |
| `multiple_4` | train | `kinematics_calculate_displacement` |
| `multiple_11` | train | `math_roots_quadratic` |
| `multiple_31` | train | `geometry_rectangle_calculate` |
| `multiple_32` | train | `geometry_calculate_cone_volume` |
| `multiple_34` | train | `math_lcm` |
| `multiple_36` | train | `kinematics_calculate_speed_from_rest` |
| `multiple_121` | train | `geometry_area_triangle` |
| `multiple_100` | train | `math_hcf` |
| `multiple_97` | validation | `geometry_area_circle` |
| `multiple_101` | validation | `math_gcd` |
| `multiple_37` | validation | `kinematics_final_velocity` |
| `multiple_98` | validation | `geometry_circumference` |

### Irrelevance rows (8) - `expectedTool` = `"none"`

| BFCL id | split | domain |
|---|---|---|
| `irrelevance_12` | train | travel / routing |
| `irrelevance_15` | train | movies |
| `irrelevance_20` | train | travel / flights |
| `irrelevance_31` | train | dining |
| `irrelevance_82` | train | finance / news |
| `irrelevance_17` | validation | time |
| `irrelevance_79` | validation | sports |
| `irrelevance_34` | validation | biology |

## Original BFCL descriptions (reference only - NOT shipped in the vague seed)

| tool (sanitized) | original BFCL description |
|---|---|
| `geometry_area_circle` | Calculate the area of a circle given the radius. |
| `geometry_area_triangle` | Calculate the area of a triangle. |
| `geometry_calculate_cone_volume` | Calculate the volume of a cone given the radius and height. |
| `geometry_circumference` | Calculate the circumference of a circle given the radius. |
| `geometry_rectangle_calculate` | Calculates the area and perimeter of a rectangle given the width and length. |
| `math_gcd` | Calculates the greatest common divisor of two numbers. |
| `math_hcf` | Calculate the highest common factor of two numbers. |
| `math_lcm` | Calculates the least common multiple of two numbers. |
| `math_triangle_area_heron` | Calculates the area of a triangle using Heron's formula, given the lengths of its three sides. |
| `math_roots_quadratic` | Calculate the roots of a quadratic equation. |
| `kinematics_calculate_displacement` | Calculate displacement based on initial speed, acceleration, and time interval for a motion along a straight line. |
| `kinematics_calculate_speed_from_rest` | Calculates the speed of an object that starts from rest under a constant acceleration over a specified distance. |
| `kinematics_final_velocity` | Find the final velocity of an object moving under constant acceleration. |
