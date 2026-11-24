# Rødspætte PDF

A light PDF reader for Windows 10 and 11.

## Install

1. Install the **.NET 8 SDK** (free): https://dotnet.microsoft.com/download/dotnet/8.0. Pick "SDK 8.0.x → Windows x64".
2. Double-click **build.cmd**.

It builds the app, copies it to `%LOCALAPPDATA%\Programs\Rødspætte PDF`, adds it to the Start menu and opens it. You don't need admin rights. Run `build.cmd` again after changing the code.

To make it your default PDF app, go to Settings → Apps → Default apps → Rødspætte PDF → .pdf. It also appears under "Open with". Windows doesn't let apps make themselves the default.

## Keys

These are the defaults. Change any of them under Settings (gear) → **Shortcuts…**: click a shortcut and press the new keys (Backspace removes it). A key taken from another command leaves that command without one.

| Keys | Action |
|---|---|
| Ctrl+H | Retract the pinned side panel; press again to bring it back |
| Ctrl+O / Ctrl+W | Open file / close tab |
| Ctrl+Tab, Ctrl+Shift+Tab | Next / previous tab (goes round all tabs) |
| Ctrl+Q | Last-used tab: switches between the two most recent tabs |
| Ctrl+S / Ctrl+Shift+S | Save / Save As |
| Ctrl+P | Print |
| Ctrl+F, F3, Shift+F3 | Search (Ctrl+F again closes it), next result, previous result |
| Ctrl+L | Look up the selected text with Google AI Mode (with nothing selected: ask anything); press again to close it |
| Ctrl+D | Add or remove a bookmark on the current page |
| Ctrl+Z | Undo the last markup |
| Ctrl+C | Copy the selected text |
| Ctrl + mouse wheel, Ctrl+plus, Ctrl+minus | Zoom |
| Ctrl+0 | Fit width |
| Delete | Delete the selected note, text box or drawing |
| Esc | Close the open editor, search, Look up or tool; leave full screen or the home page (always Esc) |

Page numbers…, Full screen, Home page and each markup tool have no key until you give them one.

## Where things are

