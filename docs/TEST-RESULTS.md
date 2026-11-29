# Verification: 3.5.3, 29 November 2026

Status: **`--release-353-only` 61 passed. `--scroll-live` 8 passed. Full suite: 2054 passed, none failed** (3.5.2: 1993). Build: 0 errors, 0 warnings (Debug). 3.5.2's evidence is in test-history/TEST-RESULTS-3.5.2.md. The requirement-by-requirement record, with what was not run, is docs/TRACEABILITY-3.5.3.md.

Environment: Windows 11 Pro 10.0.26200 over Remote Desktop (unlocked), one 1920 × 1080 monitor at 100 %, .NET SDK 10.0.403 (repository `.sdk`), x64.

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
- Full suite (`TinyRedaction.Checks.dll G:\TRT\test-output`): 2054 passed in 3 min 33 s, including the 3.5.3 checks; every earlier check still passes. Two earlier checks pin the version number and were moved from 3.5.2 to 3.5.3 (Release300Checks).

## Known limits of the automated runs
- The live check moves the real pointer and sends real wheel input; it needs an unlocked desktop and nobody using the mouse.
- The full suite writes `theme.preference` beside the checks program; delete it before a run.

## Not checked
- FastStone Capture comparison (R10): installed, but there is no automated way to drive it through its interface on the same fixture without someone at the mouse. Not run.
- Real browsers (Chromium, Firefox), the GitHub page, File Explorer and a PDF viewer (R06): not run. Support in them is not claimed.
- High DPI, several monitors and negative coordinates (R09): not run (one monitor at 100 %).
- The fixed program used by a person on real windows: the product path is checked from a UI thread against the test window, but the browsers, Explorer and PDF viewer where the freeze was reported have not been re-tried with the fix.
- A person using the prompt and scrolling by hand on a real window: the prompt and by-hand mode were checked synthetically and the prompt window was built and inspected by the checks, not used by a person.

## Package
- None. 3.5.3 is not packaged, tagged or published; that needs the owner's approval.
