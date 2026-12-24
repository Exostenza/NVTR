# NVTR EXOSTENZA EDITION™ (v0.9.1) — User Guide & Features Overview

NVTR cuts down the logging and telemetry of the NVIDIA driver and NVIDIA App.
It keeps a backup of what it changes, so you can undo it. It follows
[m_w_h's guide](https://www.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/)
on r/nvidia.

You need 64-bit Windows and the .NET 10 Desktop Runtime (x64). Get NVTR from the
[latest release](https://github.com/NVTR-Dev/NVTR/releases/latest).

## 1. Quick start (Basic Mode)

1. Close NVIDIA App and NVIDIA Control Panel.
2. Run NVTR as administrator.
3. On "Basic Mode", click "Enable Basic Settings".

This runs the 7 tasks that are on by default. NVIDIA's services stop while it
works and start again when it's done.

**After updating the driver or NVIDIA App**, run it again. Updates put NVIDIA's
files back.

**To go back**, click "Undo All Changes" on Basic Mode or Tasks. The Activity Log
shows what was restored.

**If you use Automatic Tuning in NVIDIA App**, read the note on
[_NvTopps](#_nvtopps-and-automatic-tuning) first.

## 2. Target scopes (Tasks tab)

Choose what the tasks change:

- **After-Install Only:** the driver and NVIDIA App you have installed. This is
  what Basic Mode uses.
- **Pre-Install Only:** an NVIDIA installer you extracted to a folder, for example
  with 7-Zip, before you install it.
- **Both:** the two at once.

## 3. Task reference

NVIDIA's log levels go from 0 to 6. At 0 it only logs the most serious errors.

| Task | What it does | Works on | Default |
|---|---|---|---|
| **#1** CONF Files | Sets the log level to 0 in `.conf` files | Installed, installer | On |
| **#2** JSON Files | Same for `.json` files. Adds `logLevel` where it's missing, and changes `debug` to `error` in `product-config.json` | Installed, installer | On |
| **#3** NVI Installer Files | Same for `.nvi` files | Installed, installer | On |
| **#4** arguments.txt | Sets the log level (`-l`) to 0 for the driver's container service | Installed, installer | On |
| **#5** NVIDIA App AI Server (MCP) | Removes `McpServerPlugin.dll` and `NvAppMcpServer.exe` | Installed | Off |
| **#6** Driver Telemetry Plugins | Stops `_NvGSTPlugin`, `_NvTopps` and `_DisplayDriverRAS` from loading | Installed | On |
| **#7** INF Logging & Watchdog | Sets the log levels to 0 in the driver's `.inf` files | Installer | Off |
| **#9** Registry LogLevel | Sets the log levels to 0 in the registry, without touching `.inf` files | Installed | On |
| **#10** Telemetry Endpoint | Replaces `prod.otel.kaizen.nvidia.com` with `0.0.0.0` in `NvTelemetry.json` and NVIDIA App's `www\assets\config\config.json` | Installed, installer | On |

Some details:

- **#6** keeps the DLLs by default. You can also choose to delete them, or both.
  It leaves `_NvMsgBusBroadcast.dll` and `NvProfileUpdaterPlugin.dll` alone,
  because NVIDIA uses them for other things.
- **#7** breaks the driver's signature. Only use it if you know how to re-sign
  `NV_DISP.CAT` before installing.
- **#10** doesn't touch `ops-gx.nvidia.com`, which doesn't seem to be telemetry.

### _NvTopps and Automatic Tuning

With `_NvTopps` stopped, Automatic Tuning in NVIDIA App never finishes loading,
and the Performance tab takes about 10 seconds to show its numbers. This is based
on Brian's tests with an RTX 3070 and driver 621.47.

If you use Automatic Tuning:

1. Undo all changes, if you already ran NVTR.
2. On the Tasks page, turn off "Stop _NvTopps too" in #6.
3. Run the tasks from there.

## 4. Service handling & TrustedInstaller (v0.9.1)

- **Services:** NVTR stops `NVDisplay.ContainerLocalSystem` and
  `NvContainerLocalSystem` before changing installed files, because they can keep
  those files locked. It starts them again afterwards.
- **TrustedInstaller:** Windows doesn't let administrators change the driver's
  files in `C:\Windows\System32\DriverStore\FileRepository`. NVTR uses
  TrustedInstaller rights to change or delete files there, and drops them right
  after each one.

## 5. Saved settings, backups & logs

Everything is in `%LocalAppData%\NvidiaTelemetryReducer`:

- `settings.json`: your settings. They save on their own.
- `nvtr.log`: the log. When it goes over 2 MB, the old one becomes `nvtr.old.log`.
- `changes.json`: the list of changes that Undo uses. Don't edit or delete it.
- `backups\`: a copy of what NVTR changed, in one folder per run.

If you used a very old version, its backups in `%Temp%\NvidiaLogReducer_Backup`
are copied here the first time you open NVTR.

## 6. Reporting an issue

1. Open "Activity Log" and click "Report Issue".
2. Tell us what happened and how to make it happen again.
3. Keep "Hide my Windows username in file paths" checked if you're going to
   share the report in public.
4. Save the report and post it on
   [GitHub](https://github.com/NVTR-Dev/NVTR/issues) or
   [Guru3D](https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/).

For security problems, see [SECURITY.md](SECURITY.md).

## 7. Support NVTR

Like our work? You can [buy us a coffee](https://github.com/sponsors/Exostenza)
through GitHub Sponsors.

NVTR is free and always will be. Donations are split between Exostenza and Brian.

## 8. Attribution & disclaimer

Developed by Exostenza and Brian (indep-arg) | Technical information: m_w_h

Original source: https://www.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/

NVTR is free software under the GNU GPL v3 and comes with no warranty. See
[LICENSE](LICENSE) and [NOTICE](NOTICE).
