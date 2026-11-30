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
