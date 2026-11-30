# Grab & Translate Quality Overhaul: Stage A (Investigation, Baseline, Diagnostics)

30 November 2026, on 3.6.0 candidate 3 (06555e9 + efbf5a1). No production code has been changed for this stage. The only code added is a development-only diagnostic in the Checks project (`Checks/GrabTranslateDiagnostics.cs`, `--translate-diagnose`), which is not part of the shipped app.

## 1. Method

- **Fixtures.** The owner's two screenshots, kept on this PC only (git-ignored) in `.models-dev/handtest/quality/`:
  - `01 original.png`: bland.is, a dark marketplace, 1127 × 692.
  - `02 original.png`: einkamal.is, a light search form, 1207 × 443.
  - The owner's own TRT results (`01 TRT.png`, `02 TRT.png`) are a different size from the originals, so they were read by eye and not compared pixel for pixel.
- **Ground truth:** `01-truth.json` and `02-truth.json`, beside the fixtures.
  - Each region has a box, a kind and its text.
  - Kinds:
    - *translate*: Icelandic to translate.
    - *preserve*: prices, numbers, product and place names, and English. Their pixels must not change.
    - *icon* and *photo*: no text, so nothing there may be read or changed.
  - Some regions also carry the italic or bold of the original and a reference translation, which is for reading the results, not for scoring.
  - Counts: 01 has 56 text regions (35 translate, 21 preserve) and 18 icon or photo regions. 02 has 22 text regions (19 translate, 3 preserve) and 15 icon regions.
- **Tool:**
  ```
  TinyRedaction.Checks.dll <out> --translate-diagnose <picture> <truth.json> [--ocr <setting>] [--provider offline|echo]
  ```
  - It runs the same stages as Grab & Translate, in order: `OcrService.ReadAsync`, `TextUnits.From`, the provider and `Reconstruction.Run`.
  - It writes three files:
    - `diagnose.txt`: OCR per region, every piece with its status, size, weight, colour and position, and the metrics.
    - `diagnose.json`: the same data, plus every OCR word with its box, confidence and line.
    - `diagnose-overlay.png`: changed pixels tinted, truth regions outlined, and pieces outlined by outcome.
- **Deterministic translation.** Two providers are used, and neither sends anything to the network:
  - *offline*: the installed Icelandic → English Marian model.
  - *echo*: returns each piece unchanged. This separates layout and preservation from translation.
- **Scoring rules:**
  - A word belongs to a region when the centre of its box lies inside the region, grown by 3 px.
  - CER and WER are edit distances after NFC normalisation and collapsing whitespace, totalled over the text regions.
- **Repeatability.** Each fixture was run on Automatic, on `isl+eng` and with echo. The results were identical apart from timings: Automatic chose `isl+eng` for both pictures.

## 2. Baseline (current code, offline provider, OCR on Automatic)

| Metric | 01 bland.is (dark) | 02 einkamal.is (light) |
|---|---|---|
| OCR CER / WER over text regions | **0.115 / 0.345** | 0.035 / 0.242 |
| Text regions found (recall) | 54 of 56 (0.964) | 22 of 22 (1.00) |
| Pieces belonging to real text (precision) | 51 of 62 (0.823) | 22 of 22 (1.00) |
| Regions matched by exactly one piece | 46 of 56 | 22 of 22 |
| Pieces merging two or more regions | 3 | 0 |
| Regions split into two or more pieces | 1 | 0 |
| Pieces with no real text (photos, icons) | 11 | 0 |
| OCR words in icon or photo areas | 34 | 17 |
| Regions to translate that were not translated | **5 of 35** | 0 of 19 |
| Preserve regions repainted (prices, names, English) | **19 of 21** | **3 of 3** |
| Icon or photo regions with changed pixels | **5** | 1 |
| Pixels changed outside the glyph masks | 0 | 0 |
| Pixels changed outside the regions to translate | 16,526 | 1,429 |
| Italic lost | n/a | **6 of 6** |
| Bold lost / bold added where the original is regular | 1 / **21** | 1 / 0 |
| Piece outcomes | Replaced 47, Background too complex 15 | Replaced 22 |
| OCR / pieces / reconstruction (ms) | 2,049 / 16 / 195 | 1,282 / 15 / 80 |
| Offline translation (ms) | 29,062 | 8,053 |
| Peak working set, offline (echo) | 520 MB (176 MB) | 468 MB (158 MB) |

