// Developer: Exostenza | Technical information supplied by: m_w_h
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    internal sealed class UserGuideWindow : Window
    {
        // Replace this text verbatim if embedding an updated external USER_GUIDE.txt.
        public const string UserGuideText = """
NVTR EXOSTENZA EDITION™ (v0.0.3) — USER GUIDE & FEATURES OVERVIEW
================================================================================

1. QUICK START (BASIC MODE)
---------------------------
1. Launch as Administrator (required for live-system changes).
2. Stay on "Basic Mode" (the top tab on the left).
3. Click "Enable Basic Settings".
   This selects After-Install Only, saves the 7 safest defaults, backs up
   every modified file and registry key first, runs them, and prompts to
   restart NVIDIA services when done.

2. TARGET SCOPES (TASKS TAB)
----------------------------
- After-Install Only (Live System): Patches installed NVIDIA files/registry.
- Pre-Install Only (Extracted Installer): Patches an extracted driver/app
  folder (e.g., extracted with 7-Zip) before installation.
- Both: Runs against the extracted folder and the live system together.

3. TASK REFERENCE (DEFAULTS: 7 OF 10 ON)
----------------------------------------
Logging Configuration (PRE/POST)
  #1 CONF Files (Default: ON)
     Replaces "LogLevel": 1-6 with 0 in NVIDIA .CONF files.
  #2 JSON Files (Default: ON)
     Inserts "logLevel": 0 after "logSizeLimit" when missing in the same
     object, and replaces "LogLevel"/"logLevel": 1-6 with 0.
  #3 NVI Installer Files (Default: ON)
     Replaces "LogLevel" value="1-6" with "0" (preserves UTF-16/UTF-8).
  #4 Display.NvContainer arguments.txt (Default: ON, Admin)
     Replaces multiline -l <1-6> entries with -l 0 (CRLF-safe).

Component Removal, Plugins & Post-Install Registry (POST-ONLY, Admin)
  #5 NVIDIA App AI Server / MCP (Default: OFF)
     Removes Plugins\aiuser\McpServerPlugin.dll and McpServer\NvAppMcpServer.exe
     (backed up before deletion).
  #6 Optional Driver Telemetry Plugins (Default: ON — DisableLoad mode)
     Targets _NvGSTPlugin, _NvTopps, and _DisplayDriverRAS. Leaves
     _NvMsgBusBroadcast.dll and NvProfileUpdaterPlugin.dll intact.
     Modes: DisableLoad Registry (default, reversible, no DLL deletion),
     Delete Optional DLLs, or Both.
  #9 Post-Install Registry LogLevel (Default: ON)
     Sets LogLevel=0 under NvcDispCorePlugin and Watchdog, and updates
     Watchdog\Session Parameters (-r -l # -p -> -r -l 0 -p). Avoids editing
     signed .INF files.

Pre-Install .INF Patching (PRE-ONLY — RE-SIGN REQUIRED)
  #7 INF Logging & Watchdog Patch (Default: OFF)
     Sets LogLevel DWORD to 0x00000000, inserts missing LogLevel lines after
     LogFile entries, and patches -r -l # -p to 0. Requires re-signing
     NV_DISP.CAT before installing.
  #8 INF Inert Flags (Default: OFF)
     Sets NvSupportNvtopps=0 and NvSupportTelemetry=0 (noted as appearing
     inert). Requires re-signing NV_DISP.CAT.

Network Telemetry Endpoint (PRE/POST, Admin)
  #10 NvTelemetry.json Endpoint Override (Default: ON)
      Replaces prod.otel.kaizen.nvidia.com with 0.0.0.0 in NvTelemetry.json.
      Does not alter ops-gx.nvidia.com. No re-signing required.

4. SAVED SETTINGS, BACKUPS & LOGS
---------------------------------
- Settings file:   %LocalAppData%\NvidiaTelemetryReducer\settings.json
  Every toggle, scope, Task #6 mode, and pre-install path change saves
  automatically and reloads on next launch.
- Persistent log:  %LocalAppData%\NvidiaTelemetryReducer\nvtr.log
  Uses 24-hour timestamps and rotates to nvtr.old.log above 2 MB.
- Backups:         %Temp%\NvidiaLogReducer_Backup\<yyyyMMdd_HHmmss>\
  Original files are copied under files\ and registry exports under reg\
  before modification. Run the app as Administrator and click
  "Open Backup Folder" (bottom left) to inspect or restore originals.

5. REPORTING AN ISSUE
---------------------
Open "Activity Log" and click "Report Issue...". Enter an optional summary
and repro steps, leave "Scrub Windows username from file paths" checked if
sharing publicly, and save the generated .txt report. Submit it on:
- GitHub: https://github.com/Exostenza/NVTR
- Guru3D: https://forums.guru3d.com/threads/nvidia-telemetry-logging-reducer.462827/

6. ATTRIBUTION & DISCLAIMER
---------------------------
Developer: Exostenza | Technical documentation: m_w_h
Original source: https://old.reddit.com/r/nvidia/comments/1ya4riv/game_ready_studio_driver_62147_faqdiscussion/19u49wxxko6w2/
Provided "as is" under the MIT License without warranty. Always keep backups
and avoid editing .INF files unless you plan to re-sign NV_DISP.CAT.
""";

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public UserGuideWindow()
        {
            Title = $"User Guide — {TelemetryEngine.AppName} {TelemetryEngine.AppVersion}";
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
                Text = $"{TelemetryEngine.AppName} {TelemetryEngine.AppVersion}",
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
            var guideBox = new TextBox
            {
                Text = UserGuideText,
                IsReadOnly = true,
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalContentAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Color.FromRgb(0x0A, 0x0A, 0x0A)),
                Foreground = (Brush)FindResource("TextPrimary"),
                BorderThickness = new Thickness(0),
                FontFamily = (FontFamily)FindResource("MonoFont"),
                FontSize = 12,
                Padding = new Thickness(14)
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
                    FileName = $"NVTR_USER_GUIDE_{TelemetryEngine.AppVersion}.txt"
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
                Text = "Embedded offline copy — always matches this build.",
                FontSize = 11,
                Foreground = (Brush)FindResource("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Center
            });

            Grid.SetRow(footer, 2);
            root.Children.Add(footer);
            Content = root;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int captionColor = 0x00141414;
                DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            }
            catch { }
        }
    }
}