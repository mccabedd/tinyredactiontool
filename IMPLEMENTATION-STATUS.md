# Implementation status

The development progress record for TinyRedactionTool. Update it at every milestone, candidate build, approval and release, newest first under **Log**. It records where the work stands; what each version does is in CHANGELOG.md, and the evidence is in docs/TEST-RESULTS.md and docs/TRACEABILITY-*.md.

Last updated: 29 November 2026.

## Where things stand

| Item | State |
|---|---|
| Latest published release | **3.5.2** (tag `v3.5.2`, commit 797d610, GitHub release "Latest") |
| Version in development | **3.5.3: scrolling capture rebuilt.** Candidate 1 froze TRT (fixed dfa34ef); candidate 2 clipped a file list at the sides and lost its header (fixed eef5e11, with the wheel-end fix 9143b6a); candidate 3 could not join web pages with animated pictures (fixed 27c7252). Local, not pushed |
| Release candidate | `release/3.5.3/TinyRedactionTool-3.5.3.exe`, fourth candidate (fix 27c7252 for animated pictures on web pages; built from the records commit after it; the folder is not committed). Candidates 1 (d6f38b2), 2 (95d54bd) and 3 (8236d98) are withdrawn |
| Waiting on | Owner's re-test of the fourth candidate and **explicit approval** to publish 3.5.3 |
| Next | 3.6.0 (OCR and Grab & Translate). **Not started**: needs the owner's approval after 3.5.3 is settled |

## Roadmap (spec package `Instructions/package`, not committed)

| Version | Scope | Spec | State |
|---|---|---|---|
| 3.5.2 | Crop with full-picture start, drag or click-click rectangle capture, fill and stroke, Safe/Annotation profiles | specs/01-v3.5.2.md | Released 29 Nov 2026 |
| 3.5.3 | Scroll capture redesign (R01–R10) | specs/02-v3.5.3.md | Candidate built, awaiting approval |
| 3.6.0 | OCR and Grab & Translate, five internal milestones M1–M5 | specs/03-v3.6.0.md | Not started |

Cross-cutting: specs/04-security.md and specs/05-validation.md apply to every version.

## Ground rules (owner)

- Do not publish, push, tag or upload any release without the owner's explicit approval. Local commits are fine.
- Do not start the next version without approval.
- Bring any conflict, technical blocker or necessary architectural deviation to the owner before doing the affected work.
- No destructive git commands, no force push. Never commit `Instructions/`, `release/` or debug changes to `*/packages.lock.json`.
- .NET 10 / WPF x64, portable single exe. No Python, WebView, GPU, admin rights or telemetry in the product. No OpenCV without approval.
- Never report a check as passed unless it was run; anything not run is written down as NOT RUN.
- Test runs proceed without asking for trivial input, with a 90-second no-progress watchdog.

## Approved decisions

| ID | Decision | Version |
|---|---|---|
| D1 | Fill None is disabled (with a tooltip) for a tracked or keyframed video redaction; a still no-fill shape on video becomes an annotation over the same time range | 3.5.2 |
| D2 | A no-fill polygon is the Polyline annotation with `Closed` | 3.5.2 |
| D3 | Fill, stroke and profile controls live only in the region popup; toolbar effects unchanged | 3.5.2 |
| Model | Region stroke metadata (omitted when none); project `SchemaVersion` stays 1 | 3.5.2 |

## 3.5.3 open items (NOT RUN; see docs/TRACEABILITY-3.5.3.md)

- R10: FastStone Capture comparison on the same fixtures (installed; needs someone at the mouse).
- R06: real browsers (Chromium, Firefox), a GitHub page, File Explorer, a PDF viewer. (Directory Opus was run live for candidate 3.)
- R09: high DPI and several monitors.
- R02: a sidebar and a nested pane with the new engine.
- The Keep / Continue Manually / Discard prompt and by-hand mode used by a person.

## How to build and check