- **Title bar**: the house on the left shows the home page (the big logo) without closing anything; click it again, pick a tab or press Esc to go back. On the right: a no-Wi-Fi sign while there is no internet, settings, appearance, print, and the menu button (three lines) with Save, Save As, Print, Open, Rename, Show in folder, Page numbers… and Close tab.
- **Side panels** (both on the left): two thin bars on the left edge. The top bar slides in Contents (the PDF's chapters), Bookmarks and Markup; the search button sits beside its pin, and search results appear there too. The bottom bar slides in Tabs and recent files, under **Open file** and **Open group** (see Groups); the two lists scroll together when they're longer than the panel. Drag a tab to reorder the tabs: it lifts off the list and follows the mouse anywhere in the window while the other tabs glide out of its way, lands in the gap when you let go over the list, and flies back to its place when you let go anywhere else (Esc puts it back; the taskbar previews follow). Each panel has a pin; only one can be pinned at a time, and the other stays one touch away on its bar. A pinned panel stays exactly where it floated, with a strip of its own colour along the window's left edge.
- **Picking several files** in the tabs list: draw a box over them, starting from empty space in the list; Shift+click for a run of files; Ctrl+click to add one (or take it out); or click in the list and stretch the run with Shift+↑/↓. Picked files are tinted. Drag one of them and the others go with it, in their order (into a group's box, out of one, or elsewhere in the list; the list scrolls by itself while a file or a box is held near its top or bottom). Right-click one of them for **New group with these files…**, Move them to a group, Take them out of their groups, or Close them. A plain click on a file, a click on empty space or Esc ends the picking.
- **Split view**: drag a tab that isn't on screen onto the left or right half of the page (that half lights up) and it opens there, beside the file on screen. The two share a row in the tabs list; click either half to bring them back side by side, or another tab to show it on its own. The side you clicked last is the one the side panel and the keys work on (a thin line along its top). The tool bar works on the half it mostly sits over (sitting across the line, on the active side), and pressing one of its buttons makes that half the active side. A page keeps its place in its half: as the split opens it scales down with the half's width around the middle of the view (a centred page stays centred and in full view), and it scales back up when the split closes. Swap the sides with the button on the line between them, or by dragging one half of the row onto the other. Drop a third file on a side to replace that side; drag one half of the row elsewhere in the list (or close it) to take the pair apart. Pairs come back with "Open where I left off".
- **Groups**: a group keeps files together, to close and open them all at once. Right-click a file in the tabs list and pick **New group…** (or use **New group with “…”** at the bottom of Open group's list, for the file on screen). A group's open files sit together in a box filled with its colour, under a row with its name: drag a file into the box to add it, out of the box to take it out, or into another group's box to move it there. The two files of a pair (split view) are always in the same group: a file let go on the page beside the file on screen joins that file's group (or none, if it has none), and the menu moves both files of a pair. Click the group's name for its menu: Rename…, its colour (a swatch, or **Other colour…** for any hex code or colour name; the coloured dot opens the swatches too), Close group and Ungroup. The × on its row closes all its files at once (asking about unsaved changes as usual). Only the **active group** is loaded: the group of the file on screen (files in no group count as a group of their own, active when one of them is on screen). The other files stay in the list but their PDFs are let go: their rows are dimmed and say "not loaded", the taskbar shows no preview of them, and recognising their text waits. A file loads again (at the same place) as soon as you show it, and the rest of its group loads after it, one file at a time. A file with unsaved changes always stays loaded. The **Active only** switch beside OPEN TABS folds up what isn't active: every other group down to its first row (click its name to switch to it), and the files in no group into one row. Drag a group by its first row to move the whole group up or down the list (it goes between other groups, never into one). Groups are kept between sessions: **Open group**, the right half of the Open button, drops down a list of them as wide as the whole button, hanging from its half; click a group to open all its files, or its bin to delete it (its files aren't touched). Files that were side by side when the group was closed (or when the app was) open side by side again. A file renamed, or saved under another name, stays in its group.
- **Floating toolbar** (always shown; drag it by its background to move it anywhere). Dragged near an edge of the page (in split view, of either half), a light blue strip appears along that edge: let go inside it and the toolbar docks there, lying along the top or bottom, upright along the left or right.
  - The first button (a line along the toolbar's edge) moves the toolbar back to the middle of the edge it's on, without changing edges. In split view, that's the edge of the half it sits over.
  - The plaice's eyes from the opening animation open (or close) **Look up**, like its shortcut. They blink when you point at them, click them, or open Look up any other way. They stay on the folded toolbar of the home page too.
  - The full-screen button turns full screen on (blue) and off.
  - Select, Highlight, Underline, Strikethrough, Pen, Note and Text box. Right-click a tool to change its colour. Settings → Annotation tools in tool bar hides them (they stay in the right-click menu and on their shortcuts).
  - On the home page only the first two buttons (back to the bottom, full screen) are shown; the rest folds away towards the middle and comes back with a document.
  - Undo, zoom, and the page number box. It shows what the page is called; when the PDF has its own page numbers, the page's place in the file is beside it, like "(14 / 300)" (under it in an upright toolbar). Type a page number as printed (14, xiv, A-3) or "(14)" for the 14th page of the file.
- **Right-click menu**: what fits the spot you clicked (copy, look up, mark, comment, note…), then tools and colour, undo, bookmark, save and print. It grows to the height of the screen, so it doesn't scroll.
- **Appearance** (half-circle button): Light, Dark or Green, and "Tint PDF page".
- **Settings** (gear): Function dial…, **Mouse behaviour…** (scroll sensitivity, with a box to try it in), Shortcuts…, Open where I left off, **Annotation tools in tool bar**, **Tool bar transparency** (the toolbar and Look up fade a little while the mouse is elsewhere; typing in them keeps them solid until a second after the last key), **Undocked mode** (see Look up) and **Update app** (rebuilds and installs the app from this source folder; the version is shown below it). A green **New** beside it means the source folder holds a newer version, ready to install. **Update request…** below it saves a request (text and pasted pictures, with the app's state) to Documents\Rødspætte PDF reports.
- **Taskbar**: hovering the icon shows a preview of every tab. On first start the app offers to switch on the Windows setting that makes one click open your last tab. It applies to all apps and takes effect after you sign out and back in.

## Look up

Select some text and press **Ctrl+L** (or click the eyes on the toolbar, or right-click the selection → **Look up**) to ask Google about it in AI Mode. The toolbar's top edge rises to make room and the answer appears in it once it has. An upright toolbar opens it to its left, or to its right when it's too close to the left edge. With nothing selected, Ctrl+L opens AI Mode's own start page. You can also put **Look up** on the function dial (Settings → Function dial…). Without internet, Look up shows a "Connection Lost" fish instead.

- Only Google's page is shown: ask follow-up questions in Google's own box. **Esc** or a click anywhere else closes it (that click does nothing else, except a right-click, which still opens its menu).
- When the toolbar is too near the top of the window, its bottom edge drops instead. Drag the toolbar while Look up is open and it switches sides wherever it no longer fits, the page sliding across under the toolbar.
- On the home page (or without the annotation tools), the shorter toolbar stretches to a useful length (evenly from its centre) while the page grows out of it, and shrinks back when Look up closes.
- **Undocked mode** (Settings): the page opens beside the mouse as a card, like a right-click menu. Drag its top rim to move it and its corner or edges to resize it. The size and the mode are remembered.
- Links that lead away from Google open in your normal browser.
- It runs in WebView2, the Edge engine that comes with Windows 11 and most Windows 10 PCs, with its own profile in `%LOCALAPPDATA%\Rødspætte PDF\WebView2`. Google's cookie choice (and a Google sign-in, if you sign in there) is kept between uses.
- AI Mode needs a Google region where it is offered; Denmark is one.

## Comments on highlights

Right-click a highlight (or an underline, strikethrough or drawing) → **Add comment**. The comment is stored in the PDF the standard way (the annotation's `/Contents`), so Acrobat, Edge, Preview and other readers show it as that highlight's comment, and comments made there show up here.

- A small speech bubble marks every highlight with a comment. Hover the highlight to read it; click the bubble (or right-click → **Edit comment**) to change or remove it.
- The Markup panel shows each comment under its highlighted text.
- **Pictures**: with the Highlight tool, drag across a picture (anywhere away from text) to draw a rectangular highlight over it. It takes a comment like any other highlight. This also works on scanned pages. The pointer tells the two apart: an I-beam over text, a cross where a box will be drawn.
- **Text boxes**: Enter finishes typing (Shift+Enter starts a new line). They stay editable (Select or Text box tool): drag one to move it, drag the handle on either side to change its width (the text wraps again and the height follows), double-click it to change the text (empty it to delete the box).

## Page numbers

Many PDFs number their pages differently from their place in the file: a book's page 1 might be the file's 14th page. ☰ → **Page numbers…** fixes that for good, by writing page numbers into the PDF (its "page labels", which Acrobat and most PDF apps use; web browsers' viewers usually still show 1, 2, 3).

1. Choose the pages to change (it starts with the run of pages you are in), then say what one of them reads, e.g. "Page 14 reads 1". **Shift** shows the same thing as an offset (−13) and can be typed instead. Pick the style: 1, 2, 3 / i, ii, iii / I, II, III / a, b, c / A, B, C. The numbers count on from that page in both directions.
2. Every page must end up with exactly one number that no other page has. If the change would leave pages with a number below 1, with no number, or with the same number as other pages, the app asks, one run of pages at a time, how to number them: carry on from the page before, i ii iii, I II III, a b c, A B C, 1 2 3, or 1 2 3 with a prefix (like A-1). Choices that would clash with pages already settled are greyed out. Back goes to the previous question.
3. Check the new numbering and click **Apply**. It is saved into the PDF with your next save (or right away with Autosave). **Plain 1, 2, 3 …** removes a PDF's page numbers.

Bookmarks, search results, the markup list and the page box all use the new numbers. Encrypted PDFs (protected by their maker) can't be changed.

## How saving works

- **Highlights, underlines, strikethroughs, pen drawings, notes, text boxes and comments** are saved into the PDF as standard annotations, so Acrobat, Edge and phone readers show them too.
- **Bookmarks** are saved into the PDF's outline, in a folder called "Bookmarks" at the end of the chapter list. Other readers show that folder.
- **Page numbers** are saved as the PDF's page labels, added to the end of the file so the rest of it stays exactly as it was.
- **Text recognition (OCR)** uses the engine built into Windows, and runs only when you ask: right-click the page (or the file in the tabs list) → **Recognise text**. It reads the file's scanned pages (pictures without text; progress shows on the file's row) and writes what it reads into the file as an invisible text layer, the way scanners make searchable PDFs: the pages look exactly the same, the text can be selected, highlighted and searched here and in any other reader, and it never needs recognising again. The file is saved straight after (one with other unsaved changes keeps it for your next save; a password-protected one keeps the text for this session only). Letters outside the Western European ones are left out of the stored layer. Windows uses the OCR languages installed under Settings → Time & language → Language.

## Project layout

```
src/Rodspaette.Core   PDF engine: PDFium bindings, rendering, text, search, annotations, saving, bookmark and page-number writers
src/Rodspaette.App    The Windows app (WPF)
tests/                Engine tests (run with: dotnet run --project tests/Rodspaette.CoreTests -- tests/data tests/out)
native/win-x64        pdfium.dll (PDFium 159, from pypdfium2) and its licences
```

PDFium is © The PDFium Authors, licensed under BSD-3-Clause and Apache-2.0. See `native/licenses`.

## Saving

The Save button saves now. Its arrow opens Save options: **Autosave** saves each change to the file a moment after you make it, and Save As….
