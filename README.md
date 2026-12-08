# Drawers

Glass widgets on your Windows desktop that hold apps, web apps, websites, files and folders.
It works like Stardock Fences, with Smart Launcher-style layouts. Drawers sit on the desktop layer
behind every window, stay visible after Win+D, and snap to a tidy grid.

## Features
- **Drawers on the desktop**: resizable glass panels with an optional colour tint. Double-click the title to roll a drawer up.
  Drawers snap to a 24 px grid when you move or resize them.
- **Anything goes inside**: installed apps (Win32, Microsoft Store and PWAs from Edge/Chrome), websites (title and icon
  are fetched from the site itself), files and folders.
- **Desktop files are really tidied**: a file dragged in from the Desktop moves into the drawer's folder under "Desktop files" in the data folder.
  "Remove" or dragging it back out puts it on the Desktop again. Files from anywhere else are only linked.
  Shortcuts on the shared (all users) Desktop move in too: the first time, Windows asks once (UAC); allowing it also
  lets your account change the shared Desktop, so it never asks again. Decline and they stay linked instead.
- **Layouts**: Grid, Honeycomb, List and Compact. Icon shapes: Original, Squircle, Circle and Hexagon. Three icon sizes,
  labels on or off. Sort order: manual (drag to reorder), name, type or most used. Icon spacing is fixed: resizing a drawer
  fits more or fewer columns but never spreads the icons apart. **Align icons** (Center by default, or Left / Right) sets where the
  rows sit, e.g. Right for drawers at the right screen edge.
- **Extended settings** (right-click a drawer): exact pixel values for icon size, cell width and height, horizontal and
  vertical spacing, and edge padding, previewed live. Arrow keys or the mouse wheel change a value by 1 px (Shift: 10 px).
  Values you don't touch follow the layout.
- **Sorting rules**: e.g. `*.pdf; *.docx` from Desktop → "Documents". Downloads and custom folders work too (those files are linked).
  "Apply to existing files" files everything already there.
- **Icons stick**: icons are cached on disk and retried if Windows is busy. Game shortcuts (Steam/Epic .url files) use their full-size icon,
  not the small framed one Windows hands out. Shortcuts that launchers delete and recreate
  (Steam, Riot, GOG…) are found again by name on the Desktop, in the Start menu or in the drawer folders.
- **Broken links are shown, never deleted**: an item whose file, folder or app is gone gets a red "!" (checked at
  start and every 5 minutes). Right-click a drawer → **Clear broken links** removes them after a confirmation.
- **No duplicates in a drawer**: something that opens the same thing as an item already there (same file, shortcut
  target, app or URL — e.g. a Steam `.url` and the Steam app entry) isn't added; the original stays and a duplicate
  shortcut dragged off the Desktop goes to the Recycle Bin. Different things with the same name are added only after a
  warning. Duplicates left over from older versions are removed once at start (keeping the first).
- **One click opens an item**. The right-click menu has Run as administrator, Open file location, Rename and Remove.
- **Tidy up Desktop** sorts everything on the Desktop into Apps, Folders, Documents, Pictures, Media, Archives and Other drawers. It can also add rules so new Desktop files keep getting sorted. On first run it's offered as a welcome.
- Tray menu: New drawer, Tidy up Desktop, Sorting rules, Hide drawers, Lock layout, Start with Windows, Open Desktop files folder, Exit.

## Use
- Right-click a drawer → **Add items…** opens a picker with Apps, Desktop, Websites and Files tabs. Apps and Desktop default to **Not in a drawer**, so whatever isn't sorted yet is listed first. You can also show All or In a drawer, sort by name or type, and use **Select all** to add everything shown.
- Drag files, folders or browser links onto a drawer. Drag items between drawers to move them.
- Right-click a drawer → **Transparent (icons only)** hides its glass and title bar so only the icons show. Right-click anywhere inside it, or on one of its icons, to switch it back.
  To move one, hold the left mouse button on it (an icon or empty space) for 0.2 s: its outline appears and it follows
  the mouse. Transparent drawers may sit edge to edge with their neighbours (no 8 px gap), so several of them line up
  into one even grid. A transparent drawer is always exactly as tall as its icons need (resizing changes only its
  width). Stacked drawers can't be transparent, so the option is hidden for them, and joining a transparent drawer to a
  stack gives it its glass back.
