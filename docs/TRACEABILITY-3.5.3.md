# 3.5.3 traceability: specification → change → evidence

Specification: `Instructions/package/specs/02-v3.5.3.md` and the 3.5.3 rows of the test register (R01–R10, `specs/05-validation.md`).
Baseline: 3.5.2, commit 797d610. Work: the 3.5.3 commit after it.
Environment for the results below: Windows 11 Pro 10.0.26200 over Remote Desktop, .NET SDK 10.0.403 (repository `.sdk`), x64, Debug build, one 1920 × 1080 monitor at 100 %.

Status words follow `specs/05-validation.md`: **PASS** (automated check run and passed), **PARTIAL** (some of the required scope ran and passed; the rest is listed as NOT RUN), **NOT RUN**. A scenario that is NOT RUN, wholly or in part, is not a pass.

Check names below are the `3.5.3 …` lines printed by `--release-353-only` (synthetic, 61 checks) and `--scroll-live` (real window on the real screen, 8 checks).

## Design (spec: separate components)

| Spec part | Implementation |
|---|---|
| Target discovery and liveness | `ScrollDrivers.cs`: `WindowTarget3` (the window under the clicked point; closed, minimised, moved or resized ends the capture as TargetLost). Pane: the 3.2 `PartToKeep` / `PageAbove` detection on the first scroll (`ScrollSession`) |
| Scroll controller, strategy hierarchy | `ScrollDrivers.For`: `UiaDriver` (ScrollPattern, percentage and end), `ScrollBarDriver` (Win32 scroll bar messages), `WheelDriver` (single 120-unit notches at the clicked point; pointer put back), `KeyboardDriver` (only when the target is the foreground window and no caret is showing). A driver that does not move the pane falls through to the next. Manual mode is its own entry (by hand) |
| Frame acquisition and settling | `ScrollParts.cs`: `ScreenFrameSource`, `FrameSettler` (polls 30 → 150 ms; at rest = no change but for 0.5 % of pixels for 120 ms; no motion after 0.9 s; 2 s cap). Separate results: Settled, NoMotion, Unsettled |
| Alignment | `ScrollAligner.cs`: 16 bands of cell hashes for candidate shifts, tolerant verification, a unique best match (score ≥ 0.95, 0.10 ahead of the runner-up, ≥ 48 informative cells); sticky header and footer measured over frames; cells that do not move (floating parts) skipped; look-alike or blank overlap is joined only when the driver's reported position agrees, otherwise Ambiguous / InsufficientDetail. Scores and reasons kept as evidence; no screenshots stored |
| Incremental stitch and budget | `ScrollStitcher.cs`: only verified new rows are kept, as strips; the picture is assembled once at the end. Budget: a quarter of free memory (64 MiB to 1 GiB) at width × height × 4 bytes, and 60,000 pixels each way; the footer still to come is counted. Reaching it is SizeLimitReached, never a silent cut |
| Orchestration and result | `ScrollSession.cs` (auto, by hand, resume), `ScrollResult.cs` (status, reason, size, captured extent, last verified position, confidence, evidence, strategy, partial picture, `ContinueBlocked`), `ScrollIncompleteWindow.cs` (Keep / Continue Manually / Discard), `CaptureController.TakeScrollingPictureAsync` |
| OpenCV / ShareX / FastStone code | None used. No third-party code was added; ShareX was not consulted for code. FastStone was not decompiled or copied |
| Temporary files | None: strips are held in memory (check "a scrolling capture writes no files") |
| 3.2 code | `ScrollingCapture.RunAsync` stays only for the live comparison; the product uses the new engine |

## Requirements

