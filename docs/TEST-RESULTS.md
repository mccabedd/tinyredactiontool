# Verification: 3.5.3, 29 November 2026

Status: **`--release-353-only` 71 passed. `--scroll-live` 8 passed. Full suite: 2064 passed, none failed** (3.5.2: 1993). Build: 0 errors, 0 warnings (Debug). 3.5.2's evidence is in test-history/TEST-RESULTS-3.5.2.md. The requirement-by-requirement record, with what was not run, is docs/TRACEABILITY-3.5.3.md.

Environment: Windows 11 Pro 10.0.26200 over Remote Desktop (unlocked), one 1920 × 1080 monitor at 100 %, .NET SDK 10.0.403 (repository `.sdk`), x64.

## Third fix (owner's hand test of candidate 3: web pages ended "Keep, Continue Manually, Discard")
- **Web pages with an animated picture (a GIF, a video) could not be joined.** Reproduced on Firefox, Wikipedia "Scrolling" (it has an animated GIF), 1200 × 1000: 3 of 3 runs ended at the first step, best distance found (204 px, unique: runner-up 0.12) but scored 0.91 against the 0.95 needed, because the GIF had changed between the two screens. The scroll speed was not the cause: every step also waited the full 2 s, because the GIF kept the screen from ever looking still.
- Fix (27c7252): the settler tells an animation from scrolling by where it changes (the same small part of the screen, look after look, at most a third of it), marks those 8-pixel blocks as live on the screen, and judges rest on the rest of the screen; the joiner leaves live blocks out. Nothing was slowed down; steps on such pages now take about 0.2 s instead of 2 s.
- New checks (`--release-353-only`, now 71): an animated picture does not hold a step up and is marked live, and only where it is; an animation alone after a scroll that moved nothing is reported as no motion; two screens with the animation join at the right distance once it is left out (without the fix: Failed, 0.438); full captures of an animated page with UI Automation (Completed) and the wheel (EndInferred), compared row by row. The full-capture checks were NOT RUN against the old engine.
- **Live, Firefox** (mouse wheel, end inferred, product path via `--scroll-probe-353`): Wikipedia "Scrolling": 4 of 4 runs after the fix, 784 × 5490, 12 joins, scores 0.996 or more, about 9 s; checked by eye at top, middle and end: the GIF once, the text continuous. Wikipedia "GIF" (several animated GIFs, 30,904 px tall): 8 of 9 runs EndInferred, 755 × 30904, 74 joins, about 38 s, checked by eye at three places. The 9th, the first run right after the page was opened, ended AlignmentFailed at join 42 (picture kept up to there); it was not repeated in 8 later runs and its trace was not kept, so its cause is not known (most likely parts of the page still loading).
- Directory Opus again (no regression): UI Automation Completed; wheel alone 3 of 3 EndInferred, 455 × 6038 (the folder had changed since candidate 3).

## Second fix (owner's hand test of candidate 2: a file list clipped at the side)
- **Candidate 2 cut a Directory Opus folder list down to the middle**: the chevron and icon columns on the left, the end of the last column on the right and the column header were missing; FastStone Capture kept them. Causes: (1) the row under the pointer is lit in the first picture and not after the scroll, which spoiled the first join and the search for the part that scrolls; (2) columns that read the same on every row ("empty", "File Folder", the icons) look unmoved after a scroll of whole rows, and they stopped the part from widening; (3) the part was found in 16-pixel tiles, so the tile with the last column and the scroll bar was dropped; (4) a header that stays put above a list (not a web page) was not kept.
- Fix (eef5e11): an automatic capture moves the pointer off the window before the first picture and puts it back afterwards; the part that scrolls is seeded from columns that moved down much of the picture; same-on-every-row columns no longer stop it widening; its sides go out to the pixel, up to the scroll bar or a divider line, leaving out a lit band; a still header right above it (up to 48 rows) is kept once.
- New checks (`--release-353-only`, now 65): a synthetic dark file list (header, chevrons, icons, unique names, three same-on-every-row columns, scroll bar, a lit row under the pointer): the part takes in the chevrons and every column but not the scroll bar; the header is kept; a whole wheel capture comes out full width, header once, all 200 rows once (0 rows differ); the pointer is moved off before the first picture and put back. A first version of the side rule crossed a divider into a neighbouring pane; the full suite's earlier two-pane check caught it, and the rule now stops at a divider line.
- **Live, the owner's Directory Opus** (folder "Shows", 320 folders, list 455 × 813, scroll bar about 13 px), with the product path from the probe (`--scroll-probe-353`): UI Automation **Completed**, 16 joins, 440 × 6117 in 5.9 s; header, chevrons and icons kept, rows 000–319 once each, every column up to the scroll bar (candidate 2, in the owner's report: the middle columns only, no header). The mouse wheel alone: 440 × 6117 with all rows; it ended **EndInferred** in 3 of 6 runs and **AlignmentFailed** in 3. Cause: at the end of the list a wheel step that moves nothing makes Opus redraw a small patch; the engine saw a change, looked again and saw the last screen, but still went back a step the list had never taken, and that "back" did not line up. Fixed (9143b6a): a change that goes away counts as a step that moved nothing. After the fix: 5 of 5 wheel runs **EndInferred**, 440 × 6117, all rows (2 of them went through the redraw); UI Automation Completed. New check: a file list that redraws a patch when the wheel can go no further ends EndInferred, whole; on the old engine it fails with the same message as the live run.

## Candidate fix (after the owner's hand test)
- **The first candidate (d6f38b2) froze TRT in every real use**: after "Scrolling… press Esc to stop" nothing scrolled, Esc did nothing, and only Task Manager ended TRT (owner's report, browsers, Explorer and a PDF viewer). Cause: attaching UI Automation waited, on TRT's UI thread, for work that needed that same thread to finish (a deadlock). The checks had driven the engine from a plain thread, where this cannot happen, so they passed.
- Fix: the attach no longer needs the calling thread, and the whole capture now runs on a worker thread; only notices and the prompt use the UI thread.
- New live checks run the product's own code from a WPF UI thread, as TRT does: the attach returns; a capture scrolls and ends verified with all 400 lines; the UI thread answers within 1 ms throughout; a real Esc key stops the capture (Cancelled, about 0.4 s after the key went down). With the first candidate's code put back, the attach check fails with "the UI thread froze", so the check catches this bug.

## What changed
- Scrolling capture is rebuilt (`Desktop/Scrolling/`): checked joins, several ways of scrolling, settling by watching the screen, a stitcher that keeps strips instead of whole screens, a status for every ending, the Keep / Continue Manually / Discard prompt and Capture Scrolling Window by Hand. See CHANGELOG 3.5.3.

## How it was checked
- `--release-353-only` (Release353Checks, 55 s): a synthetic page (header, footer, scroll bar, numbered rows with a distinct pattern per row) on a virtual clock, scrolled by fake drivers that behave like UI Automation (position and end), the wheel (neither), a failing driver, a driver that jumps too far and a hand. Every result is compared row by row with the page it came from, so any repeated, skipped or shifted row fails the check. Covers the aligner (1–280 px shifts, sticky margins, no motion, spinners, blank pages, look-alike rows), the settler (no motion, instant, gliding, late pictures, spinner), the stitcher, a 30,000-pixel page over 200 joins, every ending, look-alike tables, blank stretches, late pictures, a floating button, a spinner, gliding scrolls, Esc, a window closing, endless feeds against the memory and step limits, scrolling by hand, auto-to-hand resume, the prompt, memory, handles and files.
- `--scroll-live` (Release353Live, about 70 s): a real WPF window (520 × 620 at (120, 90)) with a fixed header and footer and a ScrollViewer of 400 lines, each carrying a 12-bit barcode. The real engine captures it from the real screen; the picture's barcodes are read back to check every line once, in order and evenly spaced, and the header and footer once.

| Run | Status | Joins | Picture | Time | Lines |
|---|---|---|---|---|---|
| 3.5.3, UI Automation | Completed (verified end) | 41 | 496 × 10446 | 11.8 s | 400 of 400, none repeated, even spacing |
| 3.5.3, mouse wheel only | EndInferred (said so) | 42 | 496 × 10446 | 19.1 s | 400 of 400, none repeated, even spacing |
| 3.2 capture, same window | (returns a picture) | – | 520 × 620 | 3.5 s | 21 of 400 (the first screen only) |

  | 3.5.3 from a WPF UI thread (product path) | Completed | 41 | 496 × 10446 | 11.8 s | 400 of 400; UI thread answered within 1 ms |
  | Same, real Esc after 2.5 s | Cancelled | 9 | – | stopped 0.4 s after Esc | – |

  Peak working memory in the live runs: about 20 MiB.
- On the synthetic look-alike rows (true scroll 130 px), the 3.2 joiner answered 10 px; 3.5.3 reports Ambiguous without a position and the right 130 px with one.
- Full suite (`TinyRedaction.Checks.dll G:\TRT\test-output`): 2064 passed (candidate 2: 2054 in 3 min 33 s), including the 3.5.3 checks; every earlier check still passes. Two earlier checks pin the version number and were moved from 3.5.2 to 3.5.3 (Release300Checks).

## Known limits of the automated runs
- The live check moves the real pointer and sends real wheel input; it needs an unlocked desktop and nobody using the mouse.
- The full suite writes `theme.preference` beside the checks program; delete it before a run.

## Not checked
- FastStone Capture comparison (R10): installed, but there is no automated way to drive it through its interface on the same fixture without someone at the mouse. Not run.
- Real browsers (Chromium, Firefox), the GitHub page, File Explorer and a PDF viewer (R06): not run by the checks. Support in them is not claimed. Directory Opus was run live (above).
- High DPI, several monitors and negative coordinates (R09): not run (one monitor at 100 %).
- The fixed program used by a person on real windows: the product path is checked from a UI thread against the test window, but the browsers, Explorer and PDF viewer where the freeze was reported have not been re-tried with the fix.
- A person using the prompt and scrolling by hand on a real window: the prompt and by-hand mode were checked synthetically and the prompt window was built and inspected by the checks, not used by a person.

## Release
- The owner hand-tested the packaged candidates (four; the first three were fixed after their findings) and approved publication on 29 November 2026. Tag `v3.5.3`; the GitHub release has the .exe, `SHA256SUMS-v3.5.3.txt` and the source zip.
