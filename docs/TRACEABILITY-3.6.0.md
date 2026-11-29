# 3.6.0 traceability: specification → change → evidence

Specification: `Instructions/package/specs/03-v3.6.0.md`, `specs/04-security.md` and the 3.6.0 rows of the test register (O01–O07, T01–T09, P01–P10, `specs/05-validation.md`).
Baseline: 3.5.3 (tag `v3.5.3`). Work: local commits M1 fc91f2e, licences c9cfe90, M2 e175bb8 and cb78f24, M3 90a9cfb, M4 71b591e, and the M5 commit after it. Nothing pushed, tagged or packaged.
Environment: Windows 11 Pro 10.0.26200 over Remote Desktop, .NET SDK 10.0.403 (repository `.sdk`), x64, Debug build, one 1920 × 1080 monitor at 100 %.

Status words follow `specs/05-validation.md`: **PASS** (automated check run and passed), **PARTIAL** (some of the required scope ran and passed; the rest is listed as NOT RUN), **NOT RUN**. A scenario that is NOT RUN, wholly or in part, is not a pass. No release candidate has been built for 3.6.0, so nothing below was measured on a packaged .exe except where M1 says so.

Check names are the lines printed by `--release-360-only` (215 checks: M2, M3, M4 and M5), `--ocr-spike` (24, M1), `--translate-reference <picture>` (T06, 4) and the full suite.

## Design

| Spec part | Implementation |
|---|---|
| OCR engine (decision 05.3) | Tesseract 5 through NuGet `Tesseract` 5.2.0 (D5), tessdata_fast packs for the 17 languages, hash-pinned (`dependencies/ocr-pins.json`, `Stage-Ocr.ps1`), inside the .exe under `ocr/`, checked against `ocr-manifest.json` on first use; Visual C++ runtime app-local (D6). Windows OCR was rejected: no Icelandic on this PC |
| Recognition service | `Desktop/Ocr`: composited pixels in (never a file), words/lines/blocks with confidences, one engine per language set, one recognition at a time, released after 2 minutes idle |
| OCR UX | Capture bar and editor toolbar; frozen pixels (screen frozen before selection; editor composited picture frozen at selection, made stale by any change); Confirm/Cancel with language; new tab with white picture and editable 16 px text items of at most 10,000 characters; uncertain words shaded; clipboard by setting and policy |
| Translation providers | `Desktop/Translation`: offline OPUS-MT (Marian) in TRT's own C# (`Marian.cs`), pivot through English; Google (unofficial), Google Cloud, LibreTranslate, OpenAI-compatible. HTTPS only, no redirects or cookies, size/time limits, bounded retries, never a silent provider switch |
| Components | 19 pinned OPUS-MT models (`dependencies/translation-catalog.json`), downloaded only from Hugging Face with per-file SHA-256, staged and swapped atomically |
| Grab & Translate | `CaptureController.Translate.cs`, `MainWindow.Translate.cs`, `Desktop/Translation/Reconstruction.cs`: pieces, review, translation, per-piece background model and glyph mask, fitting, new tab with editable text items, outline on screen only for pieces left as they were, Flatten Translation |
| Policy | Managed policy schema 2: `disableOcr`, `disableTranslation`, `disableOnlineTranslation`, `disableAutomaticOcrClipboard`, `disableExternalModelDownloads` (fail closed; schema 1 refuses them) |
| OpenCV, Python, WebView, GPU, admin rights, telemetry | None |

## OCR (O01–O07)