- Right-click empty drawer space to change layout, shape, size, sort order, colour, or to rename or delete the drawer.
- Drawers always stay fully on screen and never overlap: a drawer dragged into another one slides along its edge or stops next to it, and resizing stops at neighbours.
- **Stacks**: right-click → **Stack → Join with** puts a drawer under another one at the same width. In a stack, clicking a drawer's title opens it and rolls up the rest, which makes a tidy list for one workflow. **Add stack title…** puts a centered title above the stack; drag that title to move the whole stack. The open drawer can only grow until the bottom drawer reaches the screen edge.
- Drag a drawer by its title bar or by empty space inside it. To pin one drawer, use right-click → **Lock position**. To pin them all, use **Lock layout** in the tray.

## Install
**With [WTU](https://github.com/Sulpharus/WTU):** open **Addons** and add `Sulpharus/Drawers`. WTU installs the portable release into `Addons\drawers\`, adds a Start menu entry and keeps it updated. Quit Drawers from the tray before WTU updates it.

**Portable:** download `Drawers-<version>-portable.zip` from the [releases](https://github.com/Sulpharus/Drawers/releases), unzip it anywhere and run `Drawers.exe`. Settings go to `%APPDATA%\Drawers` and the icon cache and log to `%LOCALAPPDATA%\Drawers` (put a `drawers.datadir` file containing a folder path next to the exe to keep everything in one folder). Without the setup there is no "put my Desktop files back" step on removal: run `Drawers.exe --restore-desktop` (or move the files back from Tray → **Open Desktop files folder**) before deleting it. `--nosplash` skips the intro animation; it never plays when Drawers starts with Windows.

**Setup:** run `DrawersSetup-<version>.exe`. It installs for the current user and needs no admin rights. You pick both the app folder and the data folder; by default both go on a drive other than the Windows drive. The data folder holds settings, the icon cache, the log, and files moved off the Desktop. It is kept when you uninstall. If Drawers is still holding files you moved off the Desktop, the uninstaller offers to put them back.

Running a newer setup over an existing install offers three choices: update in place, install to a new location and move your drawers and data there, or install to a new location and start fresh. For silent installs, use `/MODE=update|move|fresh` together with `/DIR=` and `/DATADIR=`.

The setup is a complete release: the .NET runtime is bundled, so it runs on a fresh Windows 10/11 x64 PC with nothing else installed. To move to a new PC, copy your data folder over and pick it as the data folder during setup.

### Your settings are never thrown away
- Changes are saved within a second. Exiting, Windows shutdown/sign-out and updates all save first: the setup asks the running Drawers to save and close before it replaces any files.
- Every update keeps `config.before-<version>.json` in the data folder.
- The `backups` folder in the data folder holds rolling snapshots (at start, then at most every 30 minutes; the newest 30 are kept). If the settings file was changed from outside while Drawers ran, that version is kept there too before Drawers saves.
- Tray → **Restore settings from backup…** puts any of these (or a `.bak`) back and restarts.
- Reinstalling after an uninstall offers the old data folder again. Settings left by an older copy of Drawers without a data folder (`%APPDATA%\Drawers`) are found at start and offered once.

## Build
Requires the .NET 8 SDK and Inno Setup 6 on Windows 10 19041+ (Windows 11 recommended). Two release builds:

```powershell
.\scripts\build-installer.ps1     # tests, self-contained publish, dist\DrawersSetup-<version>.exe
.\scripts\publish-portable.ps1    # tests, single-file exe, dist\Drawers-<version>-portable.zip (the WTU addon asset)
```

Data: with the setup, everything lives in the data folder named in `drawers.datadir` next to `Drawers.exe`, which the setup writes.

## Layout
- `src/Drawers.Core`: pure logic (models, layout maths, snapping, globs, config store) with xUnit tests in `tests/`.
- `src/Drawers`: the WPF app (desktop attachment, wallpaper glass, shell interop, windows).
- `docs/DESIGN.md`: product decisions. `docs/PROGRESS.md`: status.

## How the glass works
Windows' own Mica/Acrylic only renders on active top-level windows, and desktop-attached widgets are never active.
So Drawers renders the wallpaper itself through `IDesktopWallpaper` (handling each monitor and the fill, fit, span and
other modes), blurs it once, and paints each drawer's slice behind it.

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, share and modify for personal, educational and other noncommercial purposes. Commercial use is not covered; ask for permission first.
