# TinyRedactionTool 3.6

A lightweight Windows tool for redacting and editing sensitive areas in videos and images using black box, blur or pixelation. It supports multiple selection shapes, frame-range redactions, broad media input support, OCR and translation, and a standalone single-EXE build with an embedded custom FFmpeg.

## Privacy and network use

Redacting, editing, capturing, saving and OCR (reading text) all happen on your computer. TRT has no telemetry, never uploads your pictures, videos or files, and doesn't keep a list of the files you open.

TRT connects to the internet only for these:

- **Online translation (on by default for new users).** From 3.6.0, OCR starts on **Translate Text**, and translation starts with **Google Translate** and *Allow Translation Services on the Internet* ticked. The text OCR reads is sent to Google when you confirm a translation, without a preview unless you tick *Show Me the Text Before It Is Translated*. Only the text is sent, never the picture, and text under or beside a redaction is never sent. To keep everything on your computer, choose **Copy Text** under the OCR selection, untick *Allow Translation Services on the Internet*, or choose *Offline (On This PC)* in *Settings › Translation*. Other services (Google Cloud Translation, LibreTranslate, an OpenAI-compatible server) are used only if you choose them.
- **Translation models**, downloaded from Hugging Face only when you install one in *Settings › Components*.
- **Check for Updates** in the About box (GitHub only; the download is checked before it is used).

Organisations can turn off translation, online translation, OCR and model downloads with a managed policy.

![The TRT editor with a photo of three people in a car: one face is pixelated, one person's eyes are covered by a black box, and one face is blurred, each labelled in red](docs/help/images/editor1.png)

> **For anything that must not be read, use the black (coloured) box.** Blur and Pixelate hide appearance but are not guaranteed removal.

## Download

Get **TinyRedactionTool-3.6.6.exe** from the [latest release](https://github.com/mccabedd/tinyredactiontool/releases/latest) and run it. It needs no installing.

- TRT 3.6 needs Microsoft's free **[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)** (Windows x64). If it is missing, Windows says so when TRT starts and offers to open the download page.
- The file is not signed, so Windows SmartScreen may warn the first time. Check the download against `SHA256SUMS-v3.6.6.txt` in the release.
- TRT v2.5.1 (the previous, self-contained version) is still available from its own release, and its source is in [history/v2.5.1](history/v2.5.1).

## What it does

- **Redact** pictures and videos with rectangles, ovals and polygons, filled with a solid colour, blur or pixels (Default or Aggressive). Move, resize and turn them with the mouse, or nudge them with the arrow keys.
- **Videos:** track a moving subject frame by frame, or keep a box in place for a range of frames; trim, crop, append and capture frames, and choose the frames each note starts and ends on. The timeline shows every redaction and note. Sound is removed unless you choose to keep it.
- **Annotate** with text, outlines, ellipses, lines and arrows, polylines and a pen. Add, paste or create images.
- **Tabs:** every screenshot, recording and file opens in its own tab. Select an area in one tab, copy it, and paste it into another; Save All Tabs and Close All Tabs.
- **Layers:** move redactions and notes up or down, duplicate them, or flatten them into the picture.
- **Capture** the screen: region, freehand, window or object, full screen, scrolling windows (long web pages), screen recordings and a screen ruler. A Capture Delay of 3, 5 or 10 seconds lets you open a menu or tooltip before the screenshot is taken. A small capture bar and a notification-area icon keep it at hand.
- **Crop, resize, rotate and flip**; zoom, full screen, slideshow, folder navigation bar; animated GIFs play and export animated.
- **Save As** PNG, JPG, GIF and WebP pictures and MP4, MOV, M4V, AVI, MKV and WebM videos. Every file is checked after writing (streams, frames, timing and the redacted pixels) before it is kept. Hidden details such as GPS position are not copied. Suggested names say what the file holds (for example `20261123_140506_REDACTED.png`).
- **Save** (Ctrl+S) saves to the same file again: the one you opened or last saved with Save As. Saving over the opened file asks the first time. **Save Project** keeps the work editable, with a copy of a screenshot beside it.
- **OCR and translation:** read the text in part of the screen, a picture or a paused video; copy it, translate it as text, or translate the picture itself with the translation written in place of the old text (see Privacy and network use above).
- **Privacy:** screenshots and working copies live in a private temporary folder and are overwritten and deleted when closed, on quit, or on demand with *File › Remove History*.
- Light and Dark themes, a configurable toolbar and capture bar, keyboard shortcuts and a full **Help manual** (Help › Help, or F1).

## Help

The illustrated manual is [docs/help/TRT-Help.html](docs/help/TRT-Help.html). TRT ships with it and opens it from **Help › Help** (F1).

## Building from source

Windows x64 and Windows PowerShell 5.1 are needed. Nothing is installed machine-wide. Use a short folder path (for example `C:\src\trt`): the .NET SDK has deep folders, and Windows refuses paths over 260 characters.

1. `Bootstrap-Dev.ps1` downloads only the pinned .NET SDK and packages and checks their hashes.
2. Put the approved FFmpeg and FFprobe binaries (hashes in [THIRD-PARTY.md](THIRD-PARTY.md)) in `tools/`.
3. `Build-Dev.ps1` builds offline and runs the checks (2,619 for 3.6.6).
4. `Package-Standalone.ps1` makes the single `.exe` in `standalone/<version>/`.

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for how it fits together.

## Licence

The source code is GPL-2.0-or-later. From 3.6.0 the released `.exe` is distributed under GPL-3.0-or-later, because it bundles the Apache-2.0 Tesseract OCR engine and language data. See [LICENSE](LICENSE) and [THIRD-PARTY.md](THIRD-PARTY.md) for the bundled components (libVLC, FFmpeg, Tesseract, Leptonica).


## Project status and support

TinyRedactionTool was created and security-reviewed with AI assistance.

TinyRedactionTool’s own source code was written for this project and does not copy source code from other applications. It uses third-party components under their own licences (FFmpeg, libVLC, LibVLCSharp, Tesseract, Leptonica and .NET); see THIRD-PARTY.md. TRT draws its own icons and artwork.

The repository and release files are provided **as is**.

Issues and pull requests are not actively monitored, and individual troubleshooting/support cannot be guaranteed.

Forks and adaptations are welcome. If you reuse the project, please retain attribution or otherwise acknowledge the original project.

## Acknowledgements:

FastStone and their amazing FSCapture tool for the inspiration.

