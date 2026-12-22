// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Diagnostics;
using System.Globalization;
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
    internal sealed class IssueReportWindow : Window
    {
        private readonly TelemetryEngine _engine;
        private readonly TargetScope _activeScope;
        private readonly string _preInstallPath;
        private readonly PluginCleanupMode _activePluginMode;
        private readonly string _sessionLogText;

        private readonly TextBox _descriptionBox;
        private readonly TextBox _stepsBox;
        private readonly CheckBox _scrubPathsCheck;
        private readonly CheckBox _includeSnapshotCheck;

        public string? SavedReportPath { get; private set; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public IssueReportWindow(
            TelemetryEngine engine,
            TargetScope activeScope,
            string preInstallPath,
            PluginCleanupMode activePluginMode,
            string sessionLogText)
        {
            _engine = engine;
            _activeScope = activeScope;
            _preInstallPath = preInstallPath;
            _activePluginMode = activePluginMode;
            _sessionLogText = sessionLogText;

            Title = $"Report Issue — {AppInfo.AppName} {AppInfo.AppVersion}";
            Width = 640;
            Height = 520;
            MinWidth = 520;
            MinHeight = 460;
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
                Text = "REPORT A PROBLEM",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("NvGreen")
            });
            headerStack.Children.Add(new TextBlock
            {
                Text = "Save a report (.txt)",
                FontSize = 17,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("TextPrimary"),
                Margin = new Thickness(0, 2, 0, 0)
            });
            header.Child = headerStack;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var bodyScroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            var body = new StackPanel { Margin = new Thickness(20, 14, 20, 14) };

            body.Children.Add(new TextBlock
            {
                Text = $"Makes a .txt with your NVTR version, Windows and .NET info, your settings, this session's log and the last 200 lines of nvtr.log. Attach it to a GitHub issue ({AppInfo.GitHubUrl}) or post it in the Guru3D thread.",
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            body.Children.Add(new TextBlock
            {
                Text = "WHAT'S WRONG? (OPTIONAL)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 0, 0, 5)
            });
            _descriptionBox = CreateMultiLineBox(96);
            body.Children.Add(_descriptionBox);

            body.Children.Add(new TextBlock
            {
                Text = "HOW TO MAKE IT HAPPEN (OPTIONAL)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 12, 0, 5)
            });
            _stepsBox = CreateMultiLineBox(76);
            body.Children.Add(_stepsBox);

            _scrubPathsCheck = new CheckBox
            {
                Content = "Hide my Windows username in file paths (do this if you're posting it publicly)",
                IsChecked = true,
                Foreground = (Brush)FindResource("TextPrimary"),
                FontSize = 12,
                Margin = new Thickness(0, 14, 0, 6)
            };
            body.Children.Add(_scrubPathsCheck);

            _includeSnapshotCheck = new CheckBox
            {
                Content = "Include NVIDIA driver, service and registry info (read only)",
                IsChecked = true,
                Foreground = (Brush)FindResource("TextPrimary"),
                FontSize = 12
            };
            body.Children.Add(_includeSnapshotCheck);

            bodyScroll.Content = body;
            Grid.SetRow(bodyScroll, 1);
            root.Children.Add(bodyScroll);

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(20, 0, 20, 16)
            };

            var copyBtn = new Button
            {
                Content = "Copy Report",
                Style = (Style)FindResource("NvSecondaryButton"),
                Margin = new Thickness(0, 0, 8, 0)
            };
            copyBtn.Click += CopyReport_Click;

            var saveBtn = new Button
            {
                Content = "Save Report (.txt)...",
                Style = (Style)FindResource("NvPrimaryButton"),
                Margin = new Thickness(0, 0, 8, 0)
            };
            saveBtn.Click += SaveReport_Click;

            var cancelBtn = new Button
            {
                Content = "Cancel",
                Style = (Style)FindResource("NvSecondaryButton"),
                IsCancel = true
            };
            cancelBtn.Click += (_, _) => Close();

            footer.Children.Add(copyBtn);
            footer.Children.Add(saveBtn);
            footer.Children.Add(cancelBtn);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            Content = root;
        }

        private TextBox CreateMultiLineBox(double height) => new()
        {
            Height = height,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalContentAlignment = VerticalAlignment.Top,
            Background = (Brush)FindResource("BgInput"),
            Foreground = (Brush)FindResource("TextPrimary"),
            CaretBrush = (Brush)FindResource("NvGreen"),
            BorderBrush = (Brush)FindResource("BorderStrong"),
            BorderThickness = new Thickness(1),
            FontFamily = (FontFamily)FindResource("UiFont"),
            FontSize = 12,
            Padding = new Thickness(8)
        };

        private string GenerateReport() => IssueReport.BuildIssueReport(
            _engine.Tasks,
            _engine.SessionId,
            _engine.SessionBackup,
            _activeScope,
            _preInstallPath,
            _activePluginMode,
            _sessionLogText,
            _descriptionBox.Text,
            _stepsBox.Text,
            _scrubPathsCheck.IsChecked == true,
            _includeSnapshotCheck.IsChecked == true);

        private void CopyReport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(GenerateReport());
                MessageBox.Show(this, "Report copied.", "Copied",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not copy report to clipboard: {ex.Message}", "Clipboard Error",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void SaveReport_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save NVTR Issue Diagnostic Report",
                Filter = "Text Files (*.txt)|*.txt|All Files (*.*)|*.*",
                FileName = $"NVTR_IssueReport_{AppInfo.AppVersion}_{DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}.txt"
            };

            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (!string.IsNullOrWhiteSpace(desktop) && Directory.Exists(desktop))
            {
                dlg.InitialDirectory = desktop;
            }

            if (dlg.ShowDialog(this) != true) return;

            try
            {
                string report = GenerateReport();
                File.WriteAllText(dlg.FileName, report, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                SavedReportPath = dlg.FileName;
                LogFile.TryAppendRawLogLine($"[INFO] Issue diagnostic report exported: {dlg.FileName}");

                var open = MessageBox.Show(this,
                    $"Saved to:\n{dlg.FileName}\n\nShow it in Explorer?",
                    "Report Saved",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (open == MessageBoxResult.Yes)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                            Arguments = $"/select,\"{dlg.FileName}\"",
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }

                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Failed to save report: {ex.Message}", "Save Error",
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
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