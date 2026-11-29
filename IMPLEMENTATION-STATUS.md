# Implementation status

The development progress record for TinyRedactionTool. Update it at every milestone, candidate build, approval and release, newest first under **Log**. It records where the work stands; what each version does is in CHANGELOG.md, and the evidence is in docs/TEST-RESULTS.md and docs/TRACEABILITY-*.md.

Last updated: 29 November 2026.

## Where things stand

| Item | State |
|---|---|
| Latest published release | **3.5.3: scrolling capture rebuilt** (tag `v3.5.3`, the release commit, GitHub release "Latest"). Owner approved publication on 29 November 2026 after the fourth candidate. Candidates 1 to 3 had a freeze (dfa34ef), file-list clipping (eef5e11, 9143b6a) and animated web pages (27c7252) fixed |
| Version in development | **3.6.0: OCR and Grab & Translate.** Approved to start 29 November 2026. M1 (engine and packaging), M2 (OCR UX and output), M3 (translation providers and components), M4 (Grab & Translate) and M5 (acceptance) done, all local commits; full suite 2280 passed; version number now 3.6.0 |
| Release candidate | **3.6.0 candidate 2**, built 29 November 2026 in `release/3.6.0` (fixes the language on Automatic found in candidate 1) |
| Waiting on | Owner hand test of 3.6.0 candidate 2 and approval to publish (and review of the overnight M3–M5 decisions, see Log) |
| Next | Fix what the hand test finds, or, on approval, the 3.6.0 release commit, tag and GitHub release |

## Roadmap (spec package `Instructions/package`, not committed)

| Version | Scope | Spec | State |
|---|---|---|---|
| 3.5.2 | Crop with full-picture start, drag or click-click rectangle capture, fill and stroke, Safe/Annotation profiles | specs/01-v3.5.2.md | Released 29 Nov 2026 |
| 3.5.3 | Scroll capture redesign (R01–R10) | specs/02-v3.5.3.md | Candidate built, awaiting approval |
| 3.6.0 | OCR and Grab & Translate, five internal milestones M1–M5 | specs/03-v3.6.0.md | M1–M5 done 29 Nov 2026 (local); candidate 1 built, awaiting owner hand test |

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
| D4 | The released .exe is distributed under GPL-3.0-or-later (it bundles Apache-2.0 Tesseract and tessdata); TRT's source stays GPL-2.0-or-later | 3.6.0 |
| D5 | Download the pinned NuGet `Tesseract` 5.2.0 and the 17 tessdata_fast packs (commit 87416418) | 3.6.0 |
| D6 | The Visual C++ runtime the engine needs travels app-local inside the .exe | 3.6.0 |

## 3.5.3 open items (NOT RUN; see docs/TRACEABILITY-3.5.3.md)

- R10: FastStone Capture comparison on the same fixtures (installed; needs someone at the mouse).
- R06: real browsers (Chromium, Firefox), a GitHub page, File Explorer, a PDF viewer. (Directory Opus was run live for candidate 3.)
- R09: high DPI and several monitors.
- R02: a sidebar and a nested pane with the new engine.
- The Keep / Continue Manually / Discard prompt and by-hand mode used by a person.

## How to build and check

- Focused checks: `--release-353-only` (71, about 56 s), `--release-352-only` (417). Real-screen scroll test: `--scroll-live` (8 checks, including the product path from a UI thread; needs an unlocked desktop and nobody using the mouse).
- Full suite: delete `artifacts/3.5.1/bin/TinyRedaction.Checks/debug/theme.preference`, then run `TinyRedaction.Checks.dll G:\TRT\test-output` with `DOTNET_ROOT=G:\TRT\.sdk`. 3.5.3: 2064 passed (candidate 4); 3.6.0 M5: 2280.
- Live probe of any window: `--scroll-probe-353 x y w h atx aty` (output folder first); `TRT_PROBE_WHEEL=1` for the wheel alone, `TRT_PROBE_STEP=1` for one step with a map of the part that scrolls.
- Candidate: `Package-Standalone.ps1` (→ `standalone/<version>/`), then copy to `release/<version>/` with `git archive` source zip (excluding `history/` and `Instructions/`), `SHA256SUMS-v<version>.txt` and `RELEASE-NOTES-<version>.md`.
- Each new version: change `Directory.Build.props`, the editor title (`MainWindow.xaml`), `MainWindow.AboutText`, and the two version checks in `Checks/Release300Checks.cs`.
- Release (only with approval): docs commit marking the version published → Package-Standalone → lightweight tag on that commit → push → GitHub release with the exe, SHA256SUMS and SOURCE.zip.