- Focused checks: `--release-353-only` (71, about 56 s), `--release-352-only` (417). Real-screen scroll test: `--scroll-live` (8 checks, including the product path from a UI thread; needs an unlocked desktop and nobody using the mouse).
- Full suite: delete `artifacts/3.5.1/bin/TinyRedaction.Checks/debug/theme.preference`, then run `TinyRedaction.Checks.dll G:\TRT\test-output` with `DOTNET_ROOT=G:\TRT\.sdk`. 3.5.3: 2064 passed (candidate 4).
- Live probe of any window: `--scroll-probe-353 x y w h atx aty` (output folder first); `TRT_PROBE_WHEEL=1` for the wheel alone, `TRT_PROBE_STEP=1` for one step with a map of the part that scrolls.
- Candidate: `Package-Standalone.ps1` (→ `standalone/<version>/`), then copy to `release/<version>/` with `git archive` source zip (excluding `history/` and `Instructions/`), `SHA256SUMS-v<version>.txt` and `RELEASE-NOTES-<version>.md`.
- Each new version: change `Directory.Build.props`, the editor title (`MainWindow.xaml`), `MainWindow.AboutText`, and the two version checks in `Checks/Release300Checks.cs`.
- Release (only with approval): docs commit marking the version published → Package-Standalone → lightweight tag on that commit → push → GitHub release with the exe, SHA256SUMS and SOURCE.zip.

## Log

- **29 Nov 2026**: owner's hand test of candidate 2: a Directory Opus folder list came out clipped at the sides and without its column header (FastStone kept them). Causes: the row lit under the pointer, columns that read the same on every row, 16-pixel tile edges, and no header kept above a non-web pane. Fixed (eef5e11): the pointer is moved off the window during an automatic capture, the part that scrolls is found and widened to the pixel, and a still header is kept once. 4 new checks; `--release-353-only` 65, `--scroll-live` 8, full suite 2058. Live on the owner's Opus: Completed, full width, header, 320 rows once. Third candidate built.
- **29 Nov 2026**: owner asked to fix the Opus wheel-only ending first: at the end of the list Opus redraws a patch on a step that moves nothing, and the engine went back a step it never took (AlignmentFailed, 3 of 6 runs, picture complete). Fixed (9143b6a); new check fails on the old engine. Live: 5 of 5 EndInferred. `--release-353-only` 66, `--scroll-live` 8, full suite 2059. Third candidate rebuilt with it.
- **29 Nov 2026**: owner's hand test of candidate 3: web pages kept ending with Keep / Continue Manually / Discard. Cause: an animated picture (GIF, video) changed between screens, so the join scored 0.91 against 0.95 (and every step waited 2 s). Not the scroll speed. Fixed (27c7252): animations are found by where they change, marked live and left out of joins. 5 new checks; `--release-353-only` 71, `--scroll-live` 8, full suite 2064. Live Firefox: Wikipedia "Scrolling" 4 of 4, "GIF" 8 of 9 (one unexplained AlignmentFailed); Opus unchanged. Fourth candidate built.
- **29 Nov 2026**: owner's hand test: the first candidate froze TRT on every scrolling capture (Esc dead, Task Manager needed). Cause: a UI-thread deadlock when attaching UI Automation, missed because the checks ran the engine off the UI thread. Fixed (dfa34ef): no blocking on the caller's thread; the capture runs on a worker. Four new live checks run the product path from a WPF UI thread, including a real Esc; they fail on the old code. `--scroll-live` 8 passed, `--release-353-only` 61, full suite 2054. Second candidate built.

- **29 Nov 2026**: 3.5.3 candidate built from d6f38b2 into `release/3.5.3` (exe, source zip, SHA256SUMS, release notes); the exe reports 3.5.3+d6f38b2 and starts. This status file was created.
- **29 Nov 2026**: 3.5.3 implemented (d6f38b2): new engine in `Desktop/Scrolling`, prompt, by-hand mode; 61 synthetic and 4 live checks; full suite 2054 passed.
- **29 Nov 2026**: owner approved starting 3.5.3.
- **29 Nov 2026**: 3.5.2 released with approval (797d610, tag v3.5.2), after the profile-switch fix (5854194).
- **29 Nov 2026**: 3.5.2 implemented; decisions D1–D3 approved.