**About these figures:**
- "Pixels changed outside the glyph masks" is the existing T06 measure. It stays 0: everything that changes is inside a mask.
- The problem is *which* masks are built. They cover prices, names, icons and parts of photos.
- Timings come from one run on this PC with the session connected.

### What the baseline shows, item by item

**OCR (01):**
- Missed completely: "Nýskráning" and "Leita", white on the blue and orange buttons.
- Wrong words:
  - "Gefins" was read as "ae" (confidence 42).
  - "Íbúð til leigu með" was read as "RS)" (24).
  - "Skrá auglýsingu" was read as "Skrá auglsingu" (confidence 2 and 0).
- Accents lost or changed: "Barnavörur" → "Barnavorur", "Iðnaður" → "lönaður", "Afþreying" → "Afpreying", "Kópavogi" → "Képavogi" (×2), "Reykjavík" → "Reykjavik" (×3), "Annað" → "Annad".
- Spaces lost: "Selja á Bland" → "SeljaáBland", "TIL LEIGU" → "TILLEIG".
- Wrong boxes: the box for "Kæru" starts 50 px early because it takes in the notice's border line, so the word falls outside its region.

**OCR (02):**
- Spaces lost: "á aldrinum" → "Galdrinum" (63), "Á öllu landinu" → "Áöllulandinu", "og vill eiga" → "og villeiga".
- Misread: "18" → "1g".
- The words lost are mostly in italic text.

**Pieces (01):**
- The navigation "Allar auglýsingar · Selja á Bland · Hjálp" became one piece, u2. It was translated as one string, with the separators.
- The section headings "Farartæki - Skoða" and "Fasteignir - Skoða" were each merged with their link.
- "Íþróttir & heilsa" was split in two.
- Eleven pieces came from photos.

**Icons read as text:**
- The notice's "i" icon was read as "Ci)" and became part of the notice text.
- The sidebar's tyre icon was read as "(5)" and became part of "Farart. aukahl.".
- The search box's icon was read as "=" and became part of "Allt".
- The logo's letters "L", "A", "N", "D" were read as text, and "L" was repainted.
- On 02, the plus icon became part of "Hár", so the icon was painted out.

**Preserving text:**
- Every price was repainted: "3.290.000" came back as "3,290000", and "990.000!" was repainted.
- Product names were re-rendered unchanged ("Toyota Corolla 2022"), or changed by the model ("Hyundai Ioniq" → "Hyundi Inoniq").
- English was re-rendered: "Looking for cozy studio" → "stydio".
- Place names were mistranslated: "Reykjavík" → "Smokey freak", "Álftanesi" → "Eelphantsi".
- On 02, "18", "40" and "BDSM" were repainted. "18" came back as "1g".

**Untranslated (01):**
- "Nýskráning" and "Leita" (not found).
- "Skrá auglýsingu", "Íbúð til leigu með" and "Annað" were left as "Background too complex". They sit on a saturated button, beside a photo, or were misread.

**Typography:**
- On 02, all six italic labels became upright.
- On 01, 21 regular labels became bold: the sidebar, the prices and the place names.
- Some colours took on a tint that wasn't in the original, from the coloured fringe of ClearType text: "Myndir" came back #6F3838 and "Notandanafn" #385138, where the original is grey.
- Text sits a little high or low wherever a word has an accent or a tall letter, such as "Á", "Þ" or "Í".

**Translation without context:**
- Lone labels are translated as fragments: "Konur" → "Female", "Hár" → "High", "LEITA" → "THOSE", "á" → "On".
- The owner's Google run shows the same pattern: "á aldrinum" → "the valley" and "og vill eiga" → "and ill rent". Those came from misread text sent as fragments.

