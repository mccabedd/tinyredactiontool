# Third-party components

TinyRedactionTool 3.0 by David McCabe (mccabedd), https://github.com/mccabedd/tinyredactiontool, is licensed under GPL-2.0-or-later (see LICENSE). It is a C# rewrite of TinyRedactionTool v2.5.1, whose source is kept in `history/v2.5.1`. The TRT icon comes from v2.5.1. Notices inherited from v2.5.1 are in docs/BASELINE-THIRD-PARTY.md.

The released `TinyRedactionTool-3.0.0.exe` contains the components below. The source repository does not contain their binaries; `Bootstrap-Dev.ps1` fetches the exact pinned versions and checks their hashes.

## Microsoft .NET (not included)

TRT 3.0 needs the **.NET 10 Desktop Runtime** (Windows x64), which the user installs from Microsoft. It is not bundled. Builds use the .NET SDK 10.0.403, pinned with its SHA-512 in dependencies/dotnet-sdk-pin.json.

## VideoLAN: LibVLCSharp and libVLC (video preview playback)

| Component | Version | Licence | SHA-256 of the package |
|---|---|---|---|
| LibVLCSharp | 3.10.2 | LGPL-2.1-or-later | A7473E6D7C3595C74D3FB42BB0791053224D07B797ADCEE8C16F00E6F99BB8F9 |
| VideoLAN.LibVLC.Windows (libVLC 3.0.24) | 3.0.24 | LGPL-2.1-or-later (core); some plugins GPL-2.0-or-later | 3DA3F37EE2B2B10E5C788D830A3B513658C36521EA1B0F966ED86EB69F41EF3C |

- Packages: https://www.nuget.org/packages/LibVLCSharp/3.10.2 and https://www.nuget.org/packages/VideoLAN.LibVLC.Windows/3.0.24
- Source: https://code.videolan.org/videolan/LibVLCSharp (commit 3082c09ca955131c705fc4767fde03e9c4a14999) and https://code.videolan.org/videolan/vlc (tag 3.0.24); release source archives at https://download.videolan.org/pub/videolan/vlc/3.0.24/
- TRT ships a subset of 224 libVLC files (listed with hashes in dependencies/native-manifest.json; the 99 left out are in dependencies/excluded-native-modules.txt). TRT checks every file's hash before loading it. The files are unmodified.

## FFmpeg and FFprobe (inspection, frames and export)

| Binary | SHA-256 |
|---|---|
| ffmpeg.exe | 643D9CFE006D0F72763B7A46B66AC23067B6A8BF4C113044781C11E862C34AFC |
| ffprobe.exe | 84F5DEDA1C8D648A588AEE7BAD7148EE0DA02569C39A7C1B41048729BE9763F2 |

These are the same custom FFmpeg/FFprobe builds as TinyRedactionTool v2.5.1 (unchanged, same hashes). The build includes GPL-enabled components, so the binaries are distributed under the GPL. Their build configuration and notices are in `history/v2.5.1` (the v2.5.1 packaging and docs/BASELINE-THIRD-PARTY.md). TRT uses only these exact files: it checks their hashes and never falls back to another FFmpeg.

## Tesseract OCR, Leptonica and tessdata_fast (3.6.0: text recognition)