| Spec | Requirement | Evidence | Status |
|---|---|---|---|
| O01 | All 17 packs present, no network: each recognised with the selected language; report quality | M1: `--ocr-spike` 24 passed (every pack verified against its hash and loaded); the packaged .exe (`--ocr-self-test`) as a standard user read the Icelandic and English sample word for word. Tesseract's only network code (debug viewer) stays off | PARTIAL: per-language recognition quality was measured for Icelandic and English only; a run with the network switched off NOT RUN (needs administrator rights) |
| O02 | Icelandic screenshot, accented Latin, CJK against hand-labelled text; CER/WER per fixture | The owner's Icelandic reference (isl+eng, 1240 × 462): mean confidence 73, nearly all words right; drop-down arrows and icons read as stray marks | NOT RUN: no hand-labelled ground truth, so no CER/WER; accented Latin and CJK fixtures not run |
| O03 | Automatic/manual and mixed text: uncertainty surfaced, correction possible | "3.6.0 languages: …" (Automatic or one to three languages); "a word the engine was unsure of is marked", "the unsure word is shaded in its text item"; result is editable text; Grab & Translate review allows correction | PASS (synthetic) |
| O04 | External and editor capture, drag/click-click: confirm/cancel, correct frozen pixels | "3.6.0 confirmation: …" (5), "3.6.0 bar: …", "3.6.0 editor: the selection freezes its composited pixels at once", "a change after the selection makes it stale; nothing is read", Confirm/Cancel checks | PARTIAL: a hand test of the live capture-bar path with a real drag NOT RUN |
| O05 | Video frame changes after selection: exact selected composited frame processed | The editor freezes the composited picture when the selection is made (same code path for a paused video frame); "a change after the selection makes it stale" | PARTIAL: no check plays a video on after the selection; video-frame OCR by hand NOT RUN |
| O06 | Long text over 10k characters, empty results: editable white canvas, no clipping, explicit limits | "3.6.0 text: a long text is split at spaces into items of at most 10,000 characters…", "text with no break is split exactly", "a split never breaks a character in two", "a long result is stacked as several text items… none lost", "text too long for one picture is refused, not cut short", "when no text is found it says so" | PASS (synthetic) |
| O07 | Clipboard on/off, cancel/failure: Unicode correct, no unintended change | "the text is copied to the clipboard as plain text", "with copying off the text is not copied", "cancelling OCR changes nothing (no tab, no clipboard change)", "Cancel OCR stops; nothing is read, copied or opened", policy DisableAutomaticOcrClipboard | PASS |

## Translation (T01–T09)

| Spec | Requirement | Evidence | Status |
|---|---|---|---|
| T01 | First launch, missing offline models: no network, explicit install or alternative | "translation is offline with the network off and review on by default"; "offline translation … without its model, says to install it and never goes online"; "a pair with no offline model says it isn't available (no switch to a service)" | PASS |
| T02 | Offline Icelandic–English installed model: real CPU test, quality and size | "T02: offline Icelandic to English translates "Góðan daginn." (got "Good morning.")", "a sentence keeps its place name", "the sentence's meaning comes through", "a block keeps its lines". Load about 1.1 s; three short translations about 3.1 s | PASS on the real is-en model (runs only where `.models-dev` holds it); bilingual quality sample beyond these sentences NOT RUN |
| T03 | Free/Cloud/LibreTranslate/OpenAI-compatible mock: request schema, block mapping, no pixels | Fake-server checks for every provider ("Google (unofficial) posts the text in the body…", "Google Cloud sends the key in its header only…", "LibreTranslate posts q as a list…", "OpenAI-compatible sends the fixed instruction and the text only as JSON data…"); answers matched by ID; only text is ever sent | PASS (mock servers); real services NOT RUN |
| T04 | Rate limit, timeout, auth error, malformed reply: clear failure, bounded retry, never switch provider | "429 and 503 are retried…", "a server still failing after three tries gives up", "a Retry-After over 30 seconds isn't waited for", "400/401/402/403/404 is not retried…", "a malformed Google answer is refused", "an answer over 4 MB is refused", "cancelling stops the request" | PASS (mock servers) |
| T05 | Review edit/exclude/cancel: only approved text leaves the device | "3.6.0 M4 editor: the review shows the exact text; cancelling it sends nothing and opens no tab", "a piece left out at review keeps its pixels", "3.6.0 M4 online: the review shows the service and its address; cancel sends nothing", P03 checks | PASS |
| T06 | Original Icelandic example: same size, icons and borders unchanged, readable fitting or explicit unresolved regions | `--translate-reference` on the owner's reference picture (not committed), offline is→en, isl+eng; see **T06 result** below. "same size; no pixel changed outside the glyph masks (0), none outside the word boxes (0)" | PASS on safety (size, untouched pixels, unresolved pieces outlined); translation quality on this picture is poor, see below |
| T07 | Gradient, complex photo, oversized text: failed region kept, no silent erase | "3.6.0 M4 picture: text on a smooth gradient is replaced with the gradient continued", "text on a busy background keeps its original pixels", "text whose marks run into a border or graphic is left alone", "a translation that doesn't fit leaves the text as it was" | PASS (synthetic) |
| T08 | Edit/undo/flatten/export/reopen: editable layers, correct export, original unchanged | "each replaced piece is an editable text item", "Flatten Translation makes the translated text part of the picture", "the picture translated from is not changed"; text items use the existing annotation save/export code | PARTIAL: saving the result as a project and reopening it, and undo in the result tab, are not checked for Grab & Translate specifically |
| T09 | No text, provider cancel, partial failure: clear status, bounded resources, no fake success | "when nothing is translated it says so; no tab and no clipboard change", "Cancel Translation stops; nothing is read, sent or opened", "a partial answer keeps the good block and marks the other failed with its original", "a piece that failed to translate keeps its pixels", "the copied text marks pieces left untranslated" | PASS; resource bounds see P09 |

