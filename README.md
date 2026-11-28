<p align="center">
  <img src="https://raw.githubusercontent.com/0H4S/QuickLook.Plugin.TreeExplorer/refs/heads/main/img/icon.png" width="120">
</p>

<h1 align="center">TreeExplorer</h1>

<p align="center">
A QuickLook plugin that transforms the preview of <b>folders and <code>.zip</code> archives</b> into a <b>full tree view with an embedded preview</b>, an integrated <b>Monaco Editor</b>, and complete system file operations.
</p>

<p align="center">
  <img alt="version" src="https://img.shields.io/badge/version-1.0.0-blue?style=flat-square">
  <img alt="license" src="https://img.shields.io/badge/license-GPL_3.0-green?style=flat-square">
</p>

---

<p align="center">
  <img src="https://raw.githubusercontent.com/0H4S/QuickLook.Plugin.TreeExplorer/refs/heads/main/img/ex.webp" alt="image" width="80%">
</p>

## Features

### Folder Tree Explorer
* **Embedded Preview** – displays the selected file using the *same* viewers as QuickLook itself (images, PDF, video, audio, Office, fonts, 3D…). Folders and items without a viewer use the default info panel.
* **File Operations** – copy, cut, paste (compatible with Explorer), inline rename (`F2`), delete (Recycle Bin / `Shift+Del` permanent), move, duplicate (`Ctrl+D`), new folder/file, compress/extract ZIP, open, open with, run as administrator, properties, show in Explorer, terminal here, and copy path.
* **Native Windows Menu** – *“More Windows options…”* (`Shift+Right-click` or `Shift+F10`) opens the actual shell menu (Send to, 7-Zip, Git, Share, etc.).
* **Drag and Drop** – within the tree (move; `Ctrl` = copy), to Explorer, and from Explorer to the tree.
* **Organization & Search** – multi-select (`Ctrl`/`Shift`), recursive search (`Ctrl+F`), sorting (name, size, date, type), show hidden items, real-time auto-refresh, and swapping the preview/tree sides.
* **Integrated Appearance** – automatically follows QuickLook's light/dark theme and the system language (Portuguese / English).

### Monaco Editor (Preview and Editing)
* **Options Bar Toggle** – a **Monaco** button on the toolbar to enable or disable the editor at any time.
* **Preview Mode** – syntax-highlighted reading or visual rendering for **Markdown** (`.md`), **HTML**, **SVG**, and **CSV/TSV** tables.
* **Raw Mode (Live Editing)** – edit text and code directly inside QuickLook:
  * **Auto-save** automatically saves when you stop typing or switch files (in addition to `Ctrl+S`);
  * **Undo / Redo** (`Ctrl+Z` / `Ctrl+Y`) with history preserved when switching between *Preview* and *Raw*;
  * **Autocomplete / IntelliSense**, auto-closing brackets/quotes, and **100% offline** operation.

### Interactive `.zip` Archive Explorer
* **Replaces QuickLook's native `.zip` viewer** (priority `100`), working both when pressing **Space** directly on a `.zip` and when selecting it inside a folder.
* **Full interaction inside `.zip` archives**:
  * Drag files **from outside into** the ZIP (from Explorer or the main tree);
  * Drag files **from inside to outside** the ZIP (to Explorer, the Desktop, or another folder);
  * Copy (`Ctrl+C`), paste (`Ctrl+V`), rename (`F2`), duplicate (`Ctrl+D`), delete (`Del`), create folder/file, search, and extract;
  * Edit text files inside the `.zip` via Monaco (*Raw* mode), automatically updating the archive upon saving.

---

<div align="center">

## Shortcuts

| Key | Action |
| :---: | :---: |
 <kbd>F2</kbd> | Rename
 <kbd>Del</kbd> <kbd>Shift+Del</kbd>| Delete
 <kbd>Enter</kbd> | Open
 <kbd>←</kbd> <kbd>→</kbd> | Collapse/Expand
 <kbd>Ctrl+Shift+N</kbd> | New Folder
 <kbd>Ctrl+F</kbd> | Search
 <kbd>Ctrl+S</kbd> | Save
 <kbd>Shift+F10</kbd> | Windows Menu
 <kbd>F11</kbd> | Full Screen
 <kbd>Ctrl+C/X/V</kbd> | Copy/Cut/Paste
 <kbd>Ctrl+D</kbd> | Duplicate
 <kbd>Alt+Enter</kbd> | Properties
 <kbd>Backspace</kbd> | Root Folder
 <kbd>Ctrl+Shift+C</kbd> | Copy Path
 <kbd>F5</kbd> | Refresh
 <kbd>Ctrl+Z/Y</kbd> | Undo/Redo
 <kbd>Esc</kbd> | Close

</div>

---

## Installation
1. Download the `QuickLook.Plugin.TreeExplorer.qlplugin` file from the **Releases** tab.
2. In Windows Explorer, select the `.qlplugin` file, press **Space**, and click **Install**.
3. Restart QuickLook (right-click the system tray icon → *Quit*, then open it again).