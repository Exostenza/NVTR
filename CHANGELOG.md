# Changelog

## [0.9.0] - Unreleased

### Known issues

- NVIDIA App's Automatic Tuning doesn't load with `_NvTopps` stopped (#6, the default). To use it, undo all changes, turn off "Stop _NvTopps too" in #6 and run the tasks again. Based on Brian's tests with an RTX 3070 and driver 621.47.

### Added

- After a run, NVTR says how many changes it made, how many were already set and how many failed. It also warns if a setting isn't where it should be, which usually means NVIDIA moved or renamed it.
- If the NVIDIA driver changed since the last run, NVTR asks on launch if you want to apply your tasks again.
- If NVTR gets closed in the middle of a run and NVIDIA's services stay stopped, the next launch offers to start them.

### Changed

- One registry value or task that fails no longer stops the rest of the run.
- Undo no longer brings back files #5 or #6 deleted if their folder is gone, for example after uninstalling NVIDIA App.
- Undo is now called "Undo All Changes" and it's on the Basic Mode and Tasks pages, next to the buttons that apply. It used to be in the Activity Log, where it was easy to miss.

## [0.0.6.1] - 2026-12-21

### Changed

- #6 stops `_NvTopps` again by default, like m_w_h's guide. It doesn't break anything: NVIDIA App's Performance tab just takes about 10 seconds to show its numbers. NVTR now says so after a run, and you can keep `_NvTopps` running from #6.

## [0.0.6] - 2026-12-20

Catches up with the latest version of m_w_h's guide.

### Added

- Task #2 now also sets `"level": "debug"` to `"error"` in NVIDIA App's `product-config.json` (found by u/TRTSC).
- Before applying or undoing changes on the installed driver/app, NVTR asks you to close NVIDIA App and the NVIDIA Control Panel if they're open. While open they can lock their files or write their own settings back over the changes.
- A reminder that driver and NVIDIA App updates put these files back, so NVTR needs to run again after updating either.
- NVTR's logo in the sidebar, and a new app icon (an N with a down arrow).

### Changed

- Undo is harder to trick or break: it checks where a file really is and that its backup is intact before restoring it, and NVTR now tells you if `changes.json` is damaged instead of quietly starting over.
- When you pick the folder with the extracted NVIDIA installer, NVTR now refuses things that clearly aren't one, like `C:\Windows`, `C:\Program Files` or a whole drive such as `D:\`. Installer folders on another drive, OneDrive or a network drive work as before.
- NVTR won't close while it's applying or undoing changes.
- #6 no longer stops `_NvTopps` by default. NVIDIA App's Performance tab uses it, and without it the numbers took about 10 seconds to show up. It's still there as an option in #6.
- The backups path at the bottom of the window opens the folder when you click it.

### Removed

- Task #8 (INF inert flags). m_w_h took `NvSupportNvtopps` / `NvSupportTelemetry` out of the guide since they don't do anything, and changing them meant re-signing `NV_DISP.CAT` for nothing. The other task numbers stay the same.

## [0.0.5.1] - 2026-12-20

### Fixed

- **Task #6 now also stops `_NvGSTPlugin` in the session container.** On newer drivers (seen on 635.05) that plugin loads in a second NVIDIA container process, which reads its settings from `Parameters\Session` instead of the two places #6 used to write to, so it kept loading. #6 now sets `DisableLoad` there too, and Undo removes it again. Thanks Edward24RD for tracking it down (#21).

## [0.0.5] - 2026-12-19

A cleanup release: no new tasks. It brings back the safety features from the first version and fixes what was broken.

### Fixed

- **TrustedInstaller elevation actually works now.** In 0.0.3 and 0.0.4 it failed with Access Denied every time, so files under `DriverStore\FileRepository` were written with plain admin rights and most likely weren't changed at all. If you ran 0.0.4, run 0.0.5 again to apply those changes.
- NVIDIA services could be left stopped after a run (opening the Targets page during a run, or a service that was slow to stop). They're always started again now, and if that fails you get the restart prompt.
- The Windows version in the log and in Report Issue said "Windows 10" on Windows 11.

### Restored from the first version

- **Undo All Tracked Changes** (Activity Log page). Every change NVTR makes is recorded again in `changes.json`, with a backup and a hash. Undo puts things back newest first, and only if they're still exactly how NVTR left them. Anything a new driver or a manual edit changed since is skipped, never overwritten.
- **System restore point.** There's a button on the Basic and Tasks pages, and NVTR offers to make one before a run.
- **Startup diagnostics** at the top of `nvtr.log`: version, Windows build, driver version and how many changes are pending undo.

### Changed

- **Backups moved out of `%TEMP%`**, where Windows cleanup could delete them, to `%LocalAppData%\NvidiaTelemetryReducer\backups`. Backups from 0.0.3 and 0.0.4 are copied there on first launch, and the old folder is left as it was. Undo can't cover those older runs because they weren't recorded, but the original files are in that folder.
- The project moved to https://github.com/NVTR-Dev/NVTR. Developed by Exostenza and Brian (indep-arg); technical information by m_w_h.
- The link to m_w_h's original post now uses www.reddit.com, since old.reddit.com asks you to log in.
- Shorter, clearer wording across the app.

### Security

- `reg.exe` and `explorer.exe` are started by full path, so an exe with the same name sitting next to NVTR can't run with admin rights.
- NVTR no longer follows junctions or symlinks out of folders any user can write to.
- Undo checks every entry in `changes.json` before acting on it, so an edited ledger can't make NVTR overwrite files outside NVIDIA's folders.

### Requirements

- Windows 10/11 x64, run as Administrator.
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (x64), same as before.
