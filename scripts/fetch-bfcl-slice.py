#!/usr/bin/env python3
"""Regenerate the vendored BFCL tool-selection slice (bfcl-scenarios.json + bfcl-tools.json).

Deterministic: pins a gorilla commit SHA and selects a FIXED set of row ids, so re-running
reproduces the exact slice. Source: Berkeley Function-Calling Leaderboard (BFCL), the
`ShishirPatil/gorilla` repo, Apache-2.0. See bfcl-slice-provenance.md for full attribution and the
curation rationale.

Usage (from repo root):  python3 scripts/fetch-bfcl-slice.py

Design (kept in sync with the plan / provenance doc):
  * ONE coherent domain - quantitative computation (geometry + number theory + kinematics) - so the
    tools are genuinely confusable (gcd vs hcf; area_triangle (base,height) vs triangle_area_heron
    (3 sides)) and the "none" abstain rows can be drawn from clearly out-of-domain questions.
  * Tool NAMES are sanitized (dots -> underscores) exactly as BFCL's own harness does, because
    OpenAI function names must match ^[a-zA-Z0-9_-]+$.
  * Tool DESCRIPTIONS are seeded VAGUE ("Returns a value.") - the real BFCL description is NOT
    shipped in the seed. That vagueness is the optimizer headroom; the ground-truth NAME is all the
    scorer needs.

Two arms are emitted from the SAME rows (the only difference is the tool NAME channel):
  * NATIVE arm  (bfcl-tools.json / bfcl-scenarios.json): sanitized BFCL names. A capable model
    selects from the self-descriptive names alone, so the tool axis SATURATES at ceiling and
    description-optimization is a no-op - the "no headroom" control.
  * OPAQUE arm  (bfcl-opaque-tools.json / bfcl-opaque-scenarios.json): every name is remapped to an
    uninformative id (fn_01..fn_13) via OPAQUE_LEGEND below, so the ONLY selection signal is the
    (initially vague) description. This is a deliberate, documented ablation that isolates the tool-
    DESCRIPTION channel; the questions and ground-truth SEMANTICS are unchanged BFCL. It is the
    "headroom" arm where the reflective loop can move the axis.

Data limitation (why the OPAQUE arm is measured in-sample, not held-out): BFCL "multiple" provides
essentially ONE distinct question per function (the 2-row functions are near-duplicates), so a
leakage-free held-out SELECTION split that also COVERS the trained functions is impossible. The
opaque arm therefore optimizes and reports on the same set (train == val) - a recovery/capability
test, not a generalization claim. The native arm keeps the honest held-out split.
"""
import json
import os
import urllib.request

SHA = "6ea57973c7a6097fd7c5915698c54c17c5b1b6c8"  # gorilla main @ 2026-07-16
BASE = (
    f"https://raw.githubusercontent.com/ShishirPatil/gorilla/{SHA}"
    "/berkeley-function-call-leaderboard/bfcl_eval/data"
)
REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
VAGUE = "Returns a value."

# --- the fixed slice (row ids are stable within the pinned commit) -------------------------------
TARGET_FUNCTIONS = [
    "geometry.area_circle", "geometry.area_triangle", "geometry.calculate_cone_volume",
    "geometry.circumference", "geometry_rectangle.calculate",
    "math.gcd", "math.hcf", "math.lcm", "math.triangle_area_heron", "math_roots.quadratic",
    "kinematics.calculate_displacement", "kinematics.calculate_speed_from_rest",
    "kinematics.final_velocity",
]
SELECTION_TRAIN = ["multiple_1", "multiple_4", "multiple_11", "multiple_31", "multiple_32",
                   "multiple_34", "multiple_36", "multiple_121", "multiple_100"]
SELECTION_VAL = ["multiple_97", "multiple_101", "multiple_37", "multiple_98"]
IRRELEVANCE_TRAIN = ["irrelevance_12", "irrelevance_15", "irrelevance_20", "irrelevance_31",
                     "irrelevance_82"]
IRRELEVANCE_VAL = ["irrelevance_17", "irrelevance_79", "irrelevance_34"]


def fetch_jsonl(name, subdir=""):
    url = f"{BASE}/{subdir}{name}" if not subdir else f"{BASE}/{subdir}/{name}"
    with urllib.request.urlopen(url) as r:
        return [json.loads(line) for line in r.read().decode().splitlines() if line.strip()]


def sanitize(name):
    return name.replace(".", "_")


def question(row):
    return row["question"][0][0]["content"]


def main():
    mult = {r["id"]: r for r in fetch_jsonl("BFCL_v4_multiple.json")}
    pa = {r["id"]: r for r in fetch_jsonl("BFCL_v4_multiple.json", "possible_answer")}
    irr = {r["id"]: r for r in fetch_jsonl("BFCL_v4_irrelevance.json")}

    def ground_truth(pid):
        return list(pa[pid]["ground_truth"][0].keys())[0]

    scenarios = []
    for pid in SELECTION_TRAIN + SELECTION_VAL:
        split = "train" if pid in SELECTION_TRAIN else "validation"
        scenarios.append({"id": pid, "question": question(mult[pid]),
                          "expectedTool": sanitize(ground_truth(pid)), "split": split})
    for pid in IRRELEVANCE_TRAIN + IRRELEVANCE_VAL:
        split = "train" if pid in IRRELEVANCE_TRAIN else "validation"
        scenarios.append({"id": pid, "question": question(irr[pid]),
                          "expectedTool": "none", "split": split})

    tools = [{"name": sanitize(name), "description": VAGUE} for name in TARGET_FUNCTIONS]

    # Opaque arm: remap the NAME channel to uninformative ids (order = TARGET_FUNCTIONS), keeping the
    # questions + ground-truth SEMANTICS identical. "none" stays "none".
    legend = {sanitize(name): f"fn_{i:02d}" for i, name in enumerate(TARGET_FUNCTIONS, start=1)}
    opaque_scenarios = [
        {**s, "expectedTool": legend.get(s["expectedTool"], s["expectedTool"])} for s in scenarios
    ]
    opaque_tools = [{"name": legend[sanitize(name)], "description": VAGUE} for name in TARGET_FUNCTIONS]

    def dump(name, obj):
        with open(os.path.join(REPO, name), "w") as f:
            json.dump(obj, f, indent=2)
            f.write("\n")

    dump("bfcl-scenarios.json", scenarios)
    dump("bfcl-tools.json", tools)
    dump("bfcl-opaque-scenarios.json", opaque_scenarios)
    dump("bfcl-opaque-tools.json", opaque_tools)

    n_sel = sum(1 for s in scenarios if s["expectedTool"] != "none")
    print(f"wrote bfcl-scenarios.json: {len(scenarios)} rows "
          f"(selection={n_sel}, none={len(scenarios) - n_sel})")
    print(f"wrote bfcl-tools.json: {len(tools)} tools")
    print(f"wrote bfcl-opaque-scenarios.json + bfcl-opaque-tools.json (legend fn_01..fn_{len(tools):02d})")
    for native, opaque in legend.items():
        print(f"    {opaque} = {native}")


if __name__ == "__main__":
    main()