## 3. Root causes in the source

**Established** means confirmed by the code and by the baseline. **Hypothesis** means it fits, but is to be confirmed in the stage that addresses it.

| # | Finding | Where | Status |
|---|---|---|---|
| R1 | OCR gets no preprocessing: there is no grey-scale conversion, no contrast step and no polarity step for light-on-dark text. Transparency is only flattened onto white. | `Desktop/Ocr/OcrService.cs:107`, `Desktop/Ocr/TextRecognizer.cs:81-100` (`ToPix` copies RGBA as it is) | Established (code). Hypothesis: it causes the missed button text and lost accents on 01; testing that is Stage B's first experiment. |
| R2 | The page is read in one pass, `PageSegMode.Auto` (PSM 3), over the whole selection. Nothing is re-read per line or region, and there is no choice between candidate readings. | `TextRecognizer.cs:71` | Established |
| R3 | Enlargement is 2× with WPF's default interpolation, and only when the selection is ≤ 1,000,000 px. Fixture 01 (0.78 MP) is enlarged; a full-HD capture would not be. | `OcrService.cs:96, 108-110` | Established |
| R4 | Automatic chooses the run with the highest *mean* page confidence. That rewards pages whose easy text reads well, and doesn't judge each region. | `OcrService.cs:122-139, 157` | Established (code) |
| R5 | Word boxes from Tesseract are trusted as given. A border line touching a word becomes part of its box ("Kæru"). | `TextRecognizer.cs:102-128`; used in `Reconstruction.cs:52-86` | Established (baseline) |
| R6 | Pieces follow Tesseract's lines. A line is split only at a gap wider than 1.5 × its height, a control glyph, an icon test, a chevron or a box edge. Inline separators ("·", "-", "\|") and the spacing of menu items don't split it, so the navigation and the "Heading - Skoða" links merge. | `Reconstruction.cs:52-86, 87-92` | Established |
| R7 | Icons are recognised only when filled and disc-like (the candidate 3 `Icon` test). Outline icons, tinted icons and icons that read as "(5)", "Ci)", "=", "@", "©", "S" or "Q" become words, so they become part of a piece and its mask. | `Reconstruction.cs:78` (`Icon`) | Established |
| R8 | Photos aren't detected before OCR. Words read in a photo become pieces, and are only stopped later by the background test (15 "Background too complex" on 01, 11 of them from photos). | `CaptureController.Translate.cs:66`; `Reconstruction.cs:257` | Established |
| R9 | Nothing is set aside to keep. Every piece, including numbers, prices, English, product names and place names, is sent and then re-rendered. A translation that is the same as the original is still repainted. | `CaptureController.Translate.cs:84-110`; `Reconstruction.cs:227-240` | Established |
| R10 | No context is sent. Each `TranslationBlock(id, text)` stands alone. Google Free sends pieces joined by newlines in one `q`; the OpenAI-compatible provider sends a fixed instruction and a JSON list. Neighbouring labels, the role of a piece (button, menu, heading) and the page's language aren't used. | `TranslationContracts.cs:12-13`; `OnlineProviders.cs:57-110, 178-204` | Established |
| R11 | The text colour is the median of the strongest quarter of the glyph core. On ClearType text that quarter takes in coloured fringe pixels, which tint grey text. | `Reconstruction.cs:420-423` | Established (baseline colours) |
| R12 | Weight is taken from the median horizontal run in the core against the size, and is never calibrated against the other text on the page. On 01, thin regular text measured as bold. Italic isn't measured at all: every annotation is set upright. | `Reconstruction.cs:424-440, 499` | Established |
| R13 | Only Segoe UI is used. Size comes from min(height / 0.8, size from width). The text is placed so that its *cap top* meets the top of the OCR word box, which includes accents and tall letters, rather than so that the baselines meet. | `Reconstruction.cs:209, 499-512` | Established (code); the visible offsets fit it |
| R14 | The mask includes everything inside the piece's words: icons OCR took for words, the logo's letters and photo pixels. Preserve regions are repainted because their piece was repainted (R9). | `Reconstruction.cs:310-362` | Established |
| R15 | Offline translation is the slowest stage (29 s on 01), and most of the peak memory is the offline model (520 MB against 176 MB with echo). OCR takes 1.3–2 s. Online providers were not timed: nothing was sent. | Baseline | Established (one PC) |

