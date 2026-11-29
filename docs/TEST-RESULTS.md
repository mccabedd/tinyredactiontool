# Verification: 3.5.2 (not released), 29 November 2026

Status: **`--release-352-only` 417 passed. Full suite: 1993 passed, none failed** (3.5.1: 1602). Build: 0 errors, 0 warnings (Debug, clean rebuild). 3.5.1's evidence is in test-history/TEST-RESULTS-3.5.1.md. The requirement-by-requirement record, with what is PARTIAL or NOT RUN, is docs/TRACEABILITY-3.5.2.md.

Environment: Windows 11 Pro 10.0.26200 over Remote Desktop, one 1920 × 1080 monitor at 100 %, .NET SDK 10.0.403 (repository `.sdk`), x64.

## What changed
- Crop starts with the whole picture and eight handles; rectangular capture accepts a drag or click-click; the region popup has fill and stroke, None, Swap and the Safe/Annotation profiles; Redact is now Apply. See CHANGELOG 3.5.2.

## How it was checked
- `--release-352-only`: Release352Checks (selection state machine, stroke model, rendering of every shape × fill × dash, no-fill outlines, PNG/JPEG/WebP export) and Release352StyleChecks (the popup driven in an off-screen editor window: profiles, Swap, None, Undo, Delete, the policy), with the crop UI checks. Run six times on 29 November: four passed in full; two failed at a drawing check while the owner was typing on the machine (see below), and passed when rerun.
- Full suite (`TinyRedaction.Checks.dll G:\TRT\test-output`): 1993 passed (after the profile-switch fix; 1987 before it, 2 min 38 s). It now includes the 3.5.2 checks; all earlier checks still pass.
- The 3.5.1 baseline (ee60267) was rebuilt in a separate worktree: on a locked Remote Desktop session it fails the "Dark theme drop-down menus" check exactly as 3.5.2 did (menu popups do not open on a locked session), so that failure was the environment, not 3.5.2. Both pass that check on an unlocked session.
- Help pictures regenerated with `--help-shots docs/help/images`: about.png (3.5.2), editor-selected.png and redaction-window.png (the new popup). The popup picture is now cut from a picture of the whole window, because the popup alone came out shifted and cut off.

## Check-runner changes
- A run that stops making progress now ends itself: no check finished for 90 seconds prints `TIMEOUT` with the last check and exits with code 3 (`--timeout <seconds>`, 0 = never). The help pictures count as progress.
- Fixed in the 3.5.2 checks: the full suite hung in the 3.5.2 export check (it waited on the UI thread for work that needed the UI thread); the wait now runs without the UI synchronisation context.
- The checks start with their own settings file in the output folder.

## Known limits of the automated runs
- The editor checks call the drawing code directly, but the drawing code reads the real keyboard (Space pans, Shift snaps). Typing on the machine during a run can fail a drawing check; this is not a product fault. Runs need an unlocked desktop.
- The full suite writes `theme.preference` beside the checks program; a run that is stopped part-way can leave it at Dark. Delete it before the next run.

## Not checked
- See the NOT RUN items in docs/TRACEABILITY-3.5.2.md: the system colour dialog, clipboard copy of strokes, mixed DPI and several monitors, real-desktop capture with a person at the mouse, dark/light visual review.

## Package
- None. 3.5.2 is not packaged, tagged or published; that needs the owner's approval.