## Log

- **29 Nov 2026**: owner's hand test of candidate 1: on einkamal.is and bland.is, OCR and Translate with Automatic did not translate Icelandic; Translate said the text was already in English. Cause: Automatic OCR read with the English pack only, and the source language came from the pack. Fixed (candidate 2): `Desktop/Ocr/TextLanguage.cs` tells the language from the words; Automatic OCR reads again with the languages they point to; Translate takes the source from them. 15 new checks (`Release360Rc2Checks`); `--release-360-only` 230; full suite 2294 passed. Owner's picture with everything on Automatic: read as Icelandic + English, translated from Icelandic, 11 of 15 pieces replaced. Checks flags: `--ocr-probe <picture>`, `--translate-reference <picture> --automatic`.
- **29 Nov 2026**: 3.6.0 **candidate 1** built from 0065b87 with the owner's go-ahead ("Build candidate"); not pushed, tagged or published.
  - `release/3.6.0`: `TinyRedactionTool-3.6.0.exe` (188.9 MB, SHA-256 `D0F21E4C…6E2A`), `TinyRedactionTool-3.6.0-SOURCE.zip` (git archive without `history/` and `Instructions/`), `SHA256SUMS-v3.6.0.txt`, `RELEASE-NOTES-3.6.0.md` (with the hand tests to do).
  - Packaged .exe: product version 3.6.0+0065b87; `--ocr-self-test` PASS as a standard user (engine load 0.35 s, recognition 46 ms; 10.2 s including the first unpack).
  - Measured against the 3.5.3 candidate 4 .exe (3 runs each): capture bar shown in 0.97–1.13 s (3.5.3: 1.01–1.15 s); idle working set 118–130 MB (121), private 43–48 MB (44–45), handles 511–536 (515). Memory with OCR or a model loaded: NOT RUN.
  - **For the owner:** hand-test the candidate (list in the release notes), then approve or report problems.
