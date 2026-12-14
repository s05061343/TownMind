# TownMind / AgePilot Agent Instructions

## Communication

- Always communicate with the user in Traditional Chinese unless explicitly asked otherwise.
- Confirm material requirements before changing scope or choosing an irreversible design.

## Documentation memory

This repository uses an index-based documentation memory. Before implementing or changing behavior:

1. Read [`doc/INDEX.md`](doc/INDEX.md).
2. Follow only the links relevant to the current task.
3. Treat `doc/decisions/` as binding architecture decisions unless the user explicitly changes them.
4. Update the relevant indexed document in the same change as business behavior.
5. Add new documents to `doc/INDEX.md`; do not create orphan documentation.

Do not load every document by default. The index is the routing layer.

## Current implementation scope

- The `llm` branch implements the economic assistant redesign (Stage 1–4): `doc/proposal.md` →
  `doc/high-level-design.md` → `doc/detailed-design.md` → `doc/tasks/`. Modules M1–M7 are complete;
  [`doc/tasks/progress.md`](doc/tasks/progress.md) is the status source.
- `AgePilot_Project_Plan_v2.md` and the Phase 0 — Vision Spike material are historical context only.
- Current capabilities: human-input arbitration (`CoPilotArbitrator`), non-blocking task ledger plus
  OCR-based acceptance verification (`AutomationController`, ADR 0020), decision authority
  LLM > Runtime Maintenance (ADR 0021), dynamic green-footprint house placement, user-anchored
  minimap resource targets, and the Claude-in-Chrome style control UI (`ControlFrameWindow`,
  `StatusPillWindow`, `WindowCaptureExclusion`).
- Still out of scope: TC rally points, economy buildings other than houses, military micro-management,
  and memory reading.
- The calibration reference is AOE2 DE at 2560×1440, fullscreen, Traditional Chinese UI, HUD scale 50%.
  `config/hud/aoe2de-zh-tw-1920x1080-50.json` is the proportional baseline of that calibration, not an
  independently measured one.
- Use normalized ROI coordinates for proportional mapping.
- Do not claim arbitrary resolution/UI-scale support until anchor calibration and test evidence exist.
- Fail closed: unavailable, stale, contradictory, or low-confidence observations must not trigger advice.

## Engineering rules

- Target `net8.0-windows`; use the repository `global.json` SDK selection.
- Keep `AgePilot.Core` independent from UI and concrete OCR/capture implementations.
- Avoid new runtime dependencies unless their value is validated and documented.
- Every ROI, parser, validation, or mapping change requires an automated regression check.
- Unknown values are represented as unavailable/null, never as zero.
- Preserve user files and unrelated working-tree changes.

## Verification

Before handing off a code change, run:

```powershell
dotnet build AgePilot.sln
dotnet run --project tests/AgePilot.Tests/AgePilot.Tests.csproj
```

The solution must build with 0 errors and 0 warnings (`TreatWarningsAsErrors=true`), and the regression
suite must report `37/37 tests passed.`

Automation behavior is accepted only from a user-operated live trace containing the UI action,
LLM plan, sent input, before/after observations, and confirmation. Diagnostic replay output is not
evidence that live automation works. If a check cannot run, report the exact blocker.