### T06 result (offline is→en, isl+eng, this PC)

- Input 1240 × 462. OCR, translation and reconstruction together 11.5 s (most of it loading the translation model).
- 17 pieces: 16 replaced, 1 left as it was (the translation did not fit) and outlined. 20,957 pixels repainted; 0 pixels changed outside the glyph masks and 0 outside the word boxes; the flattened result keeps the reference's size.
- Found on the first run and fixed in M5: OCR reads drop-down arrows and tick boxes as "~", "|" or "{|", which joined a whole row of separate controls into one piece and drew its translation across the controls. Those marks now separate pieces and are never painted over (check "T06 follow-up: …"). The run went from 12 pieces to 17.
- Still seen, not fixed (known limitations): bullet glyphs attached to a word ("⊕Hæð" read as "@Hxeds") keep stray characters and lose letters, so some translations are wrong ("Hæð" → "Opened", "Hár" → "& Edit..."); the model takes the wrong sense of a single word ("LEITA" → "THOSE"); an accent left by OCR's mask in the heading; a few text colours come out tinted. Translation quality depends on OCR quality and is not claimed.

### Candidate 2: the language on Automatic (found by the owner's hand test of candidate 1)

- **Fault.** With OCR on Automatic and Windows in English, OCR read Icelandic web pages (einkamal.is, bland.is) with the English pack only (its score, 62, was not low enough to try other packs, and only other scripts were tried). Translate then took its source language from that pack and said the text was "already in English". The T06 run above did not catch it because it set OCR to Icelandic + English and the source to Icelandic.
- **Fix.** `Desktop/Ocr/TextLanguage.cs` tells the language of a text from its common words and special letters (13 Latin-script languages; Russian and Japanese by their letters). Automatic OCR reads again with up to 3 languages the first reading's words point to, and Translate takes the source language from the words when it is on Automatic.
- **Checks** (`Release360Rc2Checks`, 15, in `--release-360-only` and the full suite): Icelandic read with the English pack is still Icelandic; Icelandic, English, Danish, Swedish, German and French sentences; Russian and Japanese; one or two words say nothing; Automatic OCR reads again with isl+eng; Translate with everything on Automatic translates an Icelandic picture from Icelandic; English text to English is still refused.
- **Owner's picture, everything on Automatic** (`--translate-reference <picture> --automatic`, offline is→en): read as Icelandic + English (score 79, against 62 with English alone), translated from Icelandic; 15 pieces, 11 replaced, 4 too long to fit and outlined; 0 pixels changed outside the glyph masks; 9.5 s. Translation quality is as poor in places as in T06 (for example "LEITA" → "THOSE", "og vill eiga" → "and wild").

## Privacy, security and regression (P01–P10)

