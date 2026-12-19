// Developer: Exostenza | Technical information supplied by: m_w_h
using System;
using System.Diagnostics;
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

            Title = $"Report Issue — {TelemetryEngine.AppName} {TelemetryEngine.AppVersion}";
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
                Text = "DIAGNOSTIC EXPORT",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("NvGreen")
            });
            headerStack.Children.Add(new TextBlock
            {
                Text = "Export Issue Report (.txt)",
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
                Text = $"Creates a plain-text diagnostic file containing version {TelemetryEngine.AppVersion}, OS/.NET info, active and saved settings, the current session log, and the last 200 lines of nvtr.log so issues can be diagnosed and patched. Submit it via GitHub ({TelemetryEngine.GitHubUrl}) or the Guru3D thread.",
                FontSize = 12,
                Foreground = (Brush)FindResource("TextSecondary"),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 14)
            });

            body.Children.Add(new TextBlock
            {
                Text = "WHAT IS NOT WORKING? (OPTIONAL)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 0, 0, 5)
            });
            _descriptionBox = CreateMultiLineBox(96);
            body.Children.Add(_descriptionBox);

            body.Children.Add(new TextBlock
            {
                Text = "STEPS TO REPRODUCE (OPTIONAL)",
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = (Brush)FindResource("TextMuted"),
                Margin = new Thickness(0, 12, 0, 5)
            });
            _stepsBox = CreateMultiLineBox(76);
            body.Children.Add(_stepsBox);

            _scrubPathsCheck = new CheckBox
            {
                Content = "Scrub Windows username from file paths (recommended before sharing publicly)",
                IsChecked = true,
                Foreground = (Brush)FindResource("TextPrimary"),
                FontSize = 12,
                Margin = new Thickness(0, 14, 0, 6)
            };
            body.Children.Add(_scrubPathsCheck);

            _includeSnapshotCheck = new CheckBox
            {
                Content = "Include read-only NVIDIA driver, service, and NVTR registry snapshot",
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

        private string GenerateReport() => _engine.BuildIssueReport(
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
                MessageBox.Show(this, "Diagnostic report copied to clipboard.", "Copied",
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
                FileName = $"NVTR_IssueReport_{TelemetryEngine.AppVersion}_{DateTime.Now:yyyyMMdd_HHmmss}.txt"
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
                TelemetryEngine.TryAppendRawLogLine($"[INFO] Issue diagnostic report exported: {dlg.FileName}");

                var open = MessageBox.Show(this,
                    $"Report saved to:\n{dlg.FileName}\n\nOpen folder with this file selected?",
                    "Report Saved",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (open == MessageBoxResult.Yes)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "explorer.exe",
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
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int captionColor = 0x00141414;
                DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            }
            catch { }
        }
    }
}