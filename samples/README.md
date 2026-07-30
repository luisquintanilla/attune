# Attune samples

Standalone .NET 10 file-based apps, each showcasing one Attune feature. They share the
`Attune.Core` library through a `#:project` reference, so run them from the **repository
root**:

```bash
dotnet run samples/01-overlay-roundtrip.cs
```

Samples 01–03, 11, 15, and 16 are **offline** and need no cloud access (six total).
Samples 04–10, 12–14, and 17 are **live** and call Azure OpenAI (ten total). There is no
sample 07 — the number is intentionally unused, not missing.

| # | Sample | What it shows | Needs Azure? |
| --- | --- | --- | :---: |
| 01 | `01-overlay-roundtrip.cs` | Build a `ChatOptionsOverlay`, project it onto `ChatOptions`, save/load it, and verify the round-trip is lossless | No |
| 02 | `02-logging-middleware.cs` | Wrap an inline stub `IChatClient` with the built-in `UseLogging()` middleware to log the full request/response messages | No |
| 03 | `03-custom-evaluators.cs` | Author/run the custom `ConsoleSignalsEvaluator` and `ExpectedToolEvaluator` against canned responses (no judge model) | No |
| 04 | `04-instruction-optimization.cs` | Target 1: reflectively optimize the system instruction, reporting on a held-out validation split | Yes |
| 05 | `05-tool-optimization.cs` | Target 2: optimize tool descriptions against generic distractor tools | Yes |
| 06 | `06-apply-optimized-overlay.cs` | Load a saved overlay and apply it to a fresh function-invoking client for a grounded, tool-using answer | Yes |
| 08 | `08-otel-observability.cs` | Wrap a client with the built-in `UseOpenTelemetry()` middleware (`EnableSensitiveData`) + a console exporter to capture the trace and the chat-history trajectory of a tool-using call | Yes |
| 09 | `09-model-selection.cs` | Target 3: evaluate the same task across several model deployments and pick the best quality-to-cost option (cost = tokens) | Yes |
| 10 | `10-skill-optimization.cs` | Target 4: optimize reusable **skills** — improve a weak skill body and **discover** a brand-new skill — with progressive-disclosure activation | Yes |
| 11 | `11-foundry-config-export.cs` | Project one overlay (all four axes) into Foundry's `.agent_configs/<agent>/` layout — `metadata.yaml` + `instructions.md` + `tools.json` + `skills/<name>/SKILL.md` | No |
| 12 | `12-full-optimization.cs` | Unified all-in-one optimization (mini-GEPA): optimizes instructions + tool descriptions + skills together over ONE dataset with ONE multi-objective rubric, then a separate model sweep — writing ONE `optimized.json` + ONE `scoreboard.md`. LIVE (needs Azure OpenAI); run from repo root: `dotnet run samples/12-full-optimization.cs` | Yes |
| 13 | `13-bfcl-tool-selection.cs` | Tool axis on a curated **[BFCL](https://gorilla.cs.berkeley.edu/leaderboard.html)** slice with native self-describing names — reuses the mini-GEPA optimizer/harness. The axis **saturates** (names alone select correctly), so description-tuning is a near no-op — a *finding*, not a bug | Yes |
| 14 | `14-bfcl-tool-selection-opaque.cs` | The **ablation**: the same BFCL slice with every tool renamed to an opaque `fn_NN` id, so the description is the only selection signal — the tool score moves (≈ 0.14 → 0.62). Pair with 13; see [`docs/methodology-bfcl.md`](../docs/methodology-bfcl.md) | Yes |
| 15 | `15-spec-to-evals.cs` | **Composition (ASSERT plane).** One written intent → a `BehaviorTaxonomy` → a stratified `UnifiedScenario` test-set → a before/after **behavior scorecard** (weak vs. strong agent, 100 % → 0 % violations) with a deterministic stub judge. The ASSERT *shape* re-expressed on `Microsoft.Extensions.AI.Evaluation`. See [`docs/composition.md`](../docs/composition.md) | No |
| 16 | `16-govern-optimized-overlay.cs` | **Composition (ACS plane).** The same taxonomy drives three ACS surfaces: **scaffold** a validated `manifest.yaml` + `policy.rego`, a **soft** `EvaluateOnly` verdict → demote-only optimizer signal, and a **hard** `AsGuarded` serving path (a denied turn throws). Offline via `StubAgentControlRuntime` | No |
| 17 | `17-spec-to-governed-loop.cs` | **Composition (full loop).** spec → evals → **measure** → **optimize** (mini-GEPA demoting on ACS `EvaluateOnly`) → **govern** (`AsGuarded`) → **audit** (writes the manifest + overlay + scores). All three planes over one `IChatClient`. LIVE; run from repo root: `dotnet run samples/17-spec-to-governed-loop.cs` | Yes |

## Prerequisites for the live samples (04–10, 12–14, 17)

- **.NET 10 SDK**
- **`az login`** — authentication uses `DefaultAzureCredential`
- The three `Attune.Local.Spike` user secrets:

```bash
dotnet user-secrets set AzureOpenAI:Endpoint "<endpoint>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:SystemDeployment "<chat-deployment>" --id Attune.Local.Spike
dotnet user-secrets set AzureOpenAI:JudgeDeployment "<judge-deployment>" --id Attune.Local.Spike
```

Samples 04–06 use tiny inline datasets and clean up any temp files they write. Sample 08
makes a single tool-using call and writes nothing; it additionally pulls the `OpenTelemetry` +
`OpenTelemetry.Exporter.Console` packages to print spans to the console. Sample 12 reads the
repository unified dataset and writes the git-ignored `optimized.json` / `scoreboard.md`
artifacts, so run it from the repository root.

Sample 09 searches a **model space**: set an optional comma-separated `AzureOpenAI:SystemDeployments`
secret (otherwise it falls back to the single `SystemDeployment` and has nothing to compare):

```bash
dotnet user-secrets set "AzureOpenAI:SystemDeployments" "gpt-4.1-mini,gpt-4.1" --id Attune.Local.Spike
```

Sample 10 reads the repository-root `skill-scenarios.json` (population items a baseline skill
covers, plus elevation items no baseline skill covers — the discovery target), so run it from
the repository root too.

Sample 11 is **offline** and self-contained: it writes a Foundry `.agent_configs/` tree to a
temp directory, prints it, and cleans up. Run it from anywhere.

Samples 13 and 14 are a matched **BFCL** pair — the same curated slice and questions, differing
only in the tool *name* channel (native self-describing names vs. opaque `fn_NN` ids). They read
the committed `bfcl-tools.json` / `bfcl-scenarios.json` (and the `bfcl-opaque-*` variants) at the
repository root, so run them from there. Run both and compare; that comparison is the lesson. See
[`docs/methodology-bfcl.md`](../docs/methodology-bfcl.md) for the ablation and
[`../bfcl-slice-provenance.md`](../bfcl-slice-provenance.md) for attribution, the `fn_NN` → native
legend, and the reproducible fetch.

Samples 15–17 are the **composition** arc — how Attune sits between **ASSERT** (measure: "is it
right?") and **ACS** (enforce: "is it allowed?") over one written intent. 15 and 16 are **offline**
(deterministic stubs; run from anywhere) and 17 is the **live** full loop. 16 and 17 additionally
reference `Attune.Governance`, which consumes the beta `AgentControlSpecification` .NET SDK; they set
`JsonSerializerIsReflectionEnabledByDefault=true` because the `AsGuarded` serving path needs it. The
full write-up is [`docs/composition.md`](../docs/composition.md).