Working correctly today, and to be kept:
- Nothing outside the glyph masks changes.
- Reconstruction is transactional: a mask is painted only after its translation fits.
- No piece is allowed to overlap another.
- Redaction protection works, and the review comes before sending.
- None of the providers falls back to another.

## 4. Proposed plan, stage by stage

There are no website-specific rules. Tesseract is kept, and no new dependency is added: everything below uses WPF, .NET and the Tesseract engine already shipped. Each stage is checked against the baseline with the diagnostic and with new synthetic fixtures (see Stage G). A stage is accepted only if it improves its own metrics and makes none of the others worse.

- **B: OCR preprocessing.** Fixes R1–R4.
  - **Preprocessing.**
    - Convert to grey-scale with a luminance weighting.
    - Set polarity per area: find light-on-dark areas by their local background luminance, and invert them for OCR only.
    - Enlarge with high-quality (Fant) interpolation, 2× or 3× by the estimated text height. Lift the 1 MP limit by working in tiles, under a memory cap.
  - **Second pass.** Re-read each line, or each line found by the first pass, with PSM 7 (single line), padded with background.
  - **Choosing a reading.** For each region, choose among the readings by word confidence, by whether the characters are valid for the language (for example, "Képavogi" against Icelandic "ó"), and by not dropping characters. Report the per-region winner in the diagnostic.
  - **Experiment first:** polarity and enlargement on 01's buttons and sidebar. If they don't recover "Nýskráning", "Leita", "Gefins" and the accents, I'll report that before going further.
- **C: Finding the regions.** Fixes R5–R8.
  - Split pieces at measured pixel gaps between word boxes relative to the line's spacing, and at separator glyphs ("·", "•", "|", " - "), so menu items and "Heading - Link" become separate pieces.
  - Tighten word boxes to their ink, cutting out border lines.
  - Recognise icons by shape: a compact blob at the start or end of a label, unlike the label's letters in size, fill or colour, read as punctuation or a single character. Leave icons out of both the text and the mask.
  - Find photos before OCR, as areas of high colour variety; words found inside them don't become pieces.
- **D: Translating with context, and keeping what shouldn't change.** Fixes R9 and R10.
  - **Keep unchanged:**
    - Numbers, prices with currency, dates and model numbers (by pattern).
    - Pieces already in the target language: checked against a small built-in list of common English words, which adds no dependency.
    - Pieces the provider returns unchanged, compared after normalisation.
  - A kept piece keeps its pixels; its status is new, "Kept as it was".
  - **Context:**
    - Send the pieces of a row or group in reading order, as one numbered batch: `[1] … [2] …`, separated by markers the parser checks.
    - Send the language of the whole page with every piece.
    - For LLM providers, add structured context (neighbouring labels and the role of each piece) inside the data, still treated as untrusted. The output is still validated piece by piece.
  - **Needs your approval:** a review option, **Keep Numbers, Prices and Names Unchanged** (on by default). See section 6.
- **E: Masks and background.** Fixes R14.
  - Masks exclude icons, preserve regions and photo areas.
  - Estimate the background along each glyph row, for gradients and buttons, so that text on coloured buttons ("Skrá auglýsingu", "Leita") can be replaced instead of being outlined.
  - Reconstruction stays transactional.
- **F: Typography.** Fixes R11–R13.
  - Colour from the median of the *whole* glyph core, with fringe pixels removed by checking their saturation against the core's.
  - Weight calibrated across the page: group the stroke ratios of all pieces, and call a piece bold only when it is clearly heavier than the page's regular text.
  - Italic from the slant of vertical strokes, by shearing the mask and finding the angle with the narrowest vertical profile.
  - Baseline from the bottom of the mask, ignoring descenders. Size from cap height or x-height measured on the mask; the text is placed baseline to baseline.
  - Fonts: Segoe UI, Arial, Verdana, Tahoma or Georgia (Windows fonts only), chosen by comparing the width of the source text when rendered. Only fonts installed on the PC are used.
