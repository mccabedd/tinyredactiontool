# 3.5.2 traceability: specification → change → evidence

Specification: `Instructions/package/specs/01-v3.5.2.md` (sections 01–03) and the 3.5.2 rows of the test register (C01–C05, S01–S06).
Baseline: 3.5.1, commit ee60267. Work: commits ac41da4, 913a065, aa7f7c6, 71f6791, abefbf4 and the documentation/version commit after them.
Environment for the results below: Windows 11 Pro 10.0.26200, .NET SDK 10.0.403 (repository `.sdk`), x64, Debug build, one monitor.

Status words follow `specs/05-validation.md`: **PASS** (automated check run and passed), **PARTIAL** (some of the required scope ran and passed; the rest is listed as NOT RUN), **NOT RUN**. A scenario that is NOT RUN, wholly or in part, is not a pass.

## Approved decisions (owner, 29 November 2026)

| ID | Decision | Where |
|---|---|---|
| D1 | Fill None is disabled (with a tooltip) for a tracked or keyframed video redaction; a still no-fill shape on a video becomes an annotation over the same time range | `Core/NoFillShape.cs` (`CanConvert`, `TrackedReason`, `ToAnnotation`), `Desktop/MainWindow.RedactionStyle.cs` (`UpdateStyleControls`, `ApplyFillNone`) |
| D2 | A no-fill polygon is the existing Polyline annotation with `Closed` (omitted when false) | `Core/Annotation.cs` (`Closed`, validation), `Core/NoFillShape.cs`, renderers |
| D3 | Fill, stroke and profile controls live only in the region popup; toolbar Solid/Blur/Pixelate unchanged; no Redact/Annotate check boxes | `Desktop/MainWindow.xaml` (`PopupStyle`), `Desktop/MainWindow.xaml.cs` (`SelectEffectTool`) |
| Model | Region stroke metadata (`StrokeColor`, `StrokeWidth`, `StrokeDash`, omitted when none); `SchemaVersion` stays 1 | `Core/Project.cs`, `Core/RegionStroke.cs` |

## Requirements

