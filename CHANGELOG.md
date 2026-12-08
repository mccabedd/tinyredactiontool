# Changelog

## 3.6.6 (December 2026)
- **Timed capture.** A new Capture Delay button (a clock) on the capture bar delays a screenshot by 3, 5 or 10 seconds, so you can open a menu, a tooltip, a drop-down or a hover preview first. The button shows the delay ("3s", "5s", "10s"); click it to choose, and No Delay turns it off. When the time is up TRT takes the picture straight away, before showing anything, so what you opened is still in it. It works with Rectangle, Freehand, Active Window, Window or Object and Full Screen. Scrolling capture is not delayed (it starts at once and says so).
- Press Esc to cancel the countdown, or choose Cancel Timed Capture in the notification-area menu. Locking Windows, sleep, a change of screens, opening the capture bar or the editor, and quitting TRT also cancel it. Nothing is captured when it is cancelled.
- **Settings › Capture Bar** has a new Default Capture Delay (No Delay to begin with) and lists Capture Delay (Timer) among the bar's buttons, ticked. The delay chosen on the bar lasts until TRT quits; the next start uses the default again. A timer taken off the bar means no delay. The Delay Before Capture setting on the Capture page has moved here; a saved delay of 1 or 2 seconds becomes 3.
- Video recording, GIFs, opening files, editing and saving are unchanged.

## 3.6.5 (December 2026)
- A part of a picture copied in one tab and pasted into another tab is shown again. Since 3.6.3 the pasted item was see-through, so only its box appeared. The same applied to pasting a copy as a new picture and to New Image from the clipboard. Copying into other programs is unchanged, and the 3.6.3 memory correction is kept.

## 3.6.4 (December 2026)
- Copying a picture with annotations, exporting, and showing translations no longer leave a few Windows handles behind in TRT each time (11 per use, until TRT was closed). Nothing else changes: pictures, pastes and first-start settings are the same as in 3.6.3.

## 3.6.3 (December 2026)
- Taking screenshots no longer makes TRT use more and more memory. Each screenshot copied to the clipboard used to leave a copy of the picture (and one Windows graphics object) in TRT until it was closed. Pasting into other programs is unchanged. First-start settings are unchanged from 3.6.2.

