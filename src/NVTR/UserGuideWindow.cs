// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class UserGuideWindow : Window
    {
        private static readonly string GuideTitle = $"NVTR EXOSTENZA EDITION™ ({AppInfo.AppVersion}) — USER GUIDE & FEATURES OVERVIEW";

        // Replace this text verbatim if embedding an updated external USER_GUIDE.txt.
        public static readonly string UserGuideText = $"""
{GuideTitle}

---------------------------

1. QUICK START (BASIC MODE)

- Launch as Administrator (required for live-system changes).
- Stay on "Basic Mode" (the top tab on the left).
- Click "Enable Basic Settings".
   This selects After-Install Only, saves the 7 safest defaults, backs up
   every modified file and registry key first, stops running NVIDIA services
   (which can lock files), applies changes (temporarily elevating to
   TrustedInstaller rights when modifying DriverStore\FileRepository), and
   restarts those NVIDIA services automatically when done.
- A driver or NVIDIA App update puts these files back, so run it again
  after updating either.
- To go back, click "Undo All Changes" on Basic Mode or Tasks. The Activity
  Log shows what it restored.
   
----------------------------

2. TARGET SCOPES (TASKS TAB)

- After-Install Only (Live System): Patches installed NVIDIA files/registry.
- Pre-Install Only (Extracted Installer): Patches an extracted driver/app
  folder (e.g., extracted with 7-Zip) before installation.
- Both: Runs against the extracted folder and the live system together.

----------------------------------------

3. TASK REFERENCE (DEFAULTS: 7 OF 9 ON)

Logging Configuration (PRE/POST)
-  #1 CONF Files (Default: ON)
     Replaces "LogLevel": 1-6 with 0 in NVIDIA .CONF files.
-  #2 JSON Files (Default: ON)
     Inserts "logLevel": 0 after "logSizeLimit" when missing in the same
     object, and replaces "LogLevel"/"logLevel": 1-6 with 0.
-  #3 NVI Installer Files (Default: ON)
     Replaces "LogLevel" value="1-6" with "0" (preserves UTF-16/UTF-8).
-  #4 Display.NvContainer arguments.txt (Default: ON, Admin)
     Replaces multiline -l <1-6> entries with -l 0 (CRLF-safe). When
     targeting DriverStore\FileRepository, temporarily elevates to
     TrustedInstaller rights to avoid Access Denied errors.

Component Removal, Plugins & Post-Install Registry (POST-ONLY, Admin)
-  #5 NVIDIA App AI Server / MCP (Default: OFF)
     Removes Plugins\aiuser\McpServerPlugin.dll and McpServer\NvAppMcpServer.exe
     (backed up before deletion).
-  #6 Optional Driver Telemetry Plugins (Default: ON — DisableLoad mode)
     Targets _NvGSTPlugin, _NvTopps and _DisplayDriverRAS. Leaves
     _NvMsgBusBroadcast.dll and NvProfileUpdaterPlugin.dll intact.
     With _NvTopps stopped, NVIDIA App's Automatic Tuning never finishes
     loading and the Performance tab takes about 10 seconds to show its
     numbers (based on Brian's tests with an RTX 3070 and driver 621.47).
     If you use Automatic Tuning, undo all changes, turn off "Stop _NvTopps
     too" in #6 and run the tasks again from the Tasks page.
     Modes: DisableLoad Registry (default, reversible, no DLL deletion),
     Delete Optional DLLs, or Both.
-  #9 Post-Install Registry LogLevel (Default: ON)
     Sets LogLevel=0 under NvcDispCorePlugin and Watchdog, and updates
     Watchdog\Session Parameters (-r -l # -p -> -r -l 0 -p). Avoids editing
     signed .INF files.

Pre-Install .INF Patching (PRE-ONLY — RE-SIGN REQUIRED)
-  #7 INF Logging & Watchdog Patch (Default: OFF)
     Sets LogLevel DWORD to 0x00000000, inserts missing LogLevel lines after
     LogFile entries, and patches -r -l # -p to 0. Requires re-signing
     NV_DISP.CAT before installing.

Network Telemetry Endpoint (PRE/POST, Admin)
-  #10 Telemetry Endpoint Override (Default: ON)
      Replaces prod.otel.kaizen.nvidia.com with 0.0.0.0 in NvTelemetry.json and
      NVIDIA App's www\assets\config\config.json.
      Does not alter ops-gx.nvidia.com. No re-signing required.

---------------------------------

4. SERVICE HANDLING & TRUSTEDINSTALLER

- Native Service Control: NVIDIA service status checks and start/stop/restart
  operations use .NET ServiceController directly instead of calling sc.exe.
- Automatic Stop & Restart: Running NVIDIA services (NVDisplay.ContainerLocalSystem
  and NvContainerLocalSystem) can lock files, so they are automatically stopped
  before live-system tasks run and started again afterward.
- TrustedInstaller Elevation: Files under C:\Windows\System32\DriverStore\FileRepository
  are owned by NT SERVICE\TrustedInstaller and cannot be modified with Admin rights
  alone. NVTR temporarily impersonates TrustedInstaller only for writes/deletes
  under that path and reverts immediately afterward.
	  
---------------------------------

5. SAVED SETTINGS, BACKUPS & LOGS

- Settings file:   %LocalAppData%\NvidiaTelemetryReducer\settings.json
  Every toggle, scope, Task #6 mode, and pre-install path change saves
  automatically and reloads on next launch.
- Persistent log:  %LocalAppData%\NvidiaTelemetryReducer\nvtr.log
  Uses 24-hour timestamps and rotates to nvtr.old.log above 2 MB.
- Backups:         %LocalAppData%\NvidiaTelemetryReducer\backups\<yyyyMMdd_HHmmss>\
  Original files are copied under files\ and registry exports under reg\
  before modification. Run the app as Administrator and click
  "Open Backup Folder" (bottom left) to inspect or restore originals.
  Backups from older versions (kept in %Temp%\NvidiaLogReducer_Backup)
  are copied here on first launch. The old folder is left as is.
  
---------------------

6. REPORTING AN ISSUE

Open "Activity Log" and click "Report Issue...". Enter an optional summary
and repro steps, keep "Hide my Windows username in file paths" checked if
sharing publicly, and save the generated .txt report. Submit it on:
- GitHub: https://github.com/NVTR-Dev/NVTR
- Guru3D: https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/

---------------------------

7. ATTRIBUTION & DISCLAIMER

Developed by Exostenza and Brian (indep-arg) | Technical information: m_w_h
Original source: https://www.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/
Provided "as is" without warranty under the GNU GPL v3 (see LICENSE and NOTICE). Always keep backups
and avoid editing .INF files unless you plan to re-sign NV_DISP.CAT.
""";

        // Lines rendered in bold in the in-app RichTextBox while keeping UserGuideText plain for Copy/Save.
        internal static readonly HashSet<string> BoldLines = new(StringComparer.Ordinal)
        {
            GuideTitle,
            "1. QUICK START (BASIC MODE)",
            "2. TARGET SCOPES (TASKS TAB)",
            "3. TASK REFERENCE (DEFAULTS: 7 OF 9 ON)",
            "Logging Configuration (PRE/POST)",
            "Component Removal, Plugins & Post-Install Registry (POST-ONLY, Admin)",
            "Pre-Install .INF Patching (PRE-ONLY — RE-SIGN REQUIRED)",
            "Network Telemetry Endpoint (PRE/POST, Admin)",
            "4. SERVICE HANDLING & TRUSTEDINSTALLER",
            "5. SAVED SETTINGS, BACKUPS & LOGS",
            "6. REPORTING AN ISSUE",
            "7. ATTRIBUTION & DISCLAIMER"
        };

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public UserGuideWindow()
        {
            Title = $"User Guide — {AppInfo.AppName} {AppInfo.AppVersion}";
            Width = 780;
            Height = 640;
            MinWidth = 560;
            MinHeight = 420;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = (Brush)FindResource("BgBase");
            Foreground = (Brush)FindResource("TextPrimary");
            FontFamily = (FontFamily)FindResource("UiFont");

            var root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new Border
            {
                Background = (Brush)FindResource("BgHeader"),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(20, 14, 20, 14)
            };
            var headerStack = new StackPanel();
            headerStack.Children.Add(new TextBlock
            {
                Text = "IN-APP USER GUIDE",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("NvGreen")
            });
            headerStack.Children.Add(new TextBlock
            {
                Text = $"{AppInfo.AppName} {AppInfo.AppVersion}",
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            header.Child = headerStack;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var guideBorder = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A)),
                BorderBrush = (Brush)FindResource("BorderSubtle"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(2),
                Margin = new Thickness(18, 14, 18, 12)
            };
            var guideBox = new RichTextBox
            {
                Document = BuildGuideDocument(UserGuideText),
                IsReadOnly = true,
                IsUndoEnabled = false,
                IsDocumentEnabled = false,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A)),
                Foreground = (Brush)FindResource("TextPrimary"),
                CaretBrush = (Brush)FindResource("TextPrimary"),
                BorderThickness = new Thickness(0),
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 12,
                Padding = new Thickness(0)
            };
            guideBorder.Child = guideBox;
            Grid.SetRow(guideBorder, 1);
            root.Children.Add(guideBorder);

            var footer = new DockPanel
            {
                Margin = new Thickness(18, 0, 18, 16)
            };
            var rightButtons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(rightButtons, Dock.Right);

            var copyBtn = new Button
            {
                Content = "Copy Guide",
                Style = (Style)FindResource("NvSecondaryButton"),
                Margin = new Thickness(0, 0, 8, 0)
            };
            copyBtn.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(UserGuideText);
                    MessageBox.Show(this, "User guide copied to clipboard.", "Copied",
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, $"Could not copy to clipboard: {ex.Message}", "Clipboard Error",
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };

            var saveBtn = new Button
            {
                Content = "Save .txt Copy...",
                Style = (Style)FindResource("NvSecondaryButton"),
                Margin = new Thickness(0, 0, 8, 0)
            };
            saveBtn.Click += (_, _) =>
            {
                var dlg = new SaveFileDialog
                {
                    Title = "Save User Guide",
                    Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                    FileName = $"NVTR_USER_GUIDE_{AppInfo.AppVersion}.txt"
                };
                if (dlg.ShowDialog(this) == true)
                {
                    try
                    {
                        File.WriteAllText(dlg.FileName, UserGuideText, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(this, $"Failed to save file: {ex.Message}", "Save Error",
                            MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            };

            var closeBtn = new Button
            {
                Content = "Close",
                Style = (Style)FindResource("NvPrimaryButton"),
                IsCancel = true
            };
            closeBtn.Click += (_, _) => Close();

            rightButtons.Children.Add(copyBtn);
            rightButtons.Children.Add(saveBtn);
            rightButtons.Children.Add(closeBtn);
            footer.Children.Add(rightButtons);

            footer.Children.Add(new TextBlock
            {
                Text = "Offline copy, always matches this version.",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);
            Content = root;
        }

        private FlowDocument BuildGuideDocument(string text)
        {
            var doc = new FlowDocument
            {
                PagePadding = new Thickness(14),
                TextAlignment = TextAlignment.Left,
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 12,
                Foreground = (Brush)FindResource("TextPrimary")
            };

            var paragraph = new Paragraph
            {
                Margin = new Thickness(0)
            };

            string[] lines = text.Replace("\r\n", "\n").Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0)
                {
                    paragraph.Inlines.Add(new LineBreak());
                }

                string line = lines[i];
                if (BoldLines.Contains(line))
                {
                    paragraph.Inlines.Add(new Bold(new Run(line)));
                }
                else if (line.Length > 0)
                {
                    paragraph.Inlines.Add(new Run(line));
                }
            }

            doc.Blocks.Add(paragraph);
            return doc;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                // Title bar colors are cosmetic: an older Windows just ignores them, so the result is dropped.
                _ = DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int captionColor = 0x00141414;
                _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            }
            catch { }
        }
    }
}