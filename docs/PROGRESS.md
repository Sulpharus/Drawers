STATUS: DONE

# Drawers: progress

## Milestones
- [x] M1 Scaffold: solution, Drawers.Core with tests, Drawers WPF app, git repo
- [x] M2 Core logic: layout maths, snapping, globs, file naming, config store (31 tests)
- [x] M3 Shell interop: AppsFolder enumeration (Win32/Store/PWA), icon extraction with cache and padding trim, launching
- [x] M4 Desktop host: owned by Progman (survives Win+D, verified), bottom z-order, wallpaper glass, snap move/resize, roll-up
- [x] M5 Drawer content: 4 layouts, 4 icon shapes, 3 sizes, labels, tints, sort modes, context menus, rename
- [x] M6 Drag and drop: Desktop files moved in (verified), drag out restores (verified), between drawers (verified), URLs
- [x] M7 Picker: Apps (252 found, verified), Websites with favicon and title (verified), Files
- [x] M8 Rules engine and window (Desktop rule move verified; restored files exempt from re-filing)
- [x] M9 Tray, start with Windows, single instance, Explorer-restart reattach, logging
- [x] M10 README, dev-run and publish scripts, self-contained build
- [x] M11 Installer (Inno Setup, per-user, chosen app and data folders); uninstall puts Desktop files back
- [x] M12 Consumer pass: first-run welcome with Tidy up Desktop, Hide drawers, named new drawers, Lock position, title hints

## Verified manually on 2026-10-22 (dual monitor, Win 11)
Win+D survival, context menus, picker, website add, rule auto-move, remove → Desktop, drag in/out, drawer-to-drawer move,
grid snap after drag (post-drag inertia moves are blocked), honeycomb, squircle, circle and tint rendering.

## Not verified / ideas
- Explorer restart reattach (TaskbarCreated) is coded but untested; testing it means killing explorer.exe.
- Per-monitor DPI with mixed scaling is untested (both test monitors are at 100 %).
- Ideas: global hotkey to bring drawers to the front, a "peek" mode, rule conflict hints, winget package, hover-to-unroll for rolled-up drawers.
- The Tidy and welcome dialogs are untested on screen (a fullscreen game was open); the logic is unit-tested and the uninstall restore is tested end to end.
