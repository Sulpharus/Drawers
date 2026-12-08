# Drawers — design decisions (approved 2026-10-22)

## Product
Windows-native desktop organiser. Glass "drawer" widgets live **on the desktop** (behind all
other windows, survive Win+D), like Stardock Fences, with Smart-Launcher-style layouts.
Goal: a less cluttered, more useful desktop; sort apps, files, PWAs and websites however you like.

## Decisions
| # | Topic | Decision |
|---|-------|----------|
| 1 | Purpose | Declutter + curate desktop; drawers hold apps, PWAs, websites, files, folders |
| 2 | Form | Widgets attached to the desktop layer; never over other apps |
| 3 | Content | Installed apps (Win32 + Store/MSIX + PWAs via `shell:AppsFolder`), websites (URL + fetched favicon/title), files, folders |
| 4 | Organisation | Picker lists all apps A–Z; user curates drawers |
| 5 | Audience | Open source on GitHub (MIT); user-scope, no admin |
| 6 | Stack | C# .NET 8 WPF, no heavy UI lib; fake glass = blurred wallpaper slice + tint (DWM backdrops don't work for desktop-attached windows) |
| 7 | File handling | Files dropped **from the Desktop** are moved to `%USERPROFILE%\Drawers\<drawer>\` (Fences-like); "Remove" moves them back. Files from anywhere else = links only. Never delete user files |
| 8 | Desktop icons | Coexist; Drawers never hides Explorer icons. Drawers snap to a 24-DIP desktop grid (move + resize) |
| 9 | Drawer look | Resizable glass panel, title bar, double-click title = roll up. Per-drawer tint. Layouts: Grid, Honeycomb, List, Compact. Icon shapes: Original, Squircle, Circle, Hexagon. Icon size S/M/L. Labels on/off. Sort: Manual, Name, Kind, Most used |
| 10 | All-apps | Picker window from drawer "+" / context menu: tabs Apps (search, multi-select) · Websites · Files |
| 11 | Sorting | Manual drag/drop reorder & between drawers **and** rules: glob patterns on a source folder (Desktop → move, other folders e.g. Downloads → link) into a target drawer; "Apply now" |
| 12 | Launch | Single click opens; right-click menu: Open, Run as admin, Open file location, Rename, Remove |

## Implementation choices (Claude's call)
- Desktop attachment: top-level tool window, owner = Progman, z-order pinned to bottom via `WM_WINDOWPOSCHANGING`; re-attach on Explorer restart (`TaskbarCreated`).
- Opaque windows; rounded corners and shadow are painted over the wallpaper slice, so no layered windows needed.
- Wallpaper via `IDesktopWallpaper` COM per monitor; refreshed on `WM_SETTINGCHANGE`/`WM_DISPLAYCHANGE`.
- Tray icon (WinForms `NotifyIcon`): New drawer, Rules, Settings, Lock layout, Start with Windows, Exit.
- Config: `%APPDATA%\Drawers\config.json` (atomic write, debounced). Icon cache: `%LOCALAPPDATA%\Drawers\icons`. Log: `%LOCALAPPDATA%\Drawers\drawers.log`.
- Single instance via named mutex. Start-with-Windows via HKCU Run key.
- Pure logic (layout math, snapping, glob rules, persistence, file-move naming) lives in `Drawers.Core` with xUnit tests.
