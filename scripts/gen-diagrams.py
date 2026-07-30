#!/usr/bin/env python3
"""Generate Attune's teaching diagrams as self-contained SVGs.

Why a generator (not hand-drawn SVG): the diagrams share one visual language, so a small
script keeps them consistent and reproducible. Re-run it to regenerate every file:

    python3 scripts/gen-diagrams.py

Design constraints (so the SVGs work anywhere GitHub renders Markdown):
  * No external fonts, CSS, or scripts (GitHub sanitizes those out of embedded SVG).
  * Theme-independent: every label sits on a shape whose fill we control, so text reads on
    both light and dark backgrounds. Only muted captions touch the page background, in a
    gray that has contrast on either theme.
  * Accessible: each file carries <title> + <desc> and role="img" aria-labelledby.

Outputs land in docs/assets/*.svg. Stdlib only.
"""

import os
import xml.dom.minidom as minidom

HERE = os.path.dirname(os.path.abspath(__file__))
OUT = os.path.join(HERE, "..", "docs", "assets")

FONT = "-apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif"

# Saturated fills carry white text (self-contained, theme-independent).
BLUE, VIOLET, GREEN, AMBER = "#2563eb", "#7c3aed", "#059669", "#b45309"
SLATE, INDIGO, TEAL, PINK, RED = "#334155", "#4f46e5", "#0891b2", "#be185d", "#dc2626"
# Light chips carry dark text (also self-contained).
CHIP, CHIP_TEXT = "#e2e8f0", "#1e293b"
CHIP2, CHIP2_TEXT = "#f1f5f9", "#334155"
# On-page (transparent) elements: gray that reads on light and dark.
CONN, MUTED = "#94a3b8", "#64748b"


def esc(s):
    return str(s).replace("&", "&amp;").replace("<", "&lt;").replace(">", "&gt;")


def text(x, y, s, size=13, fill="#ffffff", anchor="middle", weight="400", italic=False):
    style = ' font-style="italic"' if italic else ""
    return (f'<text x="{x}" y="{y}" font-family="{FONT}" font-size="{size}" '
            f'font-weight="{weight}" fill="{fill}" text-anchor="{anchor}"{style}>{esc(s)}</text>')


def tlines(cx, cy, items, size=13, fill="#ffffff", weight="400", lh=None, anchor="middle"):
    lh = lh or size + 5
    n = len(items)
    top = cy - (n - 1) * lh / 2.0
    out = []
    for i, it in enumerate(items):
        w = weight
        s = size
        f = fill
        if isinstance(it, tuple):  # (string, {overrides})
            it, o = it
            w = o.get("weight", w); s = o.get("size", s); f = o.get("fill", f)
        out.append(text(cx, top + i * lh + s * 0.34, it, s, f, anchor, w))
    return "\n".join(out)


def rrect(x, y, w, h, fill, rx=10, stroke="none", sw=1.5, opacity=1.0):
    return (f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="{rx}" fill="{fill}" '
            f'stroke="{stroke}" stroke-width="{sw}" opacity="{opacity}"/>')


def box(x, y, w, h, items, fill, tfill="#ffffff", rx=10, size=13, weight="600",
        stroke="none", lh=None):
    return rrect(x, y, w, h, fill, rx, stroke) + "\n" + \
        tlines(x + w / 2.0, y + h / 2.0, items, size, tfill, weight, lh)


def chip(x, y, w, h, s, fill=CHIP, tfill=CHIP_TEXT, size=12, rx=7, weight="500"):
    return rrect(x, y, w, h, fill, rx) + "\n" + text(x + w / 2.0, y + h / 2.0 + size * 0.34, s, size, tfill, "middle", weight)


def line(x1, y1, x2, y2, color=CONN, w=2.5, dash=None, marker=True):
    d = f' stroke-dasharray="{dash}"' if dash else ""
    m = ' marker-end="url(#arw)"' if marker else ""
    return f'<line x1="{x1}" y1="{y1}" x2="{x2}" y2="{y2}" stroke="{color}" stroke-width="{w}" stroke-linecap="round"{d}{m}/>'


def path(d, color=CONN, w=2.5, marker=True, dash=None, fill="none"):
    m = ' marker-end="url(#arw)"' if marker else ""
    ds = f' stroke-dasharray="{dash}"' if dash else ""
    return f'<path d="{d}" fill="{fill}" stroke="{color}" stroke-width="{w}" stroke-linecap="round" stroke-linejoin="round"{m}{ds}/>'


def caption(x, y, s, size=13, weight="400", anchor="middle", fill=MUTED, italic=False):
    return text(x, y, s, size, fill, anchor, weight, italic)


def document(name, w, h, title, desc, body):
    svg = (
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w} {h}" width="{w}" height="{h}" '
        f'role="img" aria-labelledby="title desc" font-family="{FONT}">\n'
        f'<title id="title">{esc(title)}</title>\n<desc id="desc">{esc(desc)}</desc>\n'
        '<defs>\n'
        '<marker id="arw" viewBox="0 0 10 10" refX="8.5" refY="5" markerWidth="7" markerHeight="7" '
        'orient="auto-start-reverse"><path d="M0,0 L10,5 L0,10 z" fill="' + CONN + '"/></marker>\n'
        '<marker id="arwG" viewBox="0 0 10 10" refX="8.5" refY="5" markerWidth="7" markerHeight="7" '
        'orient="auto-start-reverse"><path d="M0,0 L10,5 L0,10 z" fill="' + GREEN + '"/></marker>\n'
        '<marker id="arwR" viewBox="0 0 10 10" refX="8.5" refY="5" markerWidth="7" markerHeight="7" '
        'orient="auto-start-reverse"><path d="M0,0 L10,5 L0,10 z" fill="' + RED + '"/></marker>\n'
        '</defs>\n' + body + "\n</svg>\n"
    )
    minidom.parseString(svg)  # fail loudly if malformed
    p = os.path.join(OUT, name)
    with open(p, "w") as fh:
        fh.write(svg)
    print("wrote", os.path.relpath(p, os.path.join(HERE, "..")))