| Spec | Requirement | Evidence | Status |
|---|---|---|---|
| P01 | Each policy and combination, older valid policy: UI and service enforcement, backward compatibility | "3.6.0 policy: …" (schema 2 reads all five; schema 1 files still load; DisableOCR at UI and service; clipboard); M3 policy checks (DisableTranslation, DisableOnlineTranslation, DisableExternalModelDownloads before any request); "3.6.0 M4 policy: every way into Translate is refused" | PASS (each control alone and the combinations the checks set; not every combination) |
| P02 | Invalid, unknown, duplicate policy properties: fail closed | "schema 1 does not know the OCR controls (refused, fail closed)", "an unknown schema, a non-Boolean or a repeated control is refused" | PASS |
| P03 | Redacted synthetic canary in still/video: no hidden text in OCR, network, clipboard, output, project, logs | M5 `Release360M5Checks`: three canary tokens under Opaque, Blur and Pixelate; "P03: OCR never reveals text under a … redaction (tab and clipboard)", "P03: text under a … redaction never reaches the review, the service, the clipboard or the result project", "text beside a redaction is never repainted". TRT writes no OCR or translation text to logs | PASS for stills; video NOT RUN |
| P04 | Credentials save/remove, cross-user portability: protected secret, no plaintext | "a key round-trips through DPAPI and isn't readable in its file", "one provider's key file can't be read as another's", "removing a key deletes it", "settings.json holds no key" | PASS; another Windows user reading the file NOT RUN (DPAPI CurrentUser scope) |
| P05 | Redirect, invalid certificate, custom endpoint: refuse, no secret forwarding | "a redirect is refused, not followed", "plain HTTP to another computer is refused even with local HTTP allowed", "addresses with a user name, a query, another scheme, or none are refused", "a redirect away from Hugging Face is refused" | PARTIAL: an invalid certificate NOT RUN (default .NET validation is not overridden) |
| P06 | Network disabled/managed block, loopback: no new request, all entry points | "with the network switch off, an online provider sends nothing", "policy DisableOnlineTranslation stops an online provider before any request", "a server on this PC counts as online for policy (nothing is sent)", "3.6.0 M4 online: refused, and says why, while online translation is off" | PARTIAL: a run with Windows networking actually off NOT RUN (needs administrator rights) |
| P07 | Invalid hash, path traversal, interrupted download: fail closed, roll back, no execution | "a file with the wrong hash installs nothing…", "an interrupted download installs nothing and keeps the earlier copy", "after an interrupted swap the earlier copy is put back", "a model file changed after install is refused when loaded", "a file of the wrong size is refused"; file names come only from the embedded catalogue | PASS |
| P08 | Portable unwritable folder, AppData, custom UNC or mapped drive | "a network share or a relative folder can't hold components", "a network folder is refused before any request", "the Components tab shows where components are kept" | PARTIAL: an unwritable portable folder and a real UNC or mapped drive NOT RUN |
| P09 | Cancellation and repeated operations: no growing handles, temp chunks, dangling workers | "no staging folder is left behind", "cancelling a download keeps nothing", "loaded models can be let go"; the OCR engine is released after 2 minutes idle | PARTIAL: handle and memory counts over repeated OCR and translation NOT RUN |
| P10 | Existing capture/edit/export/settings/help/update checks: no unrelated regressions | Full suite at M5: 2280 passed, 0 failed (3.5.3: 2064). Older checks updated for the new layout: editor toolbar order (M2, 0.27.0), capture bar order (0.27.0), Edit › Layers counts visible items (Flatten Translation shows only in a result tab). The full suite also found two real faults, fixed in M5: the model install prompt used an unthemed Windows message box, and the Settings label "Offline (on This PC)" was not Title Case | PASS (candidate 2, with the language fix: full suite 2294 passed, 0 failed) |

## Measurements (spec: Measurements)

| Item | Result |
|---|---|
| Package size | Candidate 1 (0065b87): 188.9 MB (180 MiB), against 124.4 MB (119 MiB) for 3.5.3; first start unpacks (OCR self-test including the unpack 10.2 s) |
| OCR | M1 packaged: engine load 0.5 s, recognition 47 ms on the sample; reference picture 0.2 s |
| Offline translation | T02: model load about 1.1 s; three short sentences about 3.1 s; is-en model files are downloaded on request, not bundled |
| Startup, idle working set, private bytes, peak RAM/handles/CPU against 3.5.3 | Candidate 1 against the 3.5.3 candidate 4 .exe, this PC, 3 runs each, after the first unpack: first visible window (capture bar) 0.97–1.13 s (3.5.3: 1.01–1.15 s). About 70 s after start, OCR and translation not used: working set 118–130 MB (121), private bytes 43–48 MB (44–45), peak working set 132–133 MB (136), handles 511–536 (515), threads 15–20 (15), CPU 1.7–4.1 s (1.7–1.8). Memory with OCR or a translation model loaded, and over repeated runs: NOT RUN |
| OCR CER/WER per language | NOT RUN (no hand-labelled ground truth) |

## Not done in 3.6.0 (for the owner)

- Candidate 1 built from 0065b87; the owner's hand test found the language fault above. Candidate 2 (c2c27dd, `release/3.6.0-candidate-2`, not committed; exe SHA-256 `7B9D110C…9C84`) awaits the owner's hand test.
- Real online services (Google, Google Cloud, LibreTranslate, an OpenAI-compatible server) were never called; only mock servers.
- Offline models left out of the catalogue (en-de, ru-en, zh-en, fr-en, en-zh, no-en, pt-en), see the M3 log entry.
- Hand tests: the live capture-bar drag, video-frame OCR, Grab & Translate by a person.