From 3.6.0, the released `.exe` is distributed under **GPL-3.0-or-later** (owner's decision, 29 November 2026), because it contains Apache-2.0 components, and Apache-2.0 is compatible with GPL-3.0 but not with GPL-2.0 alone. TRT's own source code stays GPL-2.0-or-later, which permits this.

| Component | Version | Licence | SHA-256 |
|---|---|---|---|
| Tesseract (.NET wrapper by Charles Weld, NuGet package) | 5.2.0 | Apache-2.0 | 202D82FC7C7D8384DF7DA57206D5E1F456CCDABD648C46E67CDFAA3A911D4795 (package) |
| Tesseract OCR engine (`tesseract50.dll`, in that package) | 5.0.0 | Apache-2.0 | see dependencies/ocr-manifest.json |
| Leptonica (`leptonica-1.82.0.dll`, in that package) | 1.82.0 | Leptonica licence (BSD 2-clause style) | see dependencies/ocr-manifest.json |
| Built into the Leptonica DLL: zlib 1.2.13, libpng 1.6.37, libjpeg-turbo 2.1.4, libtiff 4.4.0 (with GIF and WebP readers) | | zlib; libpng; IJG, BSD-3-Clause and zlib; libtiff (all permissive) | |
| tessdata_fast language data: chi_sim chi_tra dan deu eng fin fra isl ita jpn nld nor pol por rus spa swe | commit 87416418657359cb625c412a48b6e1d6d41c29bd | Apache-2.0 | each pinned in dependencies/ocr-pins.json |
| Microsoft Visual C++ runtime (`vcruntime140.dll`, `vcruntime140_1.dll`, `msvcp140.dll`), app-local | 14.44.35211.0 | Microsoft Visual Studio redistributable code | each pinned in dependencies/ocr-pins.json |

- Package: https://www.nuget.org/packages/Tesseract/5.2.0 (source https://github.com/charlesw/tesseract). Engine source: https://github.com/tesseract-ocr/tesseract; Leptonica: http://www.leptonica.org/ and https://github.com/DanBloomberg/leptonica. Language data: https://github.com/tesseract-ocr/tessdata_fast.
- The Visual C++ runtime files come from the Visual Studio 2022 redistributable folder (`VC/Redist/MSVC/14.44.35112/x64/Microsoft.VC143.CRT`) and are unmodified.
- `Stage-Ocr.ps1` checks every input against its pinned hash and stages the files; TRT checks every engine and language file against `ocr-manifest.json` before it loads any of them, and only when text recognition is first used. TRT passes the engine pixels it already holds, never a file, so the image readers built into Leptonica are not used on untrusted files.
- The full licence texts travel with the program in its `licenses` folder (and in this repository's `licenses/`): GPL-3.0 (https://www.gnu.org/licenses/gpl-3.0.txt), Apache-2.0 (https://www.apache.org/licenses/LICENSE-2.0.txt), Leptonica (leptonica-license.txt at tag 1.82.0), zlib (LICENSE at v1.2.13), libpng (LICENSE at v1.6.37), libjpeg-turbo (LICENSE.md and README.ijg at 2.1.4), libtiff (COPYRIGHT at v4.4.0).
- 3.6.1: `Desktop/Ocr/LanguageProfiles.txt` (built into the program) holds letter-sequence counts derived from the word lists inside the Latin-script tessdata_fast packs above (Apache-2.0). It is generated by `tools/langprofile_build.py` and contains no word lists, only counts of 3- and 4-letter sequences. Automatic OCR uses it to tell Latin-script languages apart. No other text is used.
- Tesseract's network code is only its ScrollView debugging viewer, which is off unless a debugging setting turns it on; TRT never does.

## OPUS-MT translation models (3.6.0: optional, downloaded, not included)

Offline translation uses OPUS-MT models by the Language Technology Research Group at the University of Helsinki (Helsinki-NLP), Apache License 2.0 (`licenses/Apache-2.0.txt`). They are not in the .exe: the user installs each one in Settings > Components, from huggingface.co/Helsinki-NLP, pinned to a commit and checked against the SHA-256 hashes in `dependencies/translation-catalog.json` (made by `tools/Make-TranslationCatalog.py`). TRT runs them with its own C# code (no ONNX, Python or GPU). Only models whose Hugging Face card states Apache-2.0 are listed.

## Tracking

The appearance matcher is TRT's own implementation of standard zero-mean normalised correlation with a local scale and position search. It does not link or ship OpenCV or any model.

## Building from source

1. Run `Bootstrap-Dev.ps1`. It downloads only the pinned .NET SDK and packages, checks their hashes and stages the libVLC files. For 3.6.0, also put the pinned OCR inputs listed in dependencies/ocr-pins.json in `dependencies/` and run `Stage-Ocr.ps1`.
2. Put the two approved FFmpeg binaries (the hashes above) in `tools/`.
3. Run `Build-Dev.ps1` to build offline and run the checks, then `Package-Standalone.ps1` for the single .exe.