| Spec | Requirement | Implementation | Evidence |
|---|---|---|---|
| 01 Crop | Crop starts with full media bounds and eight handles; no change before apply; reverse drags, clipping, minimum size, undo, cancel | `Desktop/PreviewSurface` crop state, `MainWindow` crop commands (ac41da4) | C01, C02 |
| 01 Crop | Existing video crop and export semantics unchanged | No change to the video crop/export path | Existing crop checks in `--release-352-only` (Confirm, Remove, Undo/Redo, video switch) |
| 02 Selection | One drag / click-click state machine; drag threshold; single commit; double click ignored; Esc/focus loss cancel; normalised in any direction; minimum size; lost capture | `Core/RectangleSelection.cs`, capture overlay Rectangle mode (ac41da4) | C03, C04 |
| 02 Selection | Negative virtual origin and mixed DPI | Mapping through existing overlay geometry | C05 (partial) |
| 02 Selection | Immediate capture and clipboard/save flow unchanged; OCR/translate confirmation separate | Overlay hands the committed rectangle to the existing flow; no OCR/translate (3.6.0) | Existing capture checks in the full suite (1993 passed; see "Runs recorded") |
| 03 Shapes | Existing icons and popup; action renamed Apply | `MainWindow.RegionPopup.cs`, `MainWindow.xaml` | S01/S02 check "the popup's button says Apply"; `LayoutSettingsChecks` |
| 03 Shapes | Paired fill/stroke swatches, active on top, click activates, double-click opens the system colour picker; swap; separate profile switcher | `MainWindow.RedactionStyle.cs` (`UpdateStyleControls`, `ActivateSwatch`, `ChooseSwatchColour`, `Swap`, `SwitchProfile`) | S03; the colour dialog itself is NOT RUN (modal system dialog) |
| 03 Shapes | Transparent = None, never an alpha redaction; fill Solid/Blur/Pixelate/None; stroke None or opaque colour, width, all dash styles | `RegionStroke`, `NoFillShape`, validation in `ProjectStore.Validate` | S01 |
| 03 Shapes | Swap must not turn Blur/Pixelate into Solid; tooltip explains | `UpdateStyleControls`, `Swap` | S03 ("Swap is disabled with a reason for a Blur fill…", Pixelate) |
| 03 Shapes | Two profiles (Safe black/no stroke; Annotation no fill/red stroke), saved independently; Safe at every launch; switching never changes applied shapes (the shape just drawn, not yet applied, follows the switch: owner's report, 29 November 2026) | `Desktop/RedactionProfile.cs`, `AppSettings` (`SafeProfile`, `AnnotationProfile`), `LoadProfiles`/`PushProfile`/`StoreProfile`/`RestylePendingShape`, `PreviewSurface.ShapeDrawn` | S02 |
| 03 Shapes | Region/annotation distinction kept; no-fill is an annotation, never a redaction | `NoFillShape.ToAnnotation`, `OutlineDrawn`, `ApplyFillNone` | S01 ("…not a redaction", "saved as annotations (never redactions)") |
| 03 Shapes | Fill + stroke atomic for editing, deletion, undo, serialisation, ordering | Stroke is part of the `Region` | S03 (Delete/Undo), S04 (ordering) |
| 03 Shapes | Schema migration and older-project defaults documented | No migration: absent stroke = none; `SchemaVersion` 1; `Closed` omitted when false | S04; CHANGELOG 3.5.2 |
| 03 Shapes | Preview, still export and video renderer identical geometry, stroke, order, timing; stroke never punches the fill | Shared renderer; stroke drawn outside the fill in the redaction's own pass (913a065) | S01 ("never changes a pixel of the fill"), S05 |
| 03 Shapes | DisableVisualObscuration respected, not bypassed with annotations | `PushProfile`, `FillOutline`, `SelectEffectTool` | S06 |
| 03 Shapes | Legacy annotation tools kept; video redaction buffer unchanged | No change to them | S04; existing annotation and video checks |
| 03 Shapes | Dark/light themes and DPI | Swatches use theme resources | NOT RUN (manual, real desktop) |

## Test register

| ID | Status | Evidence (check names in `Checks/Release352Checks.cs`, `Checks/Release352StyleChecks.cs`) | Not covered |
|---|---|---|---|
| C01 | PARTIAL | Crop starts with the whole picture; eight handles | Activation at zoom/pan on mixed-DPI monitors: NOT RUN |
| C02 | PASS | Reverse drag; handle past the opposite edge; click keeps rectangle; picture unchanged until Confirm; existing Confirm/Cancel/Undo/Redo/Remove crop checks | |
| C03 | PASS | Drag and click-click in four directions select the same rectangle once; repeated mouse-up and later clicks change nothing | Real desktop capture with a person at the mouse: NOT RUN |
| C04 | PASS | Double click; sub-threshold movement; zero-height; Esc/focus loss at every stage; lost capture | Overlay leak in captured pixels on a real desktop: NOT RUN |
| C05 | PARTIAL | Negative-origin monitor maps to the right screen pixels | 100/125/150/200 % scaling and real multiple monitors: NOT RUN |
| S01 | PARTIAL | Rectangle, oval, polygon × Solid/Blur/Pixelate/None; every dash style saved and loaded; stroke width and position; outline conversion (D1, D2); validation | Visual review of every combination in dark/light themes: NOT RUN |
| S02 | PASS | Safe at first launch and after restart (even with Blur saved); Annotation remembered; both saved; damaged settings fall back; switching changes no applied shape (also when selected again); the unapplied shape becomes a red outline and back, each switch one Undo step | |
| S03 | PARTIAL | Apply; Swap both ways and its Undo; Swap disabled for Blur/Pixelate; outline filled with Blur and its two Undo steps; Delete/Undo of fill + stroke | The system colour dialog (double-click): NOT RUN |
| S04 | PASS | Older project loads with no stroke; strokeless project saved exactly as before; ordering with earlier/later annotations and redactions | Loading real 3.5.1 project files from users: none available |
| S05 | PARTIAL | PNG, JPEG and WebP export validated with fills and strokes; video overlay export and preview renderer identical | Clipboard copy: NOT RUN (shares the export renderer, but not checked) |
| S06 | PASS | Saved Pixelate profile gives Solid; Blur and Pixelate cannot fill an outline; popup Blur/Pixelate disabled; Swap and Fill None never produce Blur or Pixelate | |

## Runs recorded

| Run | Commit | Result |
|---|---|---|
| `--release-352-only` (3.5.2 checks with the crop UI checks) | abefbf4 | 411 passed, 0 failed |
| `--layers-only` | 71f6791 | 53 passed |
| `--release-320-only` | 71f6791 | 42 passed |
| `--release-352-only` after the check-runner fixes | the commit after af18c37 | 411 passed, 0 failed (two earlier runs failed while the owner typed on the machine; see TEST-RESULTS) |
| Full suite (`G:\TRT\test-output`) | the commit after af18c37 (product code as af18c37) | 1987 passed, 0 failed, 2 min 38 s; the 3.5.1 baseline is 1602 at ee60267, and every earlier check still passes |
| `--release-352-only` after the profile-switch fix (owner's report: the unapplied shape now follows the switch) | the fix commit | 417 passed, 0 failed (6 new S02/S03 checks) |
| Full suite after the profile-switch fix | the fix commit | 1993 passed, 0 failed |
| 3.5.1 baseline rebuilt from ee60267 (separate worktree) | ee60267 | Same "Dark theme drop-down menus" failure as 3.5.2 on a locked Remote Desktop session: the environment, not a 3.5.2 regression |

## Documentation, policy and notices

- Help (`docs/help/TRT-Help.html`): first-redaction steps (Apply), the redaction window (fill, stroke, None, Swap, profiles, outline warning), Crop, Rectangular region. Help pictures regenerated with `--help-shots docs/help/images`: `redaction-window.png`, `editor-selected.png` and `about.png` now show 3.5.2.
- Tooltips: `docs/TOOLTIPS.md` (3.5.2 section; row 92 is now Apply).
- Release notes: `CHANGELOG.md` 3.5.2.
- Policy: no new or changed policy keys. `DisableVisualObscuration` keeps its meaning and covers the new controls (S06); the policy examples in `history/v2.5.1/policies` remain valid.
- Notices: no new third-party components; `THIRD-PARTY.md` unchanged.
- Version: 3.5.2 in `Directory.Build.props`, window title and About; README names the 3.5.2 download.

## Release

The owner tried the packaged candidate and approved publication on 29 November 2026 (after the profile-switch fix). Tag `v3.5.2`; the GitHub release has the .exe, `SHA256SUMS-v3.5.2.txt` and the source zip.