## 3.6.2 (December 2026)
- New first-start settings (the owner's latest "TRT Default Settings.json"): Select has its own toolbar group after Trim and Append, Slideshow and Nav Bar join the zoom and view group, the red capture tab is 30 pixels wide, and OCR starts on Translate Picture. Existing settings are not changed.
- Closing an unsaved screenshot, recording or edited file asks "Save Changes to "{name}" before closing?", with [Cancel] at the left and [Yes] [No] at the right. Yes (the default) saves first and closes only once it is saved; No closes without saving; Cancel keeps it open. {name} is the file name, or "image" or "video" when there is none yet.
- The profile button is now called Redaction Profile (it was Safe Profile).
- New toolbar icons for Line or Arrow and the eyedropper.

## 3.6.1 (December 2026)
- Corrections to OCR and Grab & Translate; first-start settings are unchanged from 3.6.0.
- Saving, copying and exporting are refused when Windows drew nothing (a locked or disconnected session), instead of producing a blank picture.
- Numbers, dates, codes, addresses and identifiers such as A4, H264 or USB3 come out of a translation exactly as they went in; a translation that changes one is not used, and a number OCR could not read for certain is left as it was.
- Chart bars, icons and tick boxes read as letters are no longer painted out.
- Automatic OCR tells the script (Latin, Cyrillic, Greek, Chinese and so on) before choosing a language, so pages in other scripts are read with the right pack.
- Translated text keeps a clearance from nearby lines and edges that grows with the size of the text, and Chinese, Japanese and Korean translations are drawn with a font that has their characters.
- OCR reads light text on dark backgrounds (dark-mode programs) much more accurately.
- Offline translation of a whole picture is about twice as fast.
- A translation service that fails in an unexpected way now gives the usual "nothing was translated" message, without showing its reply.
- Help: the privacy notes now describe what is sent online and when (from the 3.6.0 README correction).

## 3.6.0 (November 2026)
- **OCR.** A new OCR button on the capture bar and the editor's toolbar reads the text in part of the screen, or in part of a picture or paused video as you see it (with your redactions, notes and crop). Drag round the text, or click two corners, check the language and click Confirm OCR. The text opens in a new tab as editable text on a white picture, and is copied to the clipboard unless you turn that off. Words TRT was unsure of are shaded. Seventeen languages are built in, Icelandic included; nothing is sent anywhere.
- **Translation.** Text can be translated on this PC (downloadable Icelandic, English and other language models, checked against fixed hashes) or with Google (the default), Google Cloud, LibreTranslate or an OpenAI-compatible server while Allow Translation Services on the Internet is ticked. You see the text before it is sent, and only the text is ever sent, never the picture. Keys are kept encrypted for your Windows account. New Settings tabs: OCR, Translation and Components.
- **Grab & Translate.** The Grab and Translate button on the capture bar (Translate on the editor's toolbar, next to OCR) reads the text in a selection, translates it and opens a new tab with the same picture where the old letters are painted out with the colour round them and the translation is written in their place as text you can edit. Everything else in the picture stays exactly as it was. Text TRT can't safely replace (on a photo, touching a border, next to a redaction, or too long to fit) is left as it was and outlined on screen. Edit › Layers › Flatten Translation makes the text part of the picture. Results are best on screenshots of programs and web pages.
- A redaction is never undone by OCR or translation: text under or beside one is never read out, sent, copied or repainted.
- Organisations can turn off OCR, translation, online translation, automatic copying of OCR text and model downloads (managed policy schema 2).
- The released program is distributed under GPL-3.0-or-later because it now includes the Apache-2.0 Tesseract OCR engine; licence texts are in the `licenses` folder.
- Fixed in candidate 2: with OCR on Automatic and Windows in English, an Icelandic web page was read with the English pack only, and Translate then said the text was "already in English". TRT now tells the language from the words it reads: Automatic OCR reads again with the languages the words point to, and Translate takes the language of the text from them.
- Fixed in candidate 3: on a web form, translations overlapped the drop-downs beside them and some text was left untranslated. A box's edge and a drop-down's arrow now end a piece of text, icons read as letters are left alone, accents above the words are painted out, and a translation longer than the original runs on into the empty space beside it (never over other text or another translation) before it is made smaller. The size of the new text now follows the old text's width, and bold is told from the strokes.
- Candidate 3, at the owner's request: translation now starts with Google Translate (Free, Unofficial) and Allow Translation Services on the Internet ticked, from Automatic to English, with Show Me the Text Before It Is Translated and copying on. Untick the box, or choose Offline, to keep text on this PC; managed policy can still turn online translation off.
- Candidate 3: the capture bar's Translate button is now called Grab and Translate.
- Candidate 5, at the owner's request: **one OCR button** on the capture bar and the editor's toolbar (its icon now holds the translate sign). Under the selection choose Copy Text, Translate Text (the translation as editable text in a new tab) or Translate Picture (what Grab and Translate did). The last choice is remembered and Enter repeats it; when translation is turned off by policy only Copy Text is offered. The separate Grab and Translate and Translate buttons are gone (saved toolbars drop them).
- Candidate 5: **Compare** on a Grab and Translate result shows the untouched original on the left, read only, beside the translation, zooming and scrolling together (toolbar button and View menu, only on such tabs). The original is kept with the tab, and Save Project keeps a checked copy beside the project (`<name>_ORIGINAL.png`); a project with one needs TRT 3.6.0 or later.
- Candidate 5: **the mouse wheel** now scrolls up and down everywhere, pictures and videos alike; Shift+wheel scrolls sideways and Ctrl+wheel zooms at the pointer (before, the wheel zoomed). The slideshow keeps its own wheel.
- Candidate 5, at the owner's request: Show Me the Text Before It Is Translated is now **off** by default (tick it in Settings › Translation to check the text before it is sent). Settings saved by an earlier candidate keep their own choice.
- Candidate 6, at the owner's request: the translation services are called **Google Translate** and **Google Cloud Translation (API Key)** (Help still explains that the free Google address needs no key and may be limited or changed by Google).
- Candidate 6, at the owner's request: Show Me the Text Before It Is Translated is **off** for everyone once, including settings an earlier candidate saved with it on (it is now saved under a new name); tick it again in Settings › Translation if you want it.
- Candidate 6, at the owner's request: **Translate Text** is laid out as Copy Text: the same lines, separators such as | kept, and a blank line only between blocks (before, every piece was on its own line).
- Candidate 6, at the owner's request: **Compare** goes round three views: side by side, then the original above the translation, then the translation alone.
- Candidate 6, at the owner's request: **OCR and Compare** sit together after Nav Bar on the editor's toolbar. A toolbar saved by an earlier candidate with OCR still just before Crop has it moved there once.
- Fixed in candidate 6: a screenshot (Ctrl+Print Screen) taken while an OCR or Translate result tab was open went onto that tab; it now opens in a new tab. A picture made with File › New still takes screenshots, as since 0.26.1.
- At the owner's request (his exported settings), a first start now has: Slideshow and Nav Bar in a group of their own, **OCR and Compare at the start of the right-hand side** of the editor's toolbar, Save Project hidden (File › Save Project… is still there), the navigation bar hidden in the editor, a 60-pixel red tab, and OCR starting on **Translate Text** (it sends the text read to the translation service; choose Copy Text to keep it on this PC). Settings already saved are not changed.
- Fixed in candidate 5: after an update, TRT could start with default settings. Settings saved beside a copy that ran from a temporary folder are now moved to the right place once (never replacing settings already there), and an unknown value in settings.json no longer throws the whole file away.

## 3.5.3 (November 2026)
- **Scrolling capture, rebuilt.** Every join is checked before it is added, so a long page comes out with no repeated or missing rows. The old limits (120 scrolls, 20,000 pixels) are gone: the picture can be as tall as the memory free allows (60,000 pixels at most), and reaching the limit is always said, never a silent cut.
- TRT scrolls the window the way that works for it: the window's own scrolling (UI Automation), its scroll bar, the mouse wheel, or the arrow keys (only when that window has the keyboard and no text box is being typed in). It waits for each scroll to come to rest instead of a fixed pause, so it is quicker on fast windows and still waits for smooth scrolling and late pictures. A spinner, a blinking caret or a floating button does not upset the join.
- Rows that look alike (a table of identical lines, a long blank stretch) are joined only when the window reports how far it scrolled; otherwise the capture stops instead of guessing.
- Animated pictures and videos on a web page do not stop the capture: the part that changes by itself is left out when screens are joined.
- A header or footer that stays put while the page scrolls appears once. The last, partial scroll is added once.
- **It says how it ended**: reached the end (confirmed by the window), stopped where the page stopped moving (the end not confirmed), could not scroll, could not join safely, size limit, stopped, or the window was closed, moved or resized.
- **Keep, Continue Manually or Discard.** When a capture stops early (Esc, a join it could not check, the size limit), TRT asks what to do with what it has. Continue Manually carries on from the last checked join while you scroll; it is greyed out, with the reason, when the window has gone or the picture is at its limit. Keep is the default.
- **Capture Scrolling Window by Hand** (Capture menu and notification-area menu): you scroll, TRT joins. Scrolling up or too far at once is pointed out.
- Esc stops at once and lets go of the window; the pointer is put back. A scrolling capture writes no files.

## 3.5.2 (November 2026)
- **Fill and stroke in the redaction window.** Two overlapping squares, as in a drawing program: the fill (Solid, Blur or Pixelate) and an optional stroke round the edge, with its own colour, width (1 to 20 pixels) and every existing line style. Click a square to bring it to the front, double-click it to choose its colour. The stroke is drawn outside the fill and never thins it; it is part of the redaction (moved, deleted, undone, saved and exported with it, in the same order and on the same frames).
- **None.** Taking away the stroke gives a plain redaction as before. Taking away the fill turns the shape into an outline: a note drawn on top, **not a redaction** (it hides nothing and is never counted as one). A polygon becomes a closed outline. A shape always keeps a fill or a stroke. A video redaction that is tracked or has keyframes keeps its fill (an outline stays in one place); a still box on a video becomes an outline over the same time.
- **Swap (⇄)** trades the fill and stroke colours, as one Undo step. Blur and Pixelate have no colour, so Swap is off for them (its tooltip says why) and never turns them into Solid.
- **Two profiles (◐) for new shapes.** Safe: black solid fill, no stroke. Annotation: no fill, red 4-pixel stroke. Each remembers its own changes in settings.json. TRT always starts in Safe with a black fill and no stroke; switching also restyles the shape you have just drawn while it is still selected and not yet applied (one Undo step), but never changes applied shapes. The toolbar's Solid, Blur and Pixelate tools work as before.
- The redaction window's **Redact** button is now **Apply**.
- **Crop** starts with the whole picture selected, with eight handles; drag them in to the area to keep. Confirm Crop is off until the box changes, and Esc cancels.
- **Rectangular region** screenshots: drag as before, or click one corner and then the opposite one. A double click, a tiny movement or a box with no size captures nothing; Esc or switching away cancels.
- Organisations that turn off Blur and Pixelate (DisableVisualObscuration) keep them off in the new controls too: a saved Blur or Pixelate profile gives Solid, and an outline can only be filled with Solid.
- Projects: a redaction's stroke is saved only when it has one, so older projects open unchanged and projects without strokes are saved exactly as before (the project format version stays 1). An outline is an ordinary annotation (a closed polygon outline adds `"Closed": true`).

## 3.5.1 (November 2026)
- **Check for Updates now installs the update itself**: TRT closes, puts the new version in place of the old one (same name and folder, so shortcuts keep working) and opens again as the new version. In 3.4.0 and 3.5.0 the packaged TRT wrongly decided it couldn't replace itself, so it only downloaded the new version into a temporary folder and left the rest to you. (Those two versions still behave that way once more: the update to 3.5.1 has to be put in place by hand; after that, updates install themselves.)
- After an update, the new version deletes the previous one (`.old`) and the download, as notepad.md does.

## 3.5.0 (November 2026)
- **Tabs.** Every screenshot, recording and opened file (File › Open Media, Open Project, File Explorer, drag and drop) gets its own tab along the top of the picture; an empty tab takes the next one. Each tab keeps its own redactions, notes, Undo and zoom. **+** (Ctrl+T) adds an empty tab; a tab's **✕** (Ctrl+W, or a middle click) closes it, asking first when it is unsaved; Ctrl+Tab and Ctrl+Shift+Tab (or Ctrl+Page Down / Page Up) go to the next and previous tab. A frame chosen for Edit in Capture Frame opens in a new tab.
- **Copy part of one tab into another.** With Select, the dashed box you drag round an area stays marked; Copy (Ctrl+C) then copies just that area, as it would be saved (redactions and notes included). Paste (Ctrl+V) puts it into another tab: in an empty tab it becomes the picture, on a picture it goes on top as an item to move and size (as Paste onto Image), and with a video open it goes to a new tab.
- **File › Save All Tabs** saves each tab with unsaved work in turn (stopping at, and showing, a tab whose Save As is cancelled). **File › Close All Tabs** closes them all, asking about each unsaved one; the editor stays open with one empty tab. Closing the editor window closes every tab the same way.
- **The unsaved screenshot questions** put one sentence on each line, with [Cancel] at the left and [No] [Yes] at the right (Yes is the default), in a narrower box: "This screenshot has not been saved. / Any changes will be lost. / Continue?" and "Discard and open the new screenshot instead? / The current screenshot has not been saved. / Any changes will be lost." No keeps it (when closing several tabs, it goes on to the next; for a new screenshot, the new one opens in a tab of its own); Cancel stops.

## 3.4.0 (November 2026)
- **Check for Updates** in Help › About. TRT goes online only when you click it. It asks GitHub for the latest release, offers it only when it is newer, shows what's new and asks first. The download must be the size GitHub lists, match the SHA-256 GitHub publishes for it, and be a 64-bit TinyRedactionTool of that version; anything else is deleted. TRT talks only to GitHub over HTTPS and stops if it is sent anywhere else. It then closes (asking about unsaved work first) and starts again as the new version, keeping the old one beside it as `.old`. If TRT is kept open, or can't write to its own folder, nothing is replaced.
- File menu order: New Image, Open Media, Save, Save As, Open Project, Save Project, Add Image, File Info.

## 3.3.0 (November 2026)
Saving is simpler: three commands in the File menu and on the toolbar, each with its own icon and a place in Settings › Toolbar.
- **Save (Ctrl+S)** saves to the same file again: the file you opened, or the last file Save As wrote (named in the title bar). With nothing changed it does nothing. A screenshot, a new image or a project has no file yet, so Save opens Save As; so does a format TRT can't write. Saving over the file being edited explains first, once, that the edits become permanent and that Save Project keeps them editable (and, for a video, that its sound will go when Keep Primary Audio is off); the saved file then opens again.
- **Save As (Ctrl+Shift+S)** replaces Export: the same checked writing and replacing, to a new file, which then becomes the file Save writes to. Cancelled or failed, nothing changes (the previous file, the editing and any file it would have replaced). Untouched screenshots, recordings, new images and work that is only turned, resized, flipped or trimmed can now be saved too.
- **Save Project** keeps the work editable. A project whose picture or video is in TRT's temporary folder (a screenshot, say) gets a checked copy beside it (`<project>_MEDIA.png`), so it opens again after TRT has wiped its temporary files.
- **Suggested names**: `yyyyMMdd_HHmmss_SUFFIX.ext`. REDACTED when the file has a Solid, Blur or Pixelate redaction (including one made part of the picture by Flatten Image or a Save); EDITED for notes or other edits without a redaction; otherwise SCREENGRAB, RECORDING, FRAME, COPY (an opened file or pasted picture) or IMAGE (a new image). Untouched screenshots, recordings and frames carry the time they were taken. A name already in the folder gets _2, _3 and so on. Projects: `yyyyMMdd_HHmmss.trtwpf.json`. The Original command (raw screenshots and recordings) suggests SCREENGRAB or RECORDING even after edits.
- **Save Media As** is gone (Original still saves a screenshot or recording exactly as captured). Ctrl+E is gone with Export.
- **Securely Delete Original** is its own command in the File menu, no longer an option of saving. It becomes available after Save As has written a copy, shows the exact file before asking, and keeps the organisation policy that can turn it off.
- The side panel's Export Options are now Save Options.

## 3.2.2 (November 2026)
- **File › Save (Ctrl+S)**: the redacted picture or video replaces the file you opened, under the same name. TRT writes the new file beside it and checks it first; only then does it replace the old one. The first Save of each file asks once ("Replace 01.png with the redacted version? The unredacted picture will be gone."). The saved file opens again with the redactions now part of it. Screenshots and New Image have no file yet, so Save works like Export there; formats TRT can't write (such as BMP or TIFF) still go through Export.
- **Export can replace an existing file**: when Windows asks whether to replace a file and you answer Yes, Export replaces it (after its checks). It never replaces the file open in TRT; that goes through Save.
- The window title shows the open file's name, for example "TinyRedactionTool 3.2.2 - 01.png".

## 3.2.1 (November 2026)
- Scrolling capture of a short scrolling area (between a fixed header and a large fixed box) captured only the first screen: each wheel turn moved the area almost its whole height, leaving too little to join. The first turn is now one notch, and each later turn is sized to move about 45 % of the area (tall web pages keep their usual speed).
- When a web page pane is picked, its own top (such as a title) is kept above the joined picture, with no side columns.
- Floating buttons that stay in one place while the page scrolls under them are no longer joined in on every screen; the page under them is taken from the next screen (a button that fades or shifts a shade counts too).
- A scroll of part of a notch that moves nothing is followed by a whole notch before TRT decides the end is reached.
- A join that doesn't line up no longer ends the capture: TRT waits for late-loading pictures and takes the screen again, then steps back and takes a smaller step, before stopping.
- Scrolling starts once Shift, Ctrl and Alt are let go (Shift + wheel scrolls sideways in a browser, Ctrl + wheel zooms).
- A last step that ends on part of a pixel still joins when one step size clearly wins, and a click in an empty part of a pane uses the rows that changed.
- A picked web pane keeps its full width (margins included) and the whole part that scrolls, including blank rows at its bottom, so the end of a short scrolling area is no longer cut off.

## 3.2.0 (November 2026)
- **Auto redaction colour**: an **Auto** tick box between Redaction Colour and the Eyedropper (redaction window and options bar). A Solid Fill redaction then takes the most common colour along its edge (black text on light blue is covered with light blue), again whenever it is moved, sized or turned. Choosing a colour turns it off. Settings › Editor decides whether it starts ticked (off to start).
- **Pictures open faster**: PNG, BMP and JPEG are read by Windows' own decoder instead of starting FFmpeg (phone photos still come out upright). Other formats still use FFmpeg.
- **New Image fix**: with "Put the Current Image on It", or when a picture pasted (or added) onto an empty New Image fills it, the picture becomes part of the new image, so it can be redacted and annotated, nothing stays stuck selected, and Save Media As saves what you see. Pasted pictures that aren't selected no longer catch the drawing tools (draw over them; Select moves them; Esc lets go of a selection).
- Menus in the order File, Edit, View, Redact, Draw, Video, Capture, Help. The drawing tools read Outline, Ellipse, Text, Line, Polyline, Pen on the toolbar and in the Draw menu.
- **Solid Fill, Blur Fill, Pixelate Fill** (toolbar, tooltips and Redact menu); Redact › Redaction Colour… and Eyedropper; the redaction window says Solid. Solid Fill has a paint-bucket icon; the Rectangle, Oval and Polygon redaction icons are filled in.
- Settings › Editor: the line width new outlines, ellipses, lines and arrows, polylines and pen strokes start with (now 4, was 6).
- The notification-area icon: a click opens the editor, a double-click shows the capture bar (Settings › Editor can swap them).
- Clear Redactions and Clear Annotations icons are as large as the others.
- TRT starts with the capture bar hidden in the red tab at the top of the screen (point at the tab to bring it out). Settings › Capture Bar can start it open instead.

## 3.1.3 (November 2026)
- Toolbar spacer: Settings › Toolbar › Add Spacer puts a blank, button-sized gap anywhere on the editor's toolbar.
- New first-start defaults from David's settings file: Save Media before Save Project, Copy and Paste in their own group; Save Media, Delete, Fit Width, Slideshow and Nav Bar shown, New, Add Image and Rotate hidden; the navigation bar shows in the editor at 48 pixels; the red tab is 30 pixels wide.
- The Save Copy button is now Save Media, with the tooltip "Save Media As… (No Redactions)".
- The red tab the capture bar hides in has no tooltip.
- Edit menu: Copy Image, Paste Image and Paste onto Image come before Transform, Rotate and Resize.
- File names: every export is REDACTED_ (no more CROPPED_); everything TRT makes before export (screenshots, recordings, frames, pasted and new images, edited working copies) is CAPTURE_. Save Media As adds _COPY once, never _COPY_COPY.

## 3.1.2 (November 2026)
- File menu in a new order: New Image, Open Media (Ctrl+O), Export (Ctrl+E), Save Media As (Ctrl+Shift+S), Add Image, Open Project, Save Project, File Info.

## 3.1.1 (November 2026)
- "Open with TRT" in the right-click menu follows TRT to a new .exe: an entry left by an older or deleted TRT ("Application not found") is fixed when TRT starts.

## 3.1.0 (November 2026)

### Layers
- The side panel lists redactions and annotations top layer first, with Move Up and Move Down arrows beside each list (Ctrl+] and Ctrl+[).
- Duplicate Layer (Ctrl+D) makes a copy on top, a little to the right; Delete Layer as before.
- Flatten Image (pictures) makes the redactions and annotations part of the picture; Undo separates them again.
- All of these are also in Edit › Layers. A redaction always hides the picture under it, whatever the order.

### Video
- Crop a video: every frame is cut to the same area at export (an even width and height). Trim, crop, redact, annotate and export in one pass.
- Annotations start and end on chosen frames: green Begin Here and red End Here in the annotation's own window (and in the side panel). A text on a video gets this window too.

## 3.0.0 (November 2026)

A complete rewrite of TinyRedactionTool in C# and WPF (.NET 10). It keeps v2.5.1's local-only, fail-closed approach to redaction and export, and adds a full editor, screen capture tools and a Help manual. The v2.5.1 source and changelog are in `history/v2.5.1`.

### Editor
- Rectangle, oval and polygon redactions with Box (any colour, or picked from the picture), Blur and Pixelate (Default or Aggressive, strength 1-10). Select, move, resize and freely turn shapes; select several with a dashed box; nudge the selection with the arrow keys (1 pixel, or 10 with Shift); Undo and Redo.
- Annotations: text, rectangle and ellipse outlines, lines and arrows, polylines and a pen. Add Image, Paste onto Image and New Image.
- Crop, Resize, Rotate and Flip (the picture or just the selected shapes). Zoom, Fit, Fit Width, Actual Size, Pan, full screen, slideshow, previous and next picture in the folder, and a navigation bar of the folder's pictures.
- Animated GIFs play (with Select, click to pause or play) and export animated, with the redactions on every frame.
- File Info shows what a file carries besides the picture (camera, GPS position and more), all of which export leaves out.
- The editor opens the way it was last closed (maximised, or windowed at the same size and place; back onto a connected screen if that monitor is gone).
- Light and Dark themes across menus, dialogue boxes, title bars and the tray menu. A configurable toolbar (which buttons, their order, left and right), small icons or a vertical toolbar, and an optional options bar.

### Video
- Frame-accurate timeline with play, frame steps, speed and hover previews. Coloured lanes show redactions, box positions, tracked and lost ranges, and annotations.
- Tracking: Start Redaction follows the subject. Where tracking is lost, TRT stops and asks: continue, end the redaction there, or adjust the box. Enable Manual Redaction keeps a box in place until Stop Redaction.
- Trim (keep or delete between A and B), Append another video at the start or end, and Capture Frame. Undo covers these too.
### Capture
- A compact capture bar and a notification-area icon: rectangular region, freehand, active window, window or object, full screen, scrolling window (including long web pages), a screen recorder (area, window or screen) and a screen ruler. Global shortcuts.
- Output to the editor, the clipboard or a file. Captures stay in a private temporary folder until saved or exported, and are overwritten and deleted afterwards.

### Saving and privacy
- Export PNG, JPG, GIF and WebP pictures and MP4, MOV, M4V, AVI, MKV and WebM videos. Each export is written to a temporary file, then checked (streams, metadata, frame count and timing, decoded pixels, opaque coverage) before it is kept. The original is never changed.
- Optional secure deletion of the original after a checked export (overwrite with zeros, verify, delete).
- Projects save and reopen work in progress, tied to the original file's fingerprint.
- File › Remove History wipes old captures and working copies, clears Undo, and makes TRT and Windows forget the folders last used.
- No telemetry, uploads or update checks. The FFmpeg tools are hash-checked and read-locked, with no PATH fallback. Network drives are confirmed before use, and an organisation policy file can block them.

### Help
- An illustrated Help manual (Help › Help, or F1) in TRT's own Help window, with a contents list, in the app's theme. No web browser is needed.

### Requirements
- Windows x64 with the .NET 10 Desktop Runtime. v2.5.1 remains available for computers without it.