- **29 Nov 2026**: M5 done (acceptance), local commit. 3.6.0 is feature-complete for the owner's review; no candidate built.
  - **Full suite: 2280 passed, 0 failed** (3.5.3: 2064). `--release-360-only` 215 passed.
  - **Traceability:** `docs/TRACEABILITY-3.6.0.md` maps O01–O07, T01–T09 and P01–P10 to checks. PASS: O03, O06, O07, T01, T03–T05, T07, T09, P01–P03 (stills), P04, P07, P10, and T02 and T06 as described there. PARTIAL or NOT RUN, with reasons: O01, O02 (no CER/WER ground truth), O04 and O05 (hand tests, video), T08 (save and reopen), P05 (invalid certificate), P06 (Windows networking off needs admin), P08 (unwritable folder, UNC), P09 (handle counts), real online services, size/startup/RAM measurements.
  - **P03 canary** (`Release360M5Checks`): three secret tokens under Opaque, Blur and Pixelate; OCR and Grab & Translate never put them in the tab, clipboard, review, service request, result or saved project.
  - **T06** (`--translate-reference <picture>`, the owner's reference, not committed): same size, 0 pixels changed outside the glyph masks, 16 of 17 pieces replaced, 1 left as it was and outlined, 11.5 s. Quality is poor in places because OCR misreads UI glyphs and bullets; see the traceability file. **Auto-decided fix:** what OCR makes of drop-down arrows, tick boxes and bullets ("~", "|", "{|", "@", "©") now separates pieces and is never painted over; before, a row of separate controls was one piece drawn across the controls (12 → 17 pieces).
  - **Fixed, found by the full suite:** the model install prompt used a plain Windows message box (now TRT's themed box); "Offline (on This PC)" → "Offline (On This PC)". The menu path is Edit › Layers › Flatten Translation (docs corrected). Older order checks updated for Translate.
  - **For the owner:** review the M3–M5 auto-decisions in the log entries below; then decide whether to build a 3.6.0 candidate (repackage the .exe with M2–M5, measure size, startup and memory against 3.5.3).
- **29 Nov 2026**: M4 done (Grab & Translate), local commit. Made overnight under the owner's standing instruction to take the recommended option; for the owner to review:
  - **Where:** Translate sits after OCR on the capture bar and between OCR and Crop on the editor toolbar. Tooltip in Title Case, "Translate: Capture and Translate Text Within an Image", following the owner's OCR choice (the spec writes it in sentence case). Menu item Grab & Translate; Edit › Layers › Flatten Translation in the result tab.
  - **Flow:** the OCR selection (same frozen composited pixels), then Confirm Translation / Cancel Translation with the target language and the service shown; the service is checked (policy, network switch) before anything is read; OCR; pieces; review; translate; reconstruct; new tab. The source tab is never changed.
  - **Review (auto-decided):** shown for offline translation too, so OCR mistakes can be corrected before translating; it follows "Show Me the Text Before It Is Translated". Each piece can be edited or left out; the review names the service and, when online, its address.
  - **Pieces:** OCR lines are grouped into pieces (a label, a button, a paragraph): words far apart on a line are split; wrapped lines join only when the earlier line is long and they line up; hyphens at line ends are removed; Chinese and Japanese join without spaces.
  - **Reconstruction (`Desktop/Translation/Reconstruction.cs`):** background from a ring round the piece that leaves out other text and redactions: a robust median when nearly uniform, a fitted plane when a smooth gradient, otherwise the piece is left alone. Glyph mask by colour distance from that background inside the word boxes (plus 2 px), with the anti-aliased fringe; if the mask runs into the edge of that area (a border, an icon) the piece is left alone. Text colour from the strongest ink, bold from ink density. The translation is fitted with the WPF text measurement used for export, shrinking down to 70 %, growing only into clear space; no automatic layout expansion. Only when everything for a piece succeeds are its glyph pixels repainted; every other pixel is identical to the input (checked).
  - **Redactions (auto-decided):** their coverage is worked out by drawing every redaction solid black on white (so blur and pixelate count fully), frozen with the selection; text within 5 px of a redaction is never repainted.
  - **Pieces left as they were** (not translated, left out, busy background, border, redaction, does not fit) keep their original pixels and get an orange dashed outline on screen only (never saved or copied); the copied text marks them "[Not translated]".
  - **Known limitations:** no separate "restore original result" beyond normal undo of the result tab; no wrapping beyond the piece's own lines and the clear space below it; no suggested shorter translation; italic and rotation are not estimated.
  - Checks: `Release360M4Checks` (pieces; drawn pictures on plain, gradient and noisy backgrounds, a border, a redaction, failures, too long; editor and capture bar end to end with the bundled OCR and a stand-in service, never the network; policy). `--release-360-only` 205 passed. One M2 check updated for the new toolbar order. Full suite NOT RUN at this step (planned at M5).
- **29 Nov 2026**: M3 done (translation providers and components), local commit. Made overnight under the owner's standing instruction to take the recommended option; for the owner to review:
  - **Offline engine (auto-decided, recommended option):** TRT runs OPUS-MT (Marian) models with its own C# inference code (`Desktop/Translation/Marian.cs`: safetensors reader, SentencePiece tokenizer from `source.spm`/`target.spm`, encoder-decoder transformer, greedy decoding, sentence by sentence). No ONNX Runtime, CTranslate2, Python or GPU, so no new native dependency or licence. Pairs without a direct model pivot through English. Measured on the real is-en model (T02): load about 1.1 s, three short translations about 3.1 s, correct output ("Góðan daginn." gives "Good morning.").
  - **Catalogue:** 19 Helsinki-NLP models (Apache-2.0 per their Hugging Face cards), pinned to commits with SHA-256 per file, embedded from `dependencies/translation-catalog.json`. **Left out, for the owner:** en-de, ru-en and zh-en (no licence on the card); fr-en (different file layout); en-zh (no safetensors); no-en and pt-en (repository refused access, 401). So German, Russian and Chinese work only one way, French only from English, Norwegian and Portuguese not offline.
  - Online providers: Google (free, unofficial), Google Cloud (key), LibreTranslate, OpenAI-compatible. HTTPS only (HTTP to loopback by opt-in), no redirects, no cookies, size and time limits, retries only for 408/429/5xx, errors never include text, key or server text. Network off by default; policy DisableTranslation, DisableOnlineTranslation and DisableExternalModelDownloads are checked before any request. Keys in DPAPI files per provider, never in settings.
  - Settings: new Translation and Components tabs. Help has a "Translation and components" section; THIRD-PARTY.md lists OPUS-MT.
  - Checks: `Release360M3Checks` (fake server for every provider, installer with fake Hugging Face, policy, keys, UI, T02 on the real model when it is in `.models-dev`, which is gitignored). `--release-360-only` 160 passed. Full suite NOT RUN at this step (planned at M5).
- **29 Nov 2026**: owner chose Title Case for the OCR tooltip: now "OCR: Capture Text from a Selection" on the capture bar and the toolbar; the Release027 exemption is removed. `--release-360-only` 58 passed; the full suite was not rerun for this wording change (owner's call).
- **29 Nov 2026**: M2 done (OCR UX and output), local commit. OCR button on the capture bar after Screen Recorder and on the editor toolbar before Crop (tooltip "OCR: Capture text from a selection"). Both read frozen pixels only: the screen frozen before the selection, or the editor's composited picture (redactions, annotations, crop; the paused video frame) frozen when the selection is made, made stale by any change. Confirm/Cancel and the language under the selection; Esc cancels; progress with Cancel. Result: a new tab, white picture, black 16 DIP (12 pt) editable text, split into items of at most 10,000 characters with nothing cut; uncertain words shaded; plain text copied unless Settings › OCR or `disableAutomaticOcrClipboard` says no; cancel, failure and an empty result change neither tabs nor clipboard. Managed policy schema 2 adds `disableOcr`, `disableTranslation`, `disableOnlineTranslation`, `disableAutomaticOcrClipboard`, `disableExternalModelDownloads` (fail closed; schema 1 refuses them). Help has an OCR section and the Windows clipboard history/sync disclosure. 58 checks in `--release-360-only`; full suite 2123 passed. Flagged to owner: the spec's sentence-case tooltip conflicts with the Title Case house rule (Release027Checks exempts that exact string). NOT RUN: a hand test of the live capture-bar path with a real drag; cancelling mid-recognition (Cancel abandons the engine run, it does not stop it); the language box in the capture screen interactively; repackaging.

- **29 Nov 2026**: owner approved downloading the licence texts. GPL-3.0, Apache-2.0, Leptonica, zlib, libpng, libjpeg-turbo (with its IJG README) and libtiff are in `licenses/` and ship in the program's `licenses` folder; sources in THIRD-PARTY.md. New check in `--release-300-only` (22 passed). NOT RUN: repackaging the .exe with them.
- **29 Nov 2026**: owner decided D4–D6. M1 done (engine and packaging): the pinned engine, the app-local Visual C++ runtime and the 17 packs are staged by `Stage-Ocr.ps1` (every input hash-pinned in `dependencies/ocr-pins.json`) and travel in the .exe under `ocr/`; TRT checks them against `ocr-manifest.json` and loads them only on the first recognition. Recognition service in `Desktop/Ocr` (composited pixels in, never a file; words, lines and blocks with the engine's own confidences; one engine per language set, one recognition at a time, released after 2 minutes idle; cancellation). `--ocr-spike` 24 checks passed. The packaged .exe (`--ocr-self-test`), as a standard user, loaded every engine file from its own extracted folder and read the Icelandic and English sample word for word (engine load 0.5 s, recognition 47 ms). The owner's Icelandic reference picture (isl+eng, 1240 × 462): 0.2 s, mean confidence 73, nearly all words right; drop-down arrows and icons come out as stray letters ("v", "©"), for M2. The .exe grew from 124.4 MB to 188.5 MB, and its first start unpacks 181 MB (about 12 s once; 2 s after). Full suite 2064 passed, 0 failed (the OCR checks run separately). `Bootstrap-Dev.ps1` now also fetches the pinned engine and packs and takes the Visual C++ runtime from a local Visual Studio 2022. Tesseract's only network code is its debugging viewer, which stays off; no connection was seen. NOT RUN: a run with the network switched off (needs administrator rights here). The engine is Tesseract 5.0.0 inside the 2022 wrapper, and its built-in image readers are older versions (libtiff 4.4.0, libpng 1.6.37) with published flaws; TRT never hands it a file, only pixels.
- **29 Nov 2026**: owner's hand test of candidate 2: a Directory Opus folder list came out clipped at the sides and without its column header (FastStone kept them). Causes: the row lit under the pointer, columns that read the same on every row, 16-pixel tile edges, and no header kept above a non-web pane. Fixed (eef5e11): the pointer is moved off the window during an automatic capture, the part that scrolls is found and widened to the pixel, and a still header is kept once. 4 new checks; `--release-353-only` 65, `--scroll-live` 8, full suite 2058. Live on the owner's Opus: Completed, full width, header, 320 rows once. Third candidate built.
- **29 Nov 2026**: owner asked to fix the Opus wheel-only ending first: at the end of the list Opus redraws a patch on a step that moves nothing, and the engine went back a step it never took (AlignmentFailed, 3 of 6 runs, picture complete). Fixed (9143b6a); new check fails on the old engine. Live: 5 of 5 EndInferred. `--release-353-only` 66, `--scroll-live` 8, full suite 2059. Third candidate rebuilt with it.
- **29 Nov 2026**: owner's hand test of candidate 3: web pages kept ending with Keep / Continue Manually / Discard. Cause: an animated picture (GIF, video) changed between screens, so the join scored 0.91 against 0.95 (and every step waited 2 s). Not the scroll speed. Fixed (27c7252): animations are found by where they change, marked live and left out of joins. 5 new checks; `--release-353-only` 71, `--scroll-live` 8, full suite 2064. Live Firefox: Wikipedia "Scrolling" 4 of 4, "GIF" 8 of 9 (one unexplained AlignmentFailed); Opus unchanged. Fourth candidate built.
- **29 Nov 2026**: owner approved publishing 3.5.3. Records marked released, the exe rebuilt from the release commit, tag `v3.5.3`, main pushed, GitHub release with the exe, `SHA256SUMS-v3.5.3.txt` and the source zip.
- **29 Nov 2026**: owner approved starting 3.6.0. M1 findings so far (no code yet): Windows OCR on this PC offers only en-GB and en-US and does not support Icelandic at all, so it cannot meet decision 05.3; Tesseract stays the choice. tessdata_fast (Apache-2.0, commit 8741641): the 17 approved packs total 56,233,879 bytes uncompressed (fin 7.9 MB and nld 6.1 MB are the largest). .NET wrapper candidate: NuGet `Tesseract` 5.2.0 (Apache-2.0, 5.7 MB package, last published Nov 2022) with native Tesseract and Leptonica x64 DLLs, which need the Visual C++ 2015–2022 runtime (present on this PC; not part of the .NET runtime TRT requires). Licence: Tesseract is Apache-2.0, which is not compatible with GPL-2.0 alone; TRT's "or later" allows the combined program to be distributed under GPL-3.0, which is. That is a licence decision for the owner (spec: no implicit relicensing). Asked the owner before downloading anything.
- **29 Nov 2026**: owner's hand test: the first candidate froze TRT on every scrolling capture (Esc dead, Task Manager needed). Cause: a UI-thread deadlock when attaching UI Automation, missed because the checks ran the engine off the UI thread. Fixed (dfa34ef): no blocking on the caller's thread; the capture runs on a worker. Four new live checks run the product path from a WPF UI thread, including a real Esc; they fail on the old code. `--scroll-live` 8 passed, `--release-353-only` 61, full suite 2054. Second candidate built.

- **29 Nov 2026**: 3.5.3 candidate built from d6f38b2 into `release/3.5.3` (exe, source zip, SHA256SUMS, release notes); the exe reports 3.5.3+d6f38b2 and starts. This status file was created.
- **29 Nov 2026**: 3.5.3 implemented (d6f38b2): new engine in `Desktop/Scrolling`, prompt, by-hand mode; 61 synthetic and 4 live checks; full suite 2054 passed.
- **29 Nov 2026**: owner approved starting 3.5.3.
- **29 Nov 2026**: 3.5.2 released with approval (797d610, tag v3.5.2), after the profile-switch fix (5854194).
- **29 Nov 2026**: 3.5.2 implemented; decisions D1–D3 approved.
