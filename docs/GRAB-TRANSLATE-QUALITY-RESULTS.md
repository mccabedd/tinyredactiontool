# Grab & Translate Quality Overhaul: Results (Stages B–G)

Follows `docs/GRAB-TRANSLATE-QUALITY-STAGE-A.md`. The owner accepted Stage A's recommendations on 30 November 2026:
- Keep D7 (Google Translate, Free, Unofficial, with the Internet on, is the default).
- Add **Keep Numbers, Prices and Names Unchanged**, on by default, in Settings › Translation and in the review.
- Add the status **Kept as it was**: shown in the review, not outlined in the result.

Every figure below comes from `--translate-diagnose` on the two owner fixtures (git-ignored, `.models-dev/handtest/quality/`), with OCR on Automatic. Unless stated otherwise, the provider is `echo`, which returns the text unchanged, so the OCR and layout figures don't depend on a translation model. One run on this PC.

## Stage B: OCR preparation

**What changed (Grab and Translate only; plain OCR reads exactly as before):**
- **Grey, inverted when the page is dark.** The picture is given to the engine as grey (luminance). When most of it is dark, it is inverted, so light text on a dark page reads as dark text on light paper.
- **Smooth enlargement.** Up to 0.4 MP the picture is enlarged 3×, up to 1.6 MP 2× (bilinear), otherwise not at all. Before, the limit for 2× was 1 MP. Because the picture is grey, the engine's input stays about the size plain OCR's was.
- **The pointed language wins a close call.** In Automatic, the language that the first reading's words point to keeps the reading unless another is at least 10 points surer. On 02, the luminance reading would otherwise have gone to Norwegian (76 against 71).
- **A second look for missed text.**
  - Areas that look like a line of text, but where no word was read, are found from each pixel's colour difference to the colour round it. This catches white text on an orange or blue button, which is almost invisible in grey.
  - A frame round words already read (a button's edge) is not looked at.
  - Each area is read on its own as one line, enlarged to about 40 px tall.
  - What the engine is at least 70 % sure of, and doesn't overlap a word already read, is added as a line of its own.

**Tried and rejected (measured, then removed or kept out of the pipeline):**

| Variant | 01 CER | 02 CER | Why rejected |
|---|---|---|---|
| Ink (colour difference to the local background) as the page input | 0.163 | – | Worse: 6 regions missed |
| Polarity inverted area by area | 0.078 | – | Worse than whole-page luminance (0.048) |
| 3× enlargement for larger pictures | 0.045 | 0.035 | 02 lost a region |
| Every line read again on its own | 0.062 | 0.023 | Broke good lines ("990.000!", "villeiga", "@BDSM"). Restricted to unsure lines, it gained nothing, so it was removed |

**Result (echo provider):**

| Metric | 01 before → after | 02 before → after | Target |
|---|---|---|---|
| OCR CER | 0.115 → **0.042** | 0.035 → **0.023** | ≤ 0.03 / ≤ 0.02 |
| OCR WER | 0.345 → **0.173** | 0.242 → **0.152** | ≤ 0.10 / ≤ 0.08 |
| Text regions missed | 2 → 1 | 0 → 0 | |
| OCR time | 2.0 s → 2.4 s | 1.3 s → 1.6 s | ≤ 4.5 s |

- On 01, "Nýskráning" and "Leita" are now read. "Leita" comes back as "QLeita", because the magnifier icon is read as "Q" (Stage C's icon work).
- Accents are mostly recovered: "Kópavogi", "Reykjavík", "Barnavörur", "Afþreying".
- What is still wrong: on 02, spaces are still lost in the italic labels ("Áöllulandinu"). On 01: "Iðnaður" → "lönaður", "Íþróttir & heilsa" → "Íþróttir 8. heilsa", and words read in icons and photos (Stage C).
- The targets for CER and WER are not yet met. Stage C's icon and region work removes part of the remaining error, which is counted in the text regions.

**Checks:** `Checks/Release360QualityChecks.cs` (in `--release-360-only` and the full suite):
- A dark page is given to the engine as dark text on light paper.
- White text on an orange button that no word covers is found, and nothing is looked for where a line was already read, or round it.
- Plain OCR does no second look.
- Grab and Translate reads a drawn dark page and its button text ("Welcome back to the forum", "Search"), where plain OCR reads the same picture as noise. The button's word is read once and placed where it is.

## Stage C: Pieces, icons and photos

**What changed (how the words read are grouped into pieces to translate; `TextUnits` in `Desktop/Translation/Reconstruction.cs`):**
- **Separators.** `=`, `·`, `<`, `>`, `«`, `»`, `‹` and `›` standing alone now end a piece and are left out, like the drop-down arrows and bullets before. A dash standing alone ends a piece in a short line (6 words or fewer: "Farartæki - Skoða"), not in a sentence. A slash does not ("Vinátta / Spjall" is one label).
- **The line's own spacing.** Two words further apart than 4 of the line's ordinary gaps start a new piece (at least 0.9 and at most 1.5 line heights, the old fixed limit). Menu items set apart by spacing alone ("Selja á Bland   Hjálp") are now separate.
- **An icon has space round it.** A short, dense glyph is taken for an icon only when it has a gap of more than half a line height on at least one side. "&" read as "8." between two words now stays in "Íþróttir & heilsa".
- **Drawings read as letters.** A word with a vertical bar inside it ("B|L|aA|N|D|", the logo) is left out.
- **Photos.** In cells of 16 px, where no colour (to 4 bits a channel) covers a third of the cell and there are at least 24 colours, the picture is a photo. Photo cells close together are joined; groups of at least 6 cells spanning 3 or more each way are kept as rectangles. Words read in a photo are left out unless the engine is at least 85 % sure and the word has 3 letters or more.
- **A round icon glued to a word.** When the first character is one the engine makes of a ring (`Q`, `O`, `0`, `©`, `@`, `®`, `G`, `q`) and its shape is set apart by a clear column, about as wide as tall, and reaches above and below the rest of the word, it is cut off: "QLeita" → "Leita".

**Tried and rejected:** cutting any first shape set apart by a column cut real letters ("Fatnaður" → "atnaður", "Afþreying", "Pajero"), because small letters touch and the "first shape" was most of the word. Only filling a photo group's holes, or only its photo cells' rectangle, left 3–4 guesses ("ee", "k", "Pe Sarr") at the photos' edges.

**Result (echo provider; OCR is unchanged from Stage B):**

| Metric | 01 Stage B → C | 02 Stage B → C |
|---|---|---|
| Piece precision (pieces that belong to one text region) | 0.776 → **1** | 1 → 1 |
| Pieces spanning two regions | 1 → 0 | 0 → 0 |
| Regions split across pieces | 1 → 0 | 0 → 0 |
| Pieces outside any text region | 15 → **0** | 0 → 0 |
| Text regions missed | 1 → 1 | 0 → 0 |

- The one region still missed on 01 is the notice's close button ("x").
- OCR misreads that remain in pieces: "Íþróttir 8. heilsa", "lönaður", "|eita í sölutorgi" (the search box's placeholder). Stage D keeps such pieces from being made worse in translation; it can't correct them.

**Checks (`Release360QualityChecks.StageC`):** wide spacing splits menu items and even spacing doesn't; separator glyphs and a heading's dash split, a sentence's dash doesn't; a bar inside a word is left out; "8." close between words stays; a drawn photo is found, its unsure words are dropped, a sure word on it and its caption kept, and plain text with a coloured button is not a photo; a magnifier glued to "Search" is cut off and "Online" keeps its "O".

## Stage D: Context and preservation

**What changed:**
- **Keep Numbers, Prices and Names Unchanged** (the owner's choice, on by default), in Settings › Translation and at the top of the review. The rules are in `Desktop/Translation/Keep.cs` (`TranslationKeep`). They use only the piece's own text and the languages' common words, with no rules for any one website:
  - **Nothing to translate:** every word is a number or price ("299.900", "50%", "12:30"), a currency ("kr", "ISK", "€"), a code mixing letters and digits ("XC90"), capitals without a vowel ("BDSM"), or a single letter that isn't a word ("X", but not "á").
  - **A name with a number:** at most 5 words, a number among them, and every other word Title Case (two at least, or one with a year) or a short abbreviation, none of them a common word. For example "Toyota Corolla 2022" and "Hyundai Ioniq 5 2022"; not "Útsala 50%" or "Síða 2".
  - **Already in the target language:** 3 words or more. None of them is a common word of the page's language or uses its letters, and at least one is a common word of the target alone. For example "Looking for cozy studio" on an Icelandic page translated to English.
  - **Given back unchanged:** a piece the service returns the same is kept. This ignores case, accents, spacing and the punctuation round it, so "Kópavogi" back as "Kopavogi" is kept as "Kópavogi".
- **The status Kept as It Was.**
  - In the review, each piece kept shows the tag "Kept as It Was" (its tooltip says why), and it is not sent.
  - In the result, its pixels are left alone and it is not outlined.
  - The status line counts it separately from what was left for other reasons, and the copied text has it as it was.
  - Unticking the option in the review, or in Settings, sends everything as before.
- **Context for the services:**
  - The page's language is identified from all its pieces, not piece by piece (unchanged from candidate 2).
  - Google sends a batch's pieces in reading order as one text, a line each, so each piece is translated next to its neighbours (unchanged).
  - The OpenAI-compatible instruction now also says the blocks are one screen's text in reading order, that short blocks are labels, buttons or menu items, to use the blocks round them as context, and to keep names, numbers and prices unchanged. The text is still data only, and the reply is as strict as before.

**Result.** The figure is preserve regions (prices, numbers, names, English) that were repainted. With `echo`, every piece comes back unchanged, so the figures below use the offline provider (dev models, Icelandic → English), with the option on and off:

| Metric | 01 off → on | 02 off → on | Target |
|---|---|---|---|
| Preserve regions repainted | 20 → **1** | 3 → **0** | 0 / 0 |
| Translate regions kept by mistake | 0 → **0** | 0 → **0** | 0 |
| Pieces kept (by the rules / given back unchanged) | 0 → 19 (9 / 10) | 0 → 3 (3 / 0) | |

- The one left on 01 is "Álftanesi", a place name the offline model turns into "Eelphantsi". Telling that a word is a place name needs a list of places, which would be a rule for one country.
- OCR doesn't read "2022" or "kr" on some of 01's cards (small, light text). The pieces it does read ("Toyota Corolla", "3.290.000") are kept.

**Checks (`Release360QualityChecks.StageD`):**
- Prices, numbers, codes and abbreviations are kept; makes and models with a year are kept; English on an Icelandic page is kept (when translating to English only).
- Twelve phrases to translate, with and without numbers, are not kept.
- A reply that is the same, or differs only in accents, counts as unchanged.
- A kept piece's pixels are unchanged, it gets no text item, and the copied text has it as it was.
- The review keeps prices with the option on and sends everything with it off, and follows corrections.
- The option is on by default.
- The OpenAI instruction has the context and still the data-only rule.

## Stage E: Masks and background

**What changed (`Desktop/Translation/Reconstruction.cs`):**
- **Ink that leans out of its box.** After the fringe, the mask now follows the ink that joins on to it into a band just past the word boxes (Pad plus an eighth of the line height, 2 px at least). It never enters another piece's word boxes or redaction. This covers italic letters leaning past upright boxes, and the rest of an accent on a box's edge. The guard against marks running into a border or a box is unchanged, so a piece whose ink crosses its box edges a lot is still left alone (Complex Background).
- **Accents.**
  - The search above each word is 2 px wider, for an accent's fringe hanging past a narrow letter ("í").
  - An accent inside another piece's word box (OCR boxes often reach below the ink) is taken only when the two rows above it are clear, so it is set apart from that piece's letters. Before, any mark in another piece's box was left. The clear-row test now uses the rows above the mark itself, so it also works when OCR's box covers little more than the x-height.
- **Two-tone backgrounds.** A row-by-row background (the median of each row's samples either side of the text) is used when the plain colour and the gradient don't explain the background, or when it explains it with less than half the gradient's error. This is for a glossy button, or a band of two tones with the change running through the text, where the gradient left a smear of the middle tone.
- **A drop-down's arrow.** An arrow read by OCR as one symbol ("¥", "v") after a word is left out of the piece, so it is not repainted as text. After a number, the symbol is a currency and stays ("100 ¥").

**Diagnostics.** `--translate-diagnose` now lists each preserve or icon region that was touched, and, for each replaced piece, how many pixels it changed outside the translate regions.

**Result** (offline provider, Icelandic → English, Keep on; before = Stage D):

| Metric | 01 before → after | 02 before → after | Target |
|---|---|---|---|
| Preserve regions repainted | 1 → 1 | 0 → 0 | 0 |
| Icon or photo regions repainted | 0 → 0 | 1 → **0** | 0 |
| Pixels changed outside the translate regions | 392 → 402 | 78 → **0** | 0 |
| Pixels changed outside the masks | 0 → 0 | 0 → 0 | 0 |
| Pieces replaced / kept | 36 / 19 → 36 / 19 | 19 / 3 → 19 / 3 | |

- **Fixed by eye:** the accent left over "Á" on 01's cards, the fringe of the "í" accent in 02's search placeholder, the tails of the italic "og vill eiga" on 01, and the drop-down arrow on 02 that had been repainted with its label.
- **01's remaining 402 px are all "Álftanesi".** It is translated rather than kept (see Stage D), and its mask is now complete, accent included, so it covers a few more pixels than before.
- The heading dashes and the "| X" on 01 stay as they were, by Stage C's design (symbols on their own are not text to replace).

**Checks (`Release360QualityChecks.StageE`).** Each was confirmed to fail on the Stage D code and pass on this one:
- A drop-down's arrow read as "¥" is left out of the label's piece; after "100" it stays.
- An accent inside a kept price's overhanging box, above an x-height OCR box, is painted out with its word (0 px left), and the price is untouched.
- Italic words with upright per-word boxes are painted out whole (0 px left; the Stage D code leaves 9 px).
- A two-tone button's text is replaced with nothing left (the Stage D code leaves 923 px of smear).

## Stage F: Typography

**What changed (new `Desktop/Translation/Typography.cs`; `Reconstruction.cs` uses it):**
- **One measurement per piece.** Each piece's look (colour, stroke weight, slant, baseline, x-height or cap height) is measured once, before any piece is set. The diagnostics print it beside each piece.
- **Colour.**
  - Light or dark text is now decided against the background, not by the core's own pixels. A thin light core is mostly grey edges, which made white text on a dark page read as grey (#A5A6A8).
  - The colour is the strongest quarter of the core, after ClearType's tinted edge pixels are left out.
- **Bold** is decided across the page, against its own regular text, not against one fixed weight. A piece is bold when its strokes are a third heavier for its size than the page's lighter pieces and wider than about 1.4 px.
  - Strokes are measured by how much of each pixel is ink. Light text on dark is measured in linear light and dark text on light as stored, because text is drawn so its edges look alike either way.
- **Italic** is judged by how the letters line up when leaned forward against leaned back, not by whether a lean beats upright. Small italic text is soft enough that no lean beats upright, but the two directions still differ.
  - Italic needs a forward lean of at least 5.5° that scores at least 1.12 times its mirror.
  - The slant is measured on how much of each pixel is ink, not on the thin core.
- **Baseline and size.**
  - The translation stands on the old text's measured baseline, not on its box's top. Accents made the box taller and lifted the text.
  - Its starting size comes from the measured x-height or cap height (whichever the letters mostly reach), checked against the old text's width. When the two disagree by more than a quarter, the height is not used; a crossbar taken for the letters' tops is one cause.
- **Font: not changed.** The translation is still set in Segoe UI. Choosing a common Windows font per page from the text's x-height and widths was built and tried, then removed. Anti-aliased x-heights differ by less than the fonts do: in the synthetic checks an Arial page was taken for Tahoma and a Segoe UI page for Tahoma. A wrong font looks worse than a consistent one. Telling fonts apart reliably would need a font classifier, which is outside this spec's limits.

**Deviations from the spec's wording:**
- The colour uses the core's strongest quarter after a tint filter, rather than a single median.
- Stroke polarity depends on light or dark text, as above.
- There is no per-page font.
- One M4 check changed. `Release360M4Checks` "a longer translation … made smaller (within 70 %)" now bounds the size by the 20 px the text was drawn at. The old bound came from the ink height and sat below the true size, so the more exact Stage F size was outside it.

**Result** (offline provider, Icelandic → English, Keep on). "Before" is the Stage A baseline run; Stages B–E did not change the style code.

| Metric | 01 before → after | 02 before → after | Target |
|---|---|---|---|
| Bold pieces added (regular set bold) | 21 → **1** | 0 → 0 | ≤ 1 |
| Bold pieces lost | 1 of 7 → **0** | 1 of 8 → **0** | ≤ 1 |
| Italic pieces lost | – (none) | 6 of 6 → **0** | ≥ 5 of 6 kept |
| CER, preserve and repaint metrics | unchanged from Stage E | unchanged from Stage E | |

- The one bold piece added on 01 is the place line on card 7 (region `card7-place`), which is heavier than the other place lines on the page.

**Checks (`Release360QualityChecks.StageF`, 17 checks).** Results on the Stage E code are in brackets:
- ClearType-drawn text keeps its colour within ΔE2000 6:
  - Grey-blue on white: 0.0 [13.1, fails].
  - Light grey on dark: 0.0 [13.1, fails].
  - Brick red on cream: 0.0 [5.2, passes].
- Italic text at 13, 16 and 22 px is set in italic [all three fail]. Upright text at the same sizes stays upright [passes].
- Bold is told from regular on a light-on-dark page and on a dark-on-white page of six pieces [both pass on synthetic pages; the over-detection showed on fixture 01's real pixels].
- The translation stands within 1 px of the old baseline at the old size (37.4 for 37.6; 19.8 px for 20) [32.4 for 37.6, fails].
- Pages set in Tahoma, Georgia, Verdana, Arial and Segoe UI are all translated in Segoe UI, never a wrong font [pass; the removed per-page font picked Tahoma for the Arial and Segoe UI pages].

## Stage G: Integration and before/after

### What was added

- **Synthetic pages** (`Checks/GrabTranslateSynthetic.cs`, `--translate-synthetic <folder>`): a light page and a dark page drawn
  with WPF in Segoe UI, so the truth is exact. Each has a dark menu bar with "|" separators, a blue button with bold white
  text, a search icon beside its label, a bold title, an italic line, regular and coloured text, a bold red line, a photo
  with a caption, and a price and a date that must be kept. The truth files use the same format as the owner's fixtures.
- **Stage G checks** (`Release360QualityChecks.StageG`, 20 checks): the whole pipeline (`--translate-diagnose`) on both
  synthetic pages (echo provider) and on the owner's two fixtures (offline provider; reported as NOT RUN when
  `.models-dev/handtest/quality` is absent). Synthetic pages are held to the synthetic targets. The fixtures are held
  to what was measured when Stage G was finished, so a later change cannot make them worse unnoticed.

### Faults the synthetic pages found, and fixed

1. **An icon read as a word of its own.** The magnifier before "Leita að vörum" was read as a separate "Q" (or "Q.") and
   joined to the label, so 231 px of the icon were painted over. Stage C only cut a ring icon stuck to the front of a
   word. Now a lone ring-shaped glyph before a word is judged with that word by the same shape test (`Reconstruction.LoneRing`), and
   dropped when it is an icon.
2. **A button on a dark header missed.** The look-again pass (Stage B) found the area but read it at confidence 37
   ("G?tr?aug?singu"): the background was taken from the ring round the crop (the dark header), so the whole blue button
   counted as ink. Now, when most of an area is one colour far from the colour round it (a filled button), that colour is
   the background and only the inside of the fill is read (`OcrPreprocess.Filled`). The button is then read at
   confidence 94.

Neither fix changes plain OCR. The owner's fixtures measure exactly as at Stage F after both fixes.

### Before (Stage A baseline) and after (Stage G), offline provider

| Measure | Target | 01 before | 01 after | 02 before | 02 after | Synthetic (light / dark) |
|---|---|---|---|---|---|---|
| CER | ≤ 0.03 / 0.02; synthetic ≤ 0.01 | 0.1153 | **0.0418** | 0.0351 | **0.0234** | 0 / 0 |
| WER | ≤ 0.10 / 0.08 | 0.3455 | **0.1727** | 0.2424 | **0.1515** | 0 / 0 |
| Region recall | ≥ 0.98 / 1 | 0.9643 | 0.9821 | 1 | 1 | 1 / 1 |
| Piece precision | ≥ 0.95 | 0.8226 | 1 | 1 | 1 | 1 / 1 |
| Merged pieces / split regions | 0 / 0 | 3 / 1 | 0 / 0 | 0 / 0 | 0 / 0 | 0 / 0 |
| Untranslated regions | ≤ 1 / 0 | 5 | 0 | 0 | 0 | 0 / 0 |
| Kept regions repainted | 0 / 0 | 19 | **1** | 3 | 0 | 0 / 0 |
| Icon or photo regions changed | 0 | 5 | 0 | 1 | 0 | 0 / 0 |
| Pixels changed outside masks | 0 | 0 | 0 | 0 | 0 | 0 / 0 |
| Pixels changed outside translate regions | — | 16526 | 402 | 1429 | 0 | 0 / 0 |
| Italic lost | 02: ≤ 1 of 6 | — | — | 6 of 6 | 0 of 6 | 0 of 1 / 0 of 1 |
| Bold lost / added | ≤ 1 / ≤ 1 | 1 / 21 | 0 / 1 | 1 / 0 | 0 / 0 | 0 / 0 |
| OCR time (ms) | ≤ 4500 | 2057 | 2402 | 1282 | 1576 | about 800 |
| Pieces + reconstruction (ms) | ≤ 1000 | 169 | 301 | 95 | 231 | about 90 |
| Peak working set (MB) | extra ≤ +150 | 521 | 502 | 468 | 464 | 171 |

### Targets not met

- **Fixture 01 CER 0.0418 and WER 0.1727** (targets 0.03 and 0.10), and **fixture 02 CER 0.0234 and WER 0.1515**
  (targets 0.02 and 0.08). CER and WER are measured on the raw OCR text of each region. About half of what remains is
  separators and icons read as characters next to the words ("= Selja", "| |eita", "Farartæki -", "QLeita"); the pieces
  stage (Stage C, and the icon fix above) leaves most of these out of what is translated and repainted, but they still count
  against OCR. The rest are Tesseract misreading small letters ("Iðnaður" as "lönaður", "&" as "8.", "með" as
  "med", "aukahl." as "aukabhl."). None of the preparations tried in Stage B fixed these without making other text worse,
  and a different recognition model is outside the spec.
- **Fixture 01: one kept region repainted.** The place name "Álftanesi" (card 8) is not recognised as a name, so it is
  translated and its 402 px are repainted. No rule recognises it without website-specific rules or a list of place names.
- **Peak memory** is measured as the whole process's peak, not the extra over plain OCR. It is no higher than
  at Stage A.

### Deviation from the plan

- **Translated text is always drawn in Segoe UI** (Stage F). Choosing a font for each page from the picture misidentified
  pages too often (an Arial page and a Segoe UI page were both read as Tahoma). A reliable font classifier would need a model or
  a large dependency, which the spec rules out. **Approved by the owner, 30 November 2026.**

### Tests

`--release-360-only`: 322 passed (20 of them Stage G). Full suite: 2387 passed, 0 failed, both fixtures run. The first full run
stopped at the 90 s watchdog during fixture 01: earlier checks leave a window's synchronisation context on the main thread,
and the offline translation's async work waited on it. Stage G now runs the diagnostic without a synchronisation context.