| Spec | Requirement | Implementation | Evidence | Status |
|---|---|---|---|---|
| R01 | Numbered page over 20,000 px, more than 120 small movements; no skipped or repeated rows, or an explicit limit | Stitcher without the 3.2 limits; aligner | "R01: a 30,000-pixel page ends verified", "all 30,000 rows, none repeated or skipped", "past the old 120-step and 20,000-pixel limits" (200 joins, 30,070 px); live: 400 of 400 lines, 41 joins, 10,446 px | PASS |
| R02 | Sticky header/footer, sidebar, nested pane: correct pane, chrome once | `StickyMargins`; 3.2 pane detection | "the sticky header and footer are measured"; every synthetic result compared with header + document + footer (each once); live: header ×1 and footer ×1 in both runs; candidate 3: synthetic file list (lit row, same-on-every-row columns, header) full width and header once; live Directory Opus 320 folders, header and every column up to the scroll bar | PARTIAL: a sidebar and a nested pane were not exercised with the new engine (pane detection is 3.2's, whose own checks still pass in the full suite) |
| R03 | Long blank sections, repeated tables: no false bottom, no made-up overlap | Aligner Ambiguous / InsufficientDetail; position corroboration | "identical table rows are reported as ambiguous, not guessed"; "the reported scroll position chooses between look-alike rows"; "a position that fits none of the matches is not forced"; "a blank page scrolled is not mistaken for a join"; "R03: 2,000 pixels of identical table rows join exactly using the position"; "without a position, look-alike rows stop the capture and what was joined is exact"; "a blank stretch taller than the screen is crossed using the position" | PASS (synthetic) |
| R04 | Late loads, smooth scrolling, animation: stable or a clear recoverable failure | `FrameSettler`; aligner skips unmoving cells | Settler checks (instant, gliding, late picture, spinner); "R04: late pictures / a floating button / a spinner / gliding scrolls: complete and exact", each with UI Automation and with the wheel | PASS (synthetic) |
| R05 | Final partial step, no scroll support, failed alignment: right last strip, distinct statuses | Stitcher (last strip once); `ScrollStatus` | "the stitcher holds exactly the rows the scrolls showed"; "R05: with the wheel the end is inferred, and said so"; "a window that does not scroll is ScrollFailed, with the one screen"; "content moving the wrong way is caught"; "a scroll that jumps past the screen is not joined"; "every ending has its own description"; "a way of scrolling that fails falls through to the next"; live: the last screen joined once in both runs | PASS |
| R06 | GitHub page, Explorer, PDF viewer, Chromium, Firefox: document real support, no silent truncation | Driver hierarchy | Live: a real WPF window, UI Automation (Completed) and the wheel alone (EndInferred), both exact ("R06 live" checks); candidate 3: live Directory Opus (`--scroll-probe-353`), UI Automation Completed 440 × 6117, all 320 rows once; wheel alone 5 of 5 EndInferred after the end-redraw fix (check "redraws a patch") | PARTIAL: the named applications were NOT RUN; support in them is not claimed |
| R07 | Manual mode, auto-to-manual resume: verified seam, no repeat or skip | `ScrollSession` by hand; resume from the last verified join | "R07: scrolling by hand joins exactly to where the user stopped"; "going up or too far is pointed out"; "a stopped capture carries on by hand to the end, exact"; "scrolling by hand ends by itself when nothing happens" | PASS (synthetic; not with a person) |
| R08a | (Found in the owner's hand test of the first candidate) the capture must not freeze TRT; Esc must work in the real program | Attach no longer blocks on its caller's thread (`ScrollDrivers.OffThreadBlocking`); the capture runs on a worker (`CaptureController.NewScrollSession` / `RunScrollingAsync`) | Live, from a WPF UI thread: "UI Automation attaches from TRT's UI thread without freezing it" (fails with the first candidate's code), "started from TRT's UI thread, the capture scrolls and ends verified", "TRT's UI thread keeps answering during the capture" (1 ms), "a real Esc stops a capture started from TRT's UI thread" (0.4 s) | PASS (test window); the owner's browsers, Explorer and PDF viewer not re-tried |
| R08 | Esc, target lost or moved, limits, endless feed: bounded stop; Keep / Continue / Discard where possible | Stop checks between steps; `WindowTarget3`; budget and step/time limits; prompt | "R08: Esc stops with an exact partial picture"; "a window that closes ends the capture and blocks Continue"; "an endless feed stops at the memory limit…footer included"; "the step limit stops an endless feed"; "Esc before the first scroll sends no input at all"; "the way of scrolling is always let go"; "R08: Continue Manually is greyed out with the reason when the window is gone; Keep is the default and Esc"; "after Esc the prompt offers Keep, Continue Manually and Discard"; "the prompt states the status and reason" | PASS (synthetic) |
| R09 | High DPI, several monitors, long capture: right geometry, bounded memory, cleanup | `DpiScope` around window and pointer calls; strips held once | "R09: the joined rows are held once"; "R09/P09: five captures in a row leave no handles or memory behind"; "a scrolling capture writes no files"; live peak about 20 MiB for a 496 × 10,446 picture | PARTIAL: high DPI and several monitors NOT RUN (one monitor at 100 %) |
| R10 | FastStone on the same fixtures: comparison table, observed behaviour only | – | FastStone Capture is installed at `C:\Program Files (x86)\FastStone Capture`, but driving it on the fixture needs someone at the mouse. In its place, the 3.2 capture was run on the same live window: one screen, 21 of 400 lines (3.5.3: 400 of 400) | NOT RUN |

## Other spec points

| Point | Where | Evidence |
|---|---|---|
| Start at the current position (no jump to the top) | `ScrollSession` starts from the first frame as shown | Synthetic resume and by-hand checks start mid-page |
| No keyboard input to another application | `KeyboardDriver.TryAttach` (foreground = target, no caret) | Code review only; not exercised live |
| No scrolling after cancel; pointer restored; resources released | Driver disposed in `finally`; stop checked before each step | "Esc before the first scroll sends no input at all"; "the way of scrolling is always let go" |
| Repeated no-motion alone is not proof of the end | Without a driver end signal the result is EndInferred, never Completed | "R05: with the wheel the end is inferred, and said so"; live wheel run |
| Never mark incomplete as complete | `VerifiedComplete` only for Completed | Every ending check asserts its status |

## Version
- 3.5.3 in `Directory.Build.props`, the editor title and About. README names `TinyRedactionTool-3.5.3.exe`; nothing is published.