- **G: Testing everything together.**
  - Synthetic fixtures rendered with WPF, so their ground truth is exact: light and dark, coloured buttons, italic, bold, icons next to labels, prices, menus with separators, and text on photos.
  - Run with the two owner fixtures, under `--release-360-only` thresholds, plus a before/after report.

## 5. Proposed thresholds

Measured with `--translate-diagnose`, offline or echo provider, on the two owner fixtures and the Stage G synthetic set.

| Metric | Baseline 01 / 02 | Target |
|---|---|---|
| OCR CER | 0.115 / 0.035 | ≤ 0.03 / ≤ 0.02; synthetic ≤ 0.01 |
| OCR WER | 0.345 / 0.242 | ≤ 0.10 / ≤ 0.08 |
| Text regions found | 0.964 / 1.00 | ≥ 0.98 / 1.00 |
| Pieces belonging to real text | 0.823 / 1.00 | ≥ 0.95 |
| Pieces merging regions / regions split | 3, 1 / 0, 0 | 0 / 0 (synthetic and both fixtures) |
| Text replaced inside photos or icons | 1 (logo "L") / 0 | 0 |
| Regions to translate that were not translated | 5 / 0 | ≤ 1 / 0 |
| Preserve regions repainted | 19 / 3 | 0 / 0 |
| Icon or photo regions with changed pixels | 5 / 1 | 0 / 0 |
| Pixels changed outside glyph masks | 0 / 0 | 0 (unchanged) |
| Italic kept (02) | 0 of 6 | ≥ 5 of 6; synthetic ≥ 95 % |
| Bold added / lost | 21, 1 / 0, 1 | ≤ 1 / ≤ 1 |
| Colour difference, re-rendered vs original (synthetic) | not measured | ΔE2000 ≤ 6 |
| Baseline offset (synthetic) | not measured | ≤ 1 px, or 8 % of cap height |
| OCR time (01, without translation) | 2.0 s | ≤ 4.5 s |
| Pieces + reconstruction (01) | 0.21 s | ≤ 1.0 s |
| Extra peak memory, echo provider (01) | 176 MB | ≤ +150 MB |

The two "not measured" rows need ground truth that can only be exact on synthetic fixtures. They are added in Stage F and G, not estimated now.

## 6. Decisions needed from the owner

1. **Conflict: the default provider.**
   - The overhaul spec says, in §9.3 and §19: "Offline remains the overall default" and "Preserve offline-default operation".
   - Your decision D7 (30 November 2026, in candidate 3) made Google Translate (Free, Unofficial) with the Internet on the default.
   - My recommendation is to keep D7, the most recent decision, and to read the spec's lines as "offline keeps working fully when chosen".
   - Nothing in Stages B, C, E or F depends on this. Stage D does.
2. **New user-visible option (Stage D):**
   - **Keep Numbers, Prices and Names Unchanged**, on by default, in Settings › Translation and in the review window.
   - Without the option, the behaviour would be fixed and always on.
   - Recommended: the option, on by default.
3. **New status (Stage D):**
   - "Kept as it was" pieces are shown in the review but not outlined in the result. Recommended.

## 7. Dependencies and licensing

- No new dependencies, packages, models, Python, GPU or WebView.
- Everything uses .NET, WPF and the Tesseract 5 engine and traineddata already shipped (Apache-2.0).
- Font choice uses only fonts already installed on the PC; none is shipped.
- The licensing position (GPL-3.0-or-later for the released program) is unchanged.

## 8. Privacy of the diagnostic

- It runs only in the Checks project, on files given on its command line, and only when asked.
- It sends nothing: the offline or echo provider only.
- It reads no settings, keys or credentials.
- It writes only to the output folder given.
- The fixtures and the ground truth are git-ignored (`.models-dev/`), and so is the output (`test-output/`).
