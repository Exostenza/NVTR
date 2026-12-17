================================================================================
NVIDIA APP & DRIVER TELEMETRY REDUCER (v2) - USER GUIDE & FEATURES
================================================================================
Developer: Exostenza
Technical information supplied by: m_h_w
Official discussion: https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/
Source info: https://old.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/
License: MIT (Provided "as is" without warranty. Use at your own risk.)

--------------------------------------------------------------------------------
1. OVERVIEW & REQUIREMENTS
--------------------------------------------------------------------------------
This native Windows (WPF, 64-bit) tool reduces NVIDIA App and Display Driver
logging and telemetry without requiring manual file or registry edits.

- OS / Privileges: Windows 10/11 (x64). Runs as Administrator (required for
  System Restore Points, HKLM registry edits, DriverStore files, and services).
- Safe by default: All file/registry edits are backed up and tracked in a
  persistent cross-session ledger so you can revert changes at any time.

--------------------------------------------------------------------------------
2. QUICK START
--------------------------------------------------------------------------------
1. Launch the app as Administrator.
2. Click "Create Restore Point" in the amber banner at the top of the Tasks
   tab. (Strongly recommended before making any changes.)
3. Choose your Target Scope (default: After-Install Only for live systems).
4. Review the task toggles (safe defaults are pre-enabled).
5. Click "RUN SELECTED".
6. Restart NVIDIA services when prompted (or reboot) to apply live changes.

--------------------------------------------------------------------------------
3. SAFETY & DIAGNOSTIC FEATURES (WHY THEY MATTER)
--------------------------------------------------------------------------------
- System Restore Point Banner (Tasks tab):
  Creates a Windows restore point before edits so you can recover the OS if a
  driver update or system change misbehaves. Temporarily bypasses Windows'
  24-hour restore point cooldown and restores the original setting afterward.
  "System Protection..." opens Windows settings if protection is disabled.

- Persistent Activity Log (Activity Log tab):
  Saved continuously to %LocalAppData%\NvidiaTelemetryReducer\NvidiaTelemetryReducer.log
  across all sessions using 24-hour timestamps. Records OS/runtime info, every
  file/registry before-and-after state, SHA-256 hashes, task counts, and full
  error details for easy troubleshooting.
  * Open Log File / Open Folder: Opens the log or data directory directly.
  * Copy Full Log: Copies the entire saved log file to your clipboard.
  * Clear View: Clears the screen only; saved logs & undo data stay intact.

- Undo All Tracked Changes (Activity Log tab):
  Reads %LocalAppData%\NvidiaTelemetryReducer\changes.json and reverts every
  tracked change across all sessions in reverse order (newest first).
  * Verifies SHA-256 file hashes before restoring so externally updated files
    (e.g., after a new driver install) are skipped instead of overwritten.
  * Restores exact registry value types and deletes newly created empty keys.

- Backups:
  Original copies of modified/deleted files and exported .reg keys are stored
  under %LocalAppData%\NvidiaTelemetryReducer\backups\<SessionId>\.

--------------------------------------------------------------------------------
4. TARGET SCOPE SETTINGS
--------------------------------------------------------------------------------
- After-Install Only (Default):
  Targets live NVIDIA folders (ProgramData, LocalAppData, Program Files,
  Program Files (x86), and DriverStore packages containing nv_disp.cat).

- Pre-Install Only:
  Targets an extracted NVIDIA driver/app installer folder (e.g., extracted
  with 7-Zip) before you run setup. Use "Browse..." to select the folder.

- Both (Pre-Install + Live System):
  Runs applicable tasks on both the selected extracted folder and live system.

--------------------------------------------------------------------------------
5. TASK REFERENCE
--------------------------------------------------------------------------------
[PRE / POST] - Work on both live systems and extracted installers.
  #1 CONF Files (Default: ON)
     Sets "LogLevel": 1-6 to 0 in NVIDIA App and driver .conf files.
  #2 JSON Files (Default: ON)
     Inserts "logLevel": 0 after "logSizeLimit" when missing in the same JSON
     object, and changes existing "LogLevel"/"logLevel": 1-6 to 0.
  #3 NVI Installer Files (Default: ON)
     Sets "LogLevel" value="1-6" to "0" while preserving UTF-8/UTF-16 encoding.
  #4 Display.NvContainer arguments.txt (Default: ON)
     Changes multiline -l <1-6> flags to -l 0 inside arguments.txt.
  #10 NvTelemetry.json Endpoint Override (Default: ON)
     Replaces prod.otel.kaizen.nvidia.com with 0.0.0.0 in NvTelemetry.json.
     No driver re-signing required. Leaves ops-gx.nvidia.com untouched.

[POST-ONLY] - Live system only (dimmed in Pre-Install Only mode).
  #5 NVIDIA App AI Server / MCP (Default: OFF)
     Backs up and removes McpServerPlugin.dll (under \Plugins\aiuser) and
     NvAppMcpServer.exe (under \McpServer).
  #6 Optional Driver Telemetry Plugins (Default: OFF)
     Targets _NvGSTPlugin, _NvTopps, and _DisplayDriverRAS. Leaves essential
     plugins (_NvMsgBusBroadcast.dll, NvProfileUpdaterPlugin.dll) intact.
     Modes:
       * DisableLoad Registry (Default): Sets DisableLoad=1 in both service
         registry paths without deleting files.
       * Delete Optional DLLs: Backs up and removes the 3 DLL files.
       * Both: Applies the registry flags and removes the 3 DLL files.
  #9 Post-Install Registry LogLevel (Default: ON)
     Sets LogLevel=0 for NvcDispCorePlugin and Watchdog, and updates
     Watchdog\Session Parameters (-r -l # -p -> -r -l 0 -p). Preferred over
     editing signed .inf files.

[PRE-ONLY] - Extracted installer only. Modifying .inf files invalidates
             NV_DISP.CAT signatures; you must re-sign to load on normal Windows.
  #7 INF Logging & Watchdog Patch (Default: OFF)
     Sets LogLevel DWORD to 0x00000000, adds missing LogLevel lines after
     LogFile entries in the same [Section], and patches -r -l # -p to 0.
  #8 INF Inert Flags (Default: OFF)
     Sets NvSupportNvtopps = 0 and NvSupportTelemetry = 0 in Display.Driver
     .inf files (noted as appearing inert in testing).

--------------------------------------------------------------------------------
6. SIDEBAR & OTHER TABS
--------------------------------------------------------------------------------
- Tasks: Restore point banner, target scope, and all 10 task toggles.
  Quick buttons: "Enable All", "Disable All", "Defaults", "Restart Services".
- Targets & Services: Shows live status of NVDisplay.ContainerLocalSystem and
  NvContainerLocalSystem, detected directories, and data/backup paths.
- Activity Log: Persistent log viewer, log file tools, and Undo All button.
- About & License: Credits, disclaimer, MIT license, and source/Guru3D links.
- Guru3D Discussion Thread (sidebar button): Opens the official forum thread
  in your default browser for support, feedback, and updates.

--------------------------------------------------------------------------------
7. NOTES & TROUBLESHOOTING
--------------------------------------------------------------------------------
- Driver updates overwrite live NVIDIA files and registry keys. Re-run this
  tool after updating drivers if you want the reductions re-applied.
- Locked files during Task #5 or #6 are skipped safely and logged. Restarting
  NVIDIA services or rebooting can help release locks.
- To report a bug, go to Activity Log -> "Copy Full Log" and paste it in the
  Guru3D thread.
================================================================================