# --------------------------------------------------------------------------------------
# 1. The loop: observe -> evaluate -> optimize -> deploy, all over one IChatClient.
# --------------------------------------------------------------------------------------
def loop():
    W, H = 1000, 380
    b = []
    b.append(caption(W / 2, 34, "The optimization loop \u2014 four legs over one IChatClient", 16, "700"))
    stages = [
        (BLUE,   "OBSERVE",  ["UseLogging / OpenTelemetry", "traces, tokens, latency"], "samples 02 \u00b7 08"),
        (VIOLET, "EVALUATE", ["MEAI.Evaluation", "judge + composite rubric"], "samples 03\u201305"),
        (GREEN,  "OPTIMIZE", ["GEPA loop: reflect \u2192", "mutate \u2192 eval \u2192 select"], "sample 12"),
        (AMBER,  "DEPLOY",   ["apply overlay \u00b7", "Foundry config export"], "samples 06 \u00b7 11"),
    ]
    bw, bh, gap, y = 200, 108, 40, 78
    xs = [40 + i * (bw + gap) for i in range(4)]
    for (fill, head, sub, smp), x in zip(stages, xs):
        b.append(box(x, y, bw, bh, [(head, {"size": 17, "weight": "700"})] + [(s, {"size": 11.5, "fill": "#e5edff"}) for s in sub],
                     fill, lh=17))
        b.append(chip(x + bw / 2 - 52, y + bh - 16, 104, 20, smp, "#ffffff", fill, 10.5, 10, "700"))
    for i in range(3):
        b.append(line(xs[i] + bw, y + bh / 2, xs[i + 1], y + bh / 2))
    # wrap-around arrow from DEPLOY back to OBSERVE
    y2 = y + bh + 46
    b.append(path(f"M {xs[3] + bw / 2} {y + bh} L {xs[3] + bw / 2} {y2} L {xs[0] + bw / 2} {y2} L {xs[0] + bw / 2} {y + bh}"))
    b.append(caption(W / 2, y2 + 20, "\u2026then measure again: optimization is a loop, not a one-shot", 12.5, "500", italic=True))
    # IChatClient rail
    ry = y - 30
    b.append(rrect(xs[0], ry, xs[3] + bw - xs[0], 20, SLATE, 10))
    b.append(text(W / 2, ry + 14, "one IChatClient (Microsoft.Extensions.AI) \u2014 provider-agnostic anchor", 11.5, "#e2e8f0", "middle", "600"))
    document("loop.svg", W, H,
             "The Attune optimization loop",
             "A four-stage cycle \u2014 observe, evaluate, optimize, deploy \u2014 that all runs over a single "
             "IChatClient. Observe uses Microsoft.Extensions.AI logging and OpenTelemetry middleware; evaluate uses "
             "Microsoft.Extensions.AI.Evaluation; optimize is the GEPA reflect-mutate-evaluate-select loop; deploy applies "
             "the overlay and exports Foundry agent configs. An arrow returns from deploy to observe: it is a loop, not a one-shot.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 2. The GEPA cycle: reflect -> mutate -> evaluate -> select (+ Pareto population).
# --------------------------------------------------------------------------------------
def gepa():
    W, H = 1000, 430
    b = []
    b.append(caption(W / 2, 34, "GEPA in miniature \u2014 reflect \u00b7 mutate \u00b7 evaluate \u00b7 select", 16, "700"))
    b.append(caption(W / 2, 55, "one candidate = the whole overlay; each step rewrites ONE component at a time", 12, "500", italic=True))
    stages = [
        (VIOLET, "REFLECT",  ["read the failing traces \u2192", "per-component textual feedback"]),
        (GREEN,  "MUTATE",   ["rewrite exactly ONE", "overlay component (Set)"]),
        (BLUE,   "EVALUATE", ["score the candidate on", "the TRAIN split (composite)"]),
        (AMBER,  "SELECT",   ["keep it if it beats the parent", "\u2192 add to the population"]),
    ]
    bw, bh, gap, y = 200, 96, 40, 82
    xs = [40 + i * (bw + gap) for i in range(4)]
    for (fill, head, sub), x in zip(stages, xs):
        b.append(box(x, y, bw, bh, [(head, {"size": 16, "weight": "700"})] + [(s, {"size": 11, "fill": "#eef2ff"}) for s in sub], fill, lh=16))
    for i in range(3):
        b.append(line(xs[i] + bw, y + bh / 2, xs[i + 1], y + bh / 2))
    # Pareto population panel below, feeding the next round's parent
    px, py, pw, ph = 280, 250, 440, 120
    b.append(rrect(px, py, pw, ph, CHIP, 12))
    b.append(text(px + pw / 2, py + 26, "Pareto population", 14, CHIP_TEXT, "middle", "700"))
    b.append(text(px + pw / 2, py + 46, "keep each instance's winner \u2014 not just the best average \u2014 so parent", 10.8, CHIP2_TEXT, "middle"))
    b.append(text(px + pw / 2, py + 61, "diversity keeps the search from getting stuck in a local optimum", 10.8, CHIP2_TEXT, "middle"))
    for dx, dy, c in [(150, 92, GREEN), (200, 78, VIOLET), (250, 96, BLUE), (300, 80, AMBER), (185, 104, CONN), (270, 106, CONN)]:
        b.append(f'<circle cx="{px + dx}" cy="{py + dy}" r="6" fill="{c}"/>')
    selx, refx, runy = xs[3] + bw / 2, xs[0] + bw / 2, py + 40
    b.append(path(f"M {selx} {y + bh} L {selx} {runy} L {px + pw} {runy}", AMBER))
    b.append(text(selx + 12, y + bh + 26, "add the winner", 10.5, MUTED, "start", "600"))
    b.append(path(f"M {px} {runy} L {refx} {runy} L {refx} {y + bh}", TEAL))
    b.append(text(refx - 12, y + bh + 26, "sample a parent", 10.5, TEAL, "end", "600"))
    document("gepa-cycle.svg", W, H,
             "The GEPA optimization cycle",
             "A four-step cycle: reflect on failing traces to produce per-component textual feedback; mutate exactly one "
             "component of the overlay; evaluate the new candidate on the held-in training split with the composite rubric; "
             "select it if it beats its parent and add it to a Pareto population. A side panel shows the Pareto population, "
             "which keeps per-instance winners (not just the best average) so parent sampling preserves diversity and escapes "
             "local optima.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 3. Four targets -> ChatOptionsOverlay -> ToChatOptions() -> IChatClient.
# --------------------------------------------------------------------------------------
def overlay():
    W, H = 940, 400
    b = []
    b.append(caption(W / 2, 34, "Four tunable targets \u2192 one serializable overlay \u2192 a real ChatOptions", 15.5, "700"))
    targets = [
        (BLUE,   "Instructions",      "the system prompt", "overlay.Instructions"),
        (GREEN,  "Tool descriptions", "how tools are described", "overlay.ToolDescriptions"),
        (AMBER,  "Model selection",   "quality-vs-tokens pick", "overlay.Model"),
        (VIOLET, "Skills",            "reusable prompt fragments", "overlay.Skills[]"),
    ]
    tw, th, tgap, tx, ty = 250, 62, 16, 44, 66
    for i, (fill, head, sub, field) in enumerate(targets):
        y = ty + i * (th + tgap)
        b.append(rrect(tx, y, tw, th, fill, 10))
        b.append(text(tx + 14, y + 25, head, 14, "#ffffff", "start", "700"))
        b.append(text(tx + 14, y + 44, sub, 11, "#e5edff", "start"))
        b.append(line(tx + tw, y + th / 2, 360, y + th / 2))
    b.append(caption(tx + tw / 2, ty - 14, "the four Foundry Agent Optimizer targets", 11.5, "600", fill=MUTED))
    # overlay card
    ox, oy, ow, oh = 360, 66, 250, 300
    b.append(rrect(ox, oy, ow, oh, SLATE, 12))
    b.append(text(ox + ow / 2, oy + 28, "ChatOptionsOverlay", 15, "#ffffff", "middle", "700"))
    b.append(text(ox + ow / 2, oy + 45, "a small JSON record you can", 10.5, "#cbd5e1", "middle"))
    b.append(text(ox + ow / 2, oy + 59, "diff, review, and re-load", 10.5, "#cbd5e1", "middle"))
    rows = ["Instructions", "ToolDescriptions{}", "EnabledTools[] / ToolChoice", "Model", "Skills[] \u2014 desc + body"]
    for i, rrow in enumerate(rows):
        ry = oy + 78 + i * 34
        b.append(chip(ox + 16, ry, ow - 32, 26, rrow, CHIP, CHIP_TEXT, 11.5, 7, "600"))
    b.append(text(ox + ow / 2, oy + oh - 14, "decoding (temp, seed) held fixed", 10, "#cbd5e1", "middle", "500"))
    # ToChatOptions -> IChatClient
    b.append(line(ox + ow, oy + oh / 2, 700, oy + oh / 2))
    b.append(box(700, oy + oh / 2 - 34, 180, 68, [("ToChatOptions()", {"size": 13.5, "weight": "700"}), ("project onto a real", {"size": 10.5, "fill": "#e5edff"}), ("Microsoft.Extensions.AI", {"size": 10.5, "fill": "#e5edff"})], INDIGO, lh=15))
    b.append(line(790, oy + oh / 2 + 34, 790, 316))
    b.append(box(700, 316, 180, 44, [("IChatClient \u2014 any provider", {"size": 12.5, "weight": "700"})], TEAL))
    b.append(caption(790, 378, "runtime = a plain IChatClient + overlay", 10.5, "500", fill=MUTED))
    document("overlay-targets.svg", W, H,
             "Four targets map onto the ChatOptionsOverlay",
             "The four Foundry Agent Optimizer targets \u2014 instructions, tool descriptions, model selection, and skills \u2014 "
             "each map onto a field of a small serializable ChatOptionsOverlay record (Instructions, ToolDescriptions, "
             "EnabledTools/ToolChoice, Model, Skills). ToChatOptions() projects the overlay onto a real Microsoft.Extensions.AI "
             "ChatOptions that runs on any IChatClient provider; decoding parameters such as temperature and seed are held fixed.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 4. Train vs held-out validation.
# --------------------------------------------------------------------------------------
def split():
    W, H = 860, 340
    b = []
    b.append(caption(W / 2, 36, "Train on one split, report on another", 16, "700"))
    b.append(caption(W / 2, 58, "don't grade the optimizer on its own homework", 12.5, "500", italic=True))
    # dataset bar
    bx, by, bw, bh = 70, 92, 720, 58
    tw = int(bw * 2 / 3)
    b.append(rrect(bx, by, tw, bh, GREEN, 10))
    b.append(text(bx + tw / 2, by + bh / 2 - 3, "TRAINING split", 15, "#ffffff", "middle", "700"))
    b.append(text(bx + tw / 2, by + bh / 2 + 15, 'everything not tagged "validation"', 10.5, "#dcfce7", "middle"))
    b.append(rrect(bx + tw + 6, by, bw - tw - 6, bh, AMBER, 10))
    b.append(text(bx + tw + 6 + (bw - tw - 6) / 2, by + bh / 2 - 3, "VALIDATION", 13.5, "#ffffff", "middle", "700"))
    b.append(text(bx + tw + 6 + (bw - tw - 6) / 2, by + bh / 2 + 15, 'held out', 10.5, "#fde68a", "middle"))
    b.append(caption(bx, by - 10, "one labelled dataset", 11, "600", "start", MUTED))
    # loop on train
    ly = by + bh + 58
    b.append(box(bx, ly, tw, 74, [("the GEPA loop tunes here", {"size": 13, "weight": "700"}), ("reflect \u2192 mutate \u2192 evaluate \u2192 select,", {"size": 10.5, "fill": "#eef2ff"}), ("over and over on TRAIN only", {"size": 10.5, "fill": "#eef2ff"})], VIOLET, lh=15))
    b.append(path(f"M {bx + tw/2} {by + bh} L {bx + tw/2} {ly}", GREEN, 2.5, True))
    # report on val
    vx = bx + tw + 6
    vwd = bw - tw - 6
    b.append(box(vx, ly, vwd, 74, [("the headline number", {"size": 12.5, "weight": "700"}), ("measured ONCE, here", {"size": 10.5, "fill": "#fde68a"}), ("\u2014 honest generalization", {"size": 10.5, "fill": "#fde68a"})], "#92400e", lh=15))
    b.append(path(f"M {vx + vwd/2} {by + bh} L {vx + vwd/2} {ly}", AMBER, 2.5, True))
    b.append(caption(W / 2, ly + 74 + 30, "Instructions: 0.682 \u2192 0.898  \u00b7  Tools: 0.863 \u2192 0.938   (held-out validation)", 12, "600"))
    document("train-val-split.svg", W, H,
             "Training versus held-out validation",
             "One labelled dataset is divided into a training split (everything not tagged validation) and a held-out "
             "validation split. The GEPA loop tunes repeatedly on the training split only; the headline number is measured "
             "once on the untouched validation split, so it reflects honest generalization rather than memorization. Example "
             "held-out results: instructions improve from 0.682 to 0.898 and tools from 0.863 to 0.938.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 5. Composite scoring.
# --------------------------------------------------------------------------------------
def scoring():
    W, H = 940, 440
    b = []
    b.append(caption(W / 2, 34, "Evaluation is the engine \u2014 what the optimizer actually maximizes", 15.5, "700"))
    # Answer-quality breakdown
    ax, ay, aw, ah = 44, 60, 470, 196
    b.append(rrect(ax, ay, aw, ah, CHIP2, 12))
    b.append(text(ax + aw / 2, ay + 24, "Answer score  (when a reference answer exists)", 13, CHIP_TEXT, "middle", "700"))
    parts = [
        (GREEN,  "Equivalence", "answer vs reference \u2014 primary signal"),
        (BLUE,   "F1", "token overlap with the reference"),
        (INDIGO, "[context] citation", "did it cite the grounding?"),
        (TEAL,   "latency", "small term \u2014 faster is better"),
    ]
    for i, (fill, head, sub) in enumerate(parts):
        cy = ay + 42 + i * 30
        b.append(rrect(ax + 16, cy, 150, 24, fill, 7))
        b.append(text(ax + 24, cy + 16, head, 11.5, "#ffffff", "start", "700"))
        b.append(text(ax + 178, cy + 16, sub, 11, CHIP2_TEXT, "start"))
        if i < 3:
            b.append(text(ax + 172, cy + 40, "+", 15, MUTED, "middle", "700"))
    # groundedness guardrail
    gy = ay + ah - 8
    b.append(rrect(ax + 16, gy - 18, aw - 32, 22, "#fee2e2", 7))
    b.append(text(ax + aw / 2, gy - 3, "\u2212 Groundedness guardrail: subtracts only when an answer drifts off-context", 10.5, "#991b1b", "middle", "600"))
    # Unified composite
    ux, uy, uw, uh = 560, 60, 340, 168
    b.append(rrect(ux, uy, uw, uh, SLATE, 12))
    b.append(text(ux + uw / 2, uy + 24, "Unified composite \u2208 [0, 1]", 13.5, "#ffffff", "middle", "700"))
    b.append(text(ux + uw / 2, uy + 40, "weighted mean over the objectives", 10.5, "#cbd5e1", "middle"))
    b.append(text(ux + uw / 2, uy + 54, "that apply to each task", 10.5, "#cbd5e1", "middle"))
    objs = [("Answer", GREEN), ("Tool  (right tool? 1/0)", BLUE), ("Skill  (right skill fired? 1/0)", VIOLET), ("Tokens  (cost proxy \u2014 fewer is better)", AMBER)]
    for i, (o, c) in enumerate(objs):
        oy2 = uy + 70 + i * 24
        b.append(rrect(ux + 18, oy2, 12, 12, c, 3))
        b.append(text(ux + 38, oy2 + 11, o, 11.5, "#e2e8f0", "start", "600"))
    b.append(line(ax + aw, ay + ah / 2, ux, uy + uh / 2))
    b.append(text((ax + aw + ux) / 2, ay + ah / 2 - 8, "feeds", 10.5, MUTED, "middle", "600"))
    # deterministic vs judge footnote
    fy = 280
    b.append(rrect(44, fy, 856, 132, CHIP2, 12))
    b.append(text(72, fy + 26, "Two kinds of evaluator, on purpose", 13, CHIP_TEXT, "start", "700"))
    b.append(rrect(72, fy + 42, 370, 32, "#ffffff", 8, "#cbd5e1"))
    b.append(text(88, fy + 62, "Deterministic \u2014 expected-tool / skill checks, [context] citation,", 11, CHIP2_TEXT, "start"))
    b.append(rrect(72, fy + 82, 370, 32, "#ffffff", 8, "#cbd5e1"))
    b.append(text(88, fy + 102, "token count.  Cheap, offline, exactly reproducible.", 11, CHIP2_TEXT, "start"))
    b.append(rrect(490, fy + 42, 386, 32, "#ffffff", 8, "#cbd5e1"))
    b.append(text(506, fy + 62, "LLM-as-judge \u2014 Equivalence, F1, Groundedness from", 11, CHIP2_TEXT, "start"))
    b.append(rrect(490, fy + 82, 386, 32, "#ffffff", 8, "#cbd5e1"))
    b.append(text(506, fy + 102, "Microsoft.Extensions.AI.Evaluation, scored by a judge client.", 11, CHIP2_TEXT, "start"))
    document("composite-scoring.svg", W, H,
             "The composite evaluation rubric",
             "Evaluation is the signal the optimizer maximizes. When a task has a reference answer, the answer score sums "
             "Equivalence (the primary signal), F1, a required [context] citation, and a small latency term, with a "
             "Groundedness guardrail that only subtracts when an answer drifts off the supplied context. That answer score "
             "feeds a unified composite in the zero-to-one range: a weighted mean over the objectives that apply to each task "
             "(Answer, Tool, Skill, and a Tokens cost proxy). Some evaluators are deterministic and offline; others are "
             "LLM-as-judge from Microsoft.Extensions.AI.Evaluation.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 6. Observability vs evaluation.
# --------------------------------------------------------------------------------------
def obs_vs_eval():
    W, H = 900, 360
    b = []
    b.append(caption(W / 2, 34, "Two concerns that are easy to conflate", 16, "700"))
    # shared call in the middle top
    b.append(box(W / 2 - 120, 56, 240, 44, [("one IChatClient call", {"size": 13, "weight": "700"})], SLATE))
    b.append(line(W / 2 - 60, 100, 250, 138))
    b.append(line(W / 2 + 60, 100, 650, 138))
    # left lane: observability
    lx, ly, lw, lh = 60, 138, 360, 176
    b.append(rrect(lx, ly, lw, lh, "#dbeafe", 12))
    b.append(text(lx + lw / 2, ly + 28, "Observability", 15, "#1e3a8a", "middle", "700"))
    b.append(text(lx + lw / 2, ly + 46, "what happened on the wire", 11.5, "#1e40af", "middle", "500"))
    for i, s in enumerate(["UseLogging() \u2014 full request / response", "UseOpenTelemetry() \u2014 GenAI spans + trajectory", "latency \u00b7 tokens \u00b7 message history"]):
        b.append(rrect(lx + 18, ly + 62 + i * 30, lw - 36, 24, "#ffffff", 7))
        b.append(text(lx + 30, ly + 78 + i * 30, s, 10.8, "#1e3a8a", "start", "500"))
    b.append(text(lx + lw / 2, ly + lh - 12, "for humans reading traces", 11, "#1e40af", "middle", "600", italic=True))
    # right lane: evaluation
    rx, ry2, rw, rh = 480, 138, 360, 176
    b.append(rrect(rx, ry2, rw, rh, "#dcfce7", 12))
    b.append(text(rx + rw / 2, ry2 + 28, "Evaluation", 15, "#14532d", "middle", "700"))
    b.append(text(rx + rw / 2, ry2 + 46, "did the answer earn score?", 11.5, "#166534", "middle", "500"))
    for i, s in enumerate(["evaluators + harness (composite rubric)", "[context] citation \u00b7 latency \u2192 metrics", "deterministic checks + LLM-as-judge"]):
        b.append(rrect(rx + 18, ry2 + 62 + i * 30, rw - 36, 24, "#ffffff", 7))
        b.append(text(rx + 30, ry2 + 78 + i * 30, s, 10.8, "#14532d", "start", "500"))
    b.append(text(rx + rw / 2, ry2 + rh - 12, "the signal the optimizer maximizes", 11, "#166534", "middle", "600", italic=True))
    document("observability-vs-evaluation.svg", W, H,
             "Observability versus evaluation",
             "From a single IChatClient call, Attune separates two concerns. Observability captures what happened on the wire "
             "\u2014 latency, tokens, and the message trajectory \u2014 through Microsoft.Extensions.AI middleware (UseLogging and "
             "UseOpenTelemetry); it is for humans reading traces. Evaluation asks whether the answer earned score, through the "
             "evaluators and harness (deterministic checks plus LLM-as-judge); it is the signal the optimizer maximizes.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 7. Progressive disclosure for skills.
# --------------------------------------------------------------------------------------
def disclosure():
    W, H = 900, 400
    b = []
    b.append(caption(W / 2, 34, "Progressive disclosure \u2014 advertise every skill, inject only what fires", 15, "700"))
    # task
    b.append(box(40, 70, 190, 52, [("incoming task", {"size": 12.5, "weight": "700"}), ('"\u2026area of a triangle?"', {"size": 10.5, "fill": "#e5edff"})], SLATE, lh=15))
    # catalog (always visible)
    cx, cy, cw, ch = 280, 62, 300, 250
    b.append(rrect(cx, cy, cw, ch, "#dbeafe", 12))
    b.append(text(cx + cw / 2, cy + 24, "Skill CATALOG \u2014 always in the prompt", 12, "#1e3a8a", "middle", "700"))
    b.append(text(cx + cw / 2, cy + 40, "name + one-line description only", 10.5, "#1e40af", "middle"))
    skills = [("geometry-helper", "area, perimeter, volume", True),
              ("number-theory", "gcd, lcm, factors", False),
              ("kinematics", "motion, velocity, displacement", False)]
    for i, (name, desc, fires) in enumerate(skills):
        yy = cy + 56 + i * 62
        b.append(rrect(cx + 16, yy, cw - 32, 52, "#ffffff", 8, GREEN if fires else "#cbd5e1", 2.5 if fires else 1.2))
        b.append(text(cx + 30, yy + 21, name, 12, CHIP_TEXT, "start", "700"))
        b.append(text(cx + 30, yy + 39, desc, 10.5, CHIP2_TEXT, "start"))
        if fires:
            b.append(text(cx + cw - 30, yy + 30, "\u2713 matches", 10.5, GREEN, "end", "700"))
    b.append(line(230, 96, cx, 96))
    b.append(text(cx + cw / 2, cy + ch - 12, "the activation cue is the optimizable lever (skilldesc:)", 9.8, "#1e40af", "middle", "500"))
    # injected body (only the match)
    ix, iy, iw, ih = 630, 120, 230, 150
    b.append(rrect(ix, iy, iw, ih, GREEN, 12))
    b.append(text(ix + iw / 2, iy + 26, "injected BODY", 13, "#ffffff", "middle", "700"))
    b.append(text(ix + iw / 2, iy + 43, "only for the skill that fired", 10.5, "#dcfce7", "middle"))
    for i, s in enumerate(["full step-by-step", "instructions for the", "matched skill \u2014 added", "to the system prompt"]):
        b.append(text(ix + iw / 2, iy + 66 + i * 18, s, 10.8, "#ffffff", "middle", "500"))
    b.append(path(f"M {cx + cw} {cy + 56 + 26} Q {ix - 30} {cy + 80} {ix} {iy + ih/2}", GREEN, 2.6, True))
    b.append(caption(W / 2, H - 22, "unmatched skills stay as one-liners \u2192 the prompt stays small", 12, "600", italic=True))
    document("progressive-disclosure.svg", W, H,
             "Progressive disclosure for skills",
             "The model always sees the full skill catalog \u2014 each skill's name and one-line description \u2014 but only the "
             "body of a skill whose description matches the incoming task is injected into the system prompt. In the example, a "
             "triangle-area task matches the geometry-helper skill, whose full step-by-step body is added; the other skills stay "
             "as one-line catalog entries so the prompt stays small. The activation cue (the description) is the optimizable lever.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 8. BFCL two-arm ablation.
# --------------------------------------------------------------------------------------
def bfcl():
    W, H = 940, 430
    b = []
    b.append(caption(W / 2, 34, "A controlled ablation \u2014 when does tuning tool descriptions help?", 15.5, "700"))
    b.append(caption(W / 2, 55, "same BFCL questions & ground truth; only the tool NAME channel differs", 12, "500", italic=True))

    def arm(x, title, fill, name_ex, note, base, opt, moves):
        bb = []
        aw, ah = 400, 300
        bb.append(rrect(x, 78, aw, ah, CHIP2, 12))
        bb.append(rrect(x, 78, aw, 40, fill, 12))
        bb.append(text(x + aw / 2, 103, title, 14.5, "#ffffff", "middle", "700"))
        bb.append(rrect(x + 20, 132, aw - 40, 34, "#ffffff", 7, "#cbd5e1"))
        bb.append(text(x + aw / 2, 153, name_ex, 12, CHIP_TEXT, "middle", "600"))
        bb.append(text(x + aw / 2, 186, note[0], 11, CHIP2_TEXT, "middle"))
        bb.append(text(x + aw / 2, 202, note[1], 11, CHIP2_TEXT, "middle"))
        # mini bar chart: baseline vs optimized tool score
        gx, gy, gw, gh = x + 60, 320, 280, 90
        bb.append(line(gx, gy - gh, gx, gy, MUTED, 1.5, marker=False))
        bb.append(line(gx, gy, gx + gw, gy, MUTED, 1.5, marker=False))
        bb.append(text(gx - 8, gy - gh, "1.0", 9, MUTED, "end"))
        bb.append(text(gx - 8, gy + 2, "0", 9, MUTED, "end"))
        for i, (lab, val, col) in enumerate([("baseline", base, CONN), ("optimized", opt, fill)]):
            bxp = gx + 50 + i * 130
            bh2 = gh * val
            bb.append(rrect(bxp, gy - bh2, 72, bh2, col, 4))
            bb.append(text(bxp + 36, gy - bh2 - 6, f"{val:.2f}", 11, CHIP_TEXT, "middle", "700"))
            bb.append(text(bxp + 36, gy + 16, lab, 10.5, CHIP2_TEXT, "middle"))
        bb.append(text(x + aw / 2, gy + 40, moves, 11.5, (GREEN if moves.startswith("moves") else "#92400e"), "middle", "700"))
        return "\n".join(bb)

    b.append(arm(40, "NATIVE arm \u2014 self-describing names", AMBER,
                 "math_triangle_area_heron", ("the name alone is enough to pick the tool,", "so the axis SATURATES \u2014 no headroom"),
                 1.00, 1.00, "no-op: 1.00 \u2192 1.00  (nothing to learn)"))
    b.append(arm(500, "OPAQUE arm \u2014 uninformative ids", GREEN,
                 "fn_01 \u2026 fn_13", ("only the DESCRIPTION carries signal, so the", "reflective loop has real headroom to move"),
                 0.14, 0.62, "moves: 0.14 \u2192 0.62  (learned to disambiguate)"))
    document("bfcl-ablation.svg", W, H,
             "The BFCL native-versus-opaque ablation",
             "A controlled ablation on a Berkeley Function-Calling Leaderboard slice. Both arms share the same questions and "
             "ground truth and differ only in the tool name channel. In the native arm, self-describing names like "
             "math_triangle_area_heron let a capable model pick the right tool from the name alone, so the tool axis saturates "
             "at ceiling (about 1.00 to 1.00) and description-tuning is a no-op. In the opaque arm, names are remapped to "
             "uninformative ids (fn_01 to fn_13) so only the description carries signal; the reflective loop rewrites the "
             "descriptions and the tool score moves from about 0.14 to 0.62.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 9. Composition: three planes over one written intent (ASSERT · Attune · ACS).
# --------------------------------------------------------------------------------------
def comp_planes():
    W, H = 1000, 412
    b = []
    b.append(caption(W / 2, 34, "Three planes over one written intent", 16, "700"))
    b.append(caption(W / 2, 55, "one intent, three jobs \u2014 measured, optimized, and governed", 12, "500", italic=True))
    b.append(rrect(40, 74, 920, 26, SLATE, 10))
    b.append(text(W / 2, 91, "one written behavior intent \u2014 the spec", 12, "#e2e8f0", "middle", "600"))
    planes = [
        (VIOLET, "ASSERT", "SPECIFY & MEASURE", "\u201cis it right?\u201d", "measure", "re-express in .NET"),
        (GREEN,  "ATTUNE", "OPTIMIZE",          "\u201ccan it be better?\u201d", "soft \u00b7 probabilistic", "the mini-GEPA loop"),
        (AMBER,  "ACS",    "GOVERN & ENFORCE",  "\u201cis it allowed?\u201d", "hard \u00b7 fail-closed", "consume the SDK"),
    ]
    xs = [40, 360, 680]
    pw, py, ph = 280, 140, 150
    for (fill, head, role, q, nature, chiplbl), x in zip(planes, xs):
        cx = x + pw / 2
        b.append(rrect(x, py, pw, ph, fill, 12))
        b.append(text(cx, py + 30, head, 18, "#ffffff", "middle", "700"))
        b.append(text(cx, py + 52, role, 12, "#e5edff", "middle", "700"))
        b.append(text(cx, py + 78, q, 15, "#ffffff", "middle", "400", italic=True))
        b.append(text(cx, py + 100, nature, 11.5, "#e5edff", "middle", "600"))
        b.append(chip(cx - 78, py + 114, 156, 24, chiplbl, "#ffffff", fill, 11, 8, "700"))
        b.append(line(cx, 100, cx, py - 2))
        b.append(line(cx, py + ph, cx, 328))
    b.append(rrect(40, 330, 920, 26, SLATE, 10))
    b.append(text(W / 2, 347, "one IChatClient (Microsoft.Extensions.AI) \u2014 provider-agnostic anchor", 11.5, "#e2e8f0", "middle", "600"))
    b.append(caption(W / 2, 384, "the same anchor, three questions \u2014 compose the planes, don\u2019t collapse them", 12.5, "500", italic=True))
    document("composition-planes.svg", W, H,
             "Three planes over one written intent",
             "A single written behavior intent feeds three planes that all sit over one IChatClient. ASSERT specifies and "
             "measures (\u201cis it right?\u201d), re-expressed in .NET on Microsoft.Extensions.AI.Evaluation. Attune optimizes "
             "(\u201ccan it be better?\u201d), a soft probabilistic mini-GEPA loop. ACS governs and enforces (\u201cis it "
             "allowed?\u201d), a hard fail-closed control consumed through the Agent Control Specification .NET SDK. The three "
             "planes compose over the same provider-agnostic anchor rather than being collapsed into one.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 10. The .NET-first composition stack (the actual shipped types) + the asymmetry.
# --------------------------------------------------------------------------------------
def comp_stack():
    W, H = 1000, 448
    b = []
    b.append(caption(W / 2, 34, "The .NET-first composition stack", 16, "700"))
    b.append(caption(W / 2, 55, "re-express ASSERT\u2019s technique; consume ACS\u2019s contract", 12, "500", italic=True))
    cols = [
        (VIOLET, "MEASURE \u2014 ASSERT, re-expressed",
         ["BehaviorTaxonomy", "TaxonomyTestSetGenerator", "TaxonomyGroundedEvaluator", "TaxonomyScorecard"],
         "on Microsoft.Extensions.AI.Evaluation", "re-express \u2014 net-new .NET"),
        (GREEN, "OPTIMIZE \u2014 Attune",
         ["ChatOptionsOverlay", "UnifiedEvaluationHarness", "AttuneGepaOptimizer", "OverlayChatClient"],
         "the existing mini-GEPA loop", "reuse \u2014 the optimizer"),
        (AMBER, "GOVERN \u2014 ACS, consumed",
         ["AcsManifestScaffold", "AcsVerdictEvaluator", "GuardedOverlay \u00b7 AsGuarded", "StubAgentControlRuntime"],
         "on AgentControlSpecification SDK", "consume \u2014 beta ACS SDK"),
    ]
    xs = [40, 360, 680]
    cw = 280
    for (fill, header, items, note, stance), x in zip(cols, xs):
        cx = x + cw / 2
        b.append(box(x, 78, cw, 34, [header], fill, size=12.5, weight="700"))
        for i, name in enumerate(items):
            cy = 124 + i * 38
            b.append(chip(x + 15, cy, cw - 30, 30, name, CHIP, CHIP_TEXT, 12, 8, "600"))
            if i < len(items) - 1:
                b.append(line(cx, cy + 30, cx, cy + 38, CONN, 1.8))
        b.append(caption(cx, 300, note, 10.5, "600", italic=True))
        b.append(chip(x, 316, cw, 28, stance, fill, "#ffffff", 12, 8, "700"))
        b.append(line(cx, 344, cx, 364))
    b.append(rrect(40, 366, 920, 26, SLATE, 10))
    b.append(text(W / 2, 383, "one IChatClient \u2014 every role is a client (system \u00b7 judge \u00b7 reflector \u00b7 guarded)", 11, "#e2e8f0", "middle", "600"))
    b.append(caption(W / 2, 414, "the substrate is shared; only the front-ends differ", 12, "500", italic=True))
    document("composition-dotnet-stack.svg", W, H,
             "The .NET-first composition stack",
             "Three columns of the actual shipped .NET types over one IChatClient. The measure column re-expresses ASSERT\u2019s "
             "technique as net-new .NET on Microsoft.Extensions.AI.Evaluation: BehaviorTaxonomy, TaxonomyTestSetGenerator, "
             "TaxonomyGroundedEvaluator, TaxonomyScorecard. The optimize column reuses Attune\u2019s existing mini-GEPA loop: "
             "ChatOptionsOverlay, UnifiedEvaluationHarness, AttuneGepaOptimizer, OverlayChatClient. The govern column consumes "
             "the beta Agent Control Specification SDK: AcsManifestScaffold, AcsVerdictEvaluator, GuardedOverlay via AsGuarded, "
             "and a StubAgentControlRuntime for offline tests. The asymmetry: build the measurement technique, consume the "
             "control contract.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 11. The seams: real .NET types and artifacts on every edge.
# --------------------------------------------------------------------------------------
def comp_seams():
    W, H = 1000, 470
    b = []
    b.append(caption(W / 2, 34, "The seams \u2014 what wires to what", 16, "700"))
    b.append(caption(W / 2, 55, "real .NET types and artifacts on every edge", 12, "500", italic=True))
    lx, lw = 60, 210
    spine = [
        (CHIP, "intent text", False),
        (VIOLET, "BehaviorSpecCompiler", True),
        (CHIP, "BehaviorTaxonomy", False),
        (VIOLET, "TaxonomyTestSetGenerator", True),
        (CHIP, "UnifiedScenario[ ]", False),
        (GREEN, "AttuneGepaOptimizer", True),
        (GREEN, ["optimized", "ChatOptionsOverlay"], True),
    ]
    ys = [92 + i * 50 for i in range(len(spine))]
    nodeh = 38
    cxL = lx + lw / 2
    b.append(caption(cxL, 82, "SPEC PIPELINE", 11, "700", fill=MUTED))
    for (fill, label, colored), y in zip(spine, ys):
        if colored:
            b.append(box(lx, y, lw, nodeh, label if isinstance(label, list) else [label], fill, size=12, weight="700", lh=14))
        else:
            b.append(chip(lx, y, lw, nodeh, label, CHIP, CHIP_TEXT, 12, 8, "700"))
    for i in range(len(spine) - 1):
        b.append(line(cxL, ys[i] + nodeh, cxL, ys[i + 1]))
    # branch: BehaviorTaxonomy.PolicyRef -> ACS manifest artifact
    ty = ys[2] + nodeh / 2
    b.append(line(lx + lw, ty, 360, ty))
    b.append(text((lx + lw + 360) / 2, ty - 8, "PolicyRef", 10.5, MUTED, "middle", "600", italic=True))
    b.append(box(360, ys[2], 190, nodeh, ["AcsManifestScaffold"], AMBER, size=12, weight="700"))
    b.append(line(360 + 190, ty, 600, ty))
    b.append(chip(600, ys[2], 220, nodeh, "manifest.yaml + policy.rego", CHIP, CHIP_TEXT, 11.5, 8, "700"))
    b.append(caption(710, ys[2] + nodeh + 16, "GOVERN artifact \u2014 audited, portable", 10.5, "600", italic=True))
    # branch: optimized overlay -> three consumers (measure / soft / hard)
    oy = ys[6] + nodeh / 2
    busx = 300
    b.append(line(lx + lw, oy, busx, oy, CONN, 2.5, marker=False))
    cbx, cbw, cbh = 360, 300, 44
    consumers = [
        (VIOLET, ["TaxonomyScorecard", "\u2192 scores.jsonl (before / after)"], "MEASURE \u2014 is it right?", 250),
        (AMBER,  ["AcsVerdictEvaluator \u00b7 EvaluateOnly", "\u2192 AcsVerdict / AcsOverRefusal"], "SOFT \u2014 optimize signal", 320),
        (AMBER,  ["GuardedOverlay \u00b7 AsGuarded", "\u2192 guarded IChatClient"], "HARD \u2014 fail-closed", 390),
    ]
    for (fill, lines, cap, cy) in consumers:
        b.append(path(f"M {busx} {oy} L {busx} {cy + cbh / 2} L {cbx} {cy + cbh / 2}"))
        b.append(box(cbx, cy, cbw, cbh, lines, fill, size=11, weight="600", lh=15))
        b.append(caption(cbx + cbw + 8, cy + cbh / 2 + 4, cap, 10.5, "600", anchor="start", italic=True))
    # dashed feedback: the soft verdict demotes the optimizer (never rewards blocking)
    b.append(path(f"M {cbx} 350 L 315 350 L 315 372 L {lx + lw} 372", color=RED, dash="5 4"))
    b.append(text(320, 344, "demote-only", 10.5, RED, "start", "700"))
    document("composition-seams.svg", W, H,
             "The composition seams",
             "The wiring of the composition, with real .NET types on every edge. A vertical spec pipeline runs from intent "
             "text through BehaviorSpecCompiler to BehaviorTaxonomy, TaxonomyTestSetGenerator, UnifiedScenario array, "
             "AttuneGepaOptimizer, and an optimized ChatOptionsOverlay. From the taxonomy, a PolicyRef edge scaffolds an ACS "
             "manifest.yaml plus policy.rego via AcsManifestScaffold. The optimized overlay fans out to three consumers: "
             "TaxonomyScorecard measures into scores.jsonl (decoupled before and after), AcsVerdictEvaluator in EvaluateOnly "
             "produces AcsVerdict and AcsOverRefusal as a demote-only signal fed back to the optimizer, and GuardedOverlay via "
             "AsGuarded yields a guarded IChatClient for fail-closed serving.",
             "\n".join(b))


# --------------------------------------------------------------------------------------
# 12. The composition lifecycle loop: spec -> measure -> optimize -> govern -> audit.
# --------------------------------------------------------------------------------------
def comp_lifecycle():
    W, H = 1000, 316
    b = []
    b.append(caption(W / 2, 34, "The composition lifecycle \u2014 spec to audit", 16, "700"))
    b.append(caption(W / 2, 55, "one loop across all three planes", 12, "500", italic=True))
    b.append(rrect(40, 72, 922, 22, SLATE, 10))
    b.append(text(W / 2, 87, "one written intent \u2014 compiled once, honored by all three planes", 11.5, "#e2e8f0", "middle", "600"))
    stages = [
        (VIOLET, "SPEC",     ["compile intent \u2192", "BehaviorTaxonomy"], "samples 15 \u00b7 17"),
        (INDIGO, "MEASURE",  ["behavior scorecard", "(ASSERT)"], "sample 15"),
        (GREEN,  "OPTIMIZE", ["mini-GEPA, demote", "on ACS EvaluateOnly"], "sample 17"),
        (AMBER,  "GOVERN",   ["scaffold + AsGuarded", "(fail-closed)"], "sample 16"),
        (TEAL,   "AUDIT",    ["manifest \u00b7 overlay", "\u00b7 scores.jsonl"], "sample 17"),
    ]
    bw, bh, gap, y = 170, 104, 18, 106
    xs = [40 + i * (bw + gap) for i in range(5)]
    for (fill, head, sub, smp), x in zip(stages, xs):
        b.append(box(x, y, bw, bh, [(head, {"size": 16, "weight": "700"})] + [(s, {"size": 11, "fill": "#e5edff"}) for s in sub], fill, lh=16))
        b.append(chip(x + bw / 2 - 48, y + bh - 16, 96, 20, smp, "#ffffff", fill, 10, 10, "700"))
    for i in range(4):
        b.append(line(xs[i] + bw, y + bh / 2, xs[i + 1], y + bh / 2))
    y2 = y + bh + 40
    b.append(path(f"M {xs[4] + bw / 2} {y + bh} L {xs[4] + bw / 2} {y2} L {xs[0] + bw / 2} {y2} L {xs[0] + bw / 2} {y + bh}"))
    b.append(caption(W / 2, y2 + 18, "\u2026then refine the intent and measure again \u2014 governance closes the loop", 12, "500", italic=True))
    document("composition-lifecycle-loop.svg", W, H,
             "The composition lifecycle loop",
             "A five-stage cycle over one written intent. Spec compiles the intent into a BehaviorTaxonomy (samples 15 and 17). "
             "Measure runs the ASSERT-shaped behavior scorecard (sample 15). Optimize runs the mini-GEPA loop, demoting on an "
             "ACS EvaluateOnly verdict (sample 17). Govern scaffolds a manifest and enforces it fail-closed with AsGuarded "
             "(sample 16). Audit persists the manifest, the optimized overlay, and scores.jsonl (sample 17). An arrow returns "
             "from audit to the start: refine the intent and measure again \u2014 governance closes the loop.",
             "\n".join(b))


def main():
    os.makedirs(OUT, exist_ok=True)
    loop(); gepa(); overlay(); split(); scoring(); obs_vs_eval(); disclosure(); bfcl()
    comp_planes(); comp_stack(); comp_seams(); comp_lifecycle()
    print("done \u2014 12 diagrams in docs/assets/")


if __name__ == "__main__":
    main()
