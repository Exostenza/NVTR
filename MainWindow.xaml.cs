// Developer: Exostenza | Technical information supplied by: m_h_w
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Navigation;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    public partial class MainWindow : Window
    {
        private readonly TelemetryEngine _engine = new();
        private readonly StringBuilder _viewLogBuffer = new();
        private readonly Dictionary<string, CheckBox> _taskToggles;
        private readonly Dictionary<string, Border> _taskCards;

        private TargetScope _scope = TargetScope.AfterInstallOnly;
        private PluginCleanupMode _pluginMode = PluginCleanupMode.DisableLoadOnly;
        private bool _isBusy;
        private bool _isClosing;
        private readonly bool _initialized;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public MainWindow() : this(null) { }

        public MainWindow(string? initialPreInstallPath)
        {
            InitializeComponent();

            _taskToggles = new Dictionary<string, CheckBox>
            {
                ["1"]  = Task1Toggle,
                ["2"]  = Task2Toggle,
                ["3"]  = Task3Toggle,
                ["4"]  = Task4Toggle,
                ["5"]  = Task5Toggle,
                ["6"]  = Task6Toggle,
                ["7"]  = Task7Toggle,
                ["8"]  = Task8Toggle,
                ["9"]  = Task9Toggle,
                ["10"] = Task10Toggle
            };

            _taskCards = new Dictionary<string, Border>
            {
                ["1"]  = Task1Card,
                ["2"]  = Task2Card,
                ["3"]  = Task3Card,
                ["4"]  = Task4Card,
                ["5"]  = Task5Card,
                ["6"]  = Task6Card,
                ["7"]  = Task7Card,
                ["8"]  = Task8Card,
                ["9"]  = Task9Card,
                ["10"] = Task10Card
            };

            _initialized = true;

            ConfigureAdminBadge();
            DataRootPathDetailText.Text = _engine.DataRoot;
            BackupPathDetailText.Text = _engine.SessionBackup;
            LogFilePathText.Text = $"Log File: {_engine.LogFilePath}";
            LogFilePathText.ToolTip = _engine.LogFilePath;
            FooterBackupText.Text = $"Data: {_engine.DataRoot}";

            if (!string.IsNullOrWhiteSpace(initialPreInstallPath) && Directory.Exists(initialPreInstallPath))
            {
                PreInstallPathBox.Text = Path.GetFullPath(initialPreInstallPath);
                ScopePreRadio.IsChecked = true;
            }

            LoadPersistentLogHistory();
            _engine.LogSessionStartupDiagnostics();
            AppendSessionStartupBannerToView();

            SyncUiFromTaskState();
            UpdateScopeVisuals();
            UpdateHeaderSubtitle();
            RefreshPendingChangesIndicator();
            _ = RefreshTargetsViewAsync();
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            try
            {
                IntPtr hwnd = new WindowInteropHelper(this).Handle;
                int dark = 1;
                DwmSetWindowAttribute(hwnd, 20, ref dark, sizeof(int));
                int captionColor = 0x00141414; // BGR for #141414
                DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            }
            catch { }
        }

        protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
        {
            _isClosing = true;
            _engine.AppendPersistentLog("Application closing.", LogSeverity.Info);
            base.OnClosing(e);
        }

        private void ConfigureAdminBadge()
        {
            if (TelemetryEngine.IsAdmin())
            {
                AdminBadgeText.Text = "ADMIN PRIVILEGES: YES";
                AdminBadgeText.Foreground = (Brush)FindResource("NvGreen");
                AdminBadgeBorder.Background = (Brush)FindResource("NvGreenSoft");
                AdminBadgeBorder.BorderBrush = (Brush)FindResource("NvGreen");
            }
            else
            {
                AdminBadgeText.Text = "ADMIN PRIVILEGES: NO";
                AdminBadgeText.Foreground = (Brush)FindResource("AccentWarn");
                AdminBadgeBorder.Background = (Brush)FindResource("AccentWarnBg");
                AdminBadgeBorder.BorderBrush = (Brush)FindResource("AccentWarn");
            }
        }

        private void LoadPersistentLogHistory()
        {
            var history = _engine.ReadRecentLogLines(1500, out bool truncated);
            if (truncated)
            {
                AppendLineToRichTextBox(
                    $"[INFO] Showing the most recent 1,500 lines from {_engine.LogFilePath}. Use 'Open Log File' or 'Copy Full Log' for complete history.",
                    LogSeverity.Header,
                    recordToDisk: false);
            }
            foreach (string line in history)
            {
                AppendLineToRichTextBox(line, InferSeverityFromLine(line), recordToDisk: false);
            }
        }

        private void AppendSessionStartupBannerToView()
        {
            string now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            AppendLineToRichTextBox(
                $"[{now}] [HDR] [S:{_engine.SessionId}] --- New Session ({AppInfo.AppName} v{AppInfo.Version} | Dev: {AppInfo.Developer} | Info: {AppInfo.InfoCredit}) ---",
                LogSeverity.Header,
                recordToDisk: false);
        }

        private static LogSeverity InferSeverityFromLine(string line)
        {
            if (line.Contains("[ERROR]", StringComparison.Ordinal)) return LogSeverity.Error;
            if (line.Contains("[WARN]", StringComparison.Ordinal)) return LogSeverity.Warning;
            if (line.Contains("[OK]", StringComparison.Ordinal)) return LogSeverity.Success;
            if (line.Contains("[HDR]", StringComparison.Ordinal)) return LogSeverity.Header;
            return LogSeverity.Info;
        }

        private void RefreshPendingChangesIndicator()
        {
            if (!_initialized) return;
            var (pending, reverted, sessions) = _engine.GetChangeCounts();

            UndoAllChangesButton.Content = $"Undo All Tracked Changes ({pending})";
            UndoAllChangesButton.IsEnabled = !_isBusy && pending > 0;
            PendingChangesBadgeText.Text = sessions > 0
                ? $"Pending undo: {pending} ({sessions} session(s))"
                : $"Pending undo: {pending}";
            PendingChangesBadgeBorder.ToolTip = $"Reverted historically: {reverted} | Ledger: {_engine.LedgerFilePath}";

            if (pending > 0)
            {
                PendingChangesBadgeBorder.Background = (Brush)FindResource("AccentWarnBg");
                PendingChangesBadgeBorder.BorderBrush = (Brush)FindResource("AccentWarn");
                PendingChangesBadgeText.Foreground = (Brush)FindResource("AccentWarn");
            }
            else
            {
                PendingChangesBadgeBorder.Background = (Brush)FindResource("BgCard");
                PendingChangesBadgeBorder.BorderBrush = (Brush)FindResource("BorderStrong");
                PendingChangesBadgeText.Foreground = (Brush)FindResource("TextSecondary");
            }
        }

        private void NavButton_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;

            TasksView.Visibility = TasksNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            TargetsView.Visibility = TargetsNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            LogView.Visibility = LogNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            AboutView.Visibility = AboutNav.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

            if (TasksNav.IsChecked == true) PageTitleText.Text = "Tasks";
            else if (TargetsNav.IsChecked == true)
            {
                PageTitleText.Text = "Targets & Services";
                _ = RefreshTargetsViewAsync();
            }
            else if (LogNav.IsChecked == true)
            {
                PageTitleText.Text = "Activity Log";
                RefreshPendingChangesIndicator();
            }
            else if (AboutNav.IsChecked == true) PageTitleText.Text = "About & License";

            UpdateHeaderSubtitle();
        }

        private void UpdateHeaderSubtitle()
        {
            if (!_initialized) return;
            int enabledCount = _engine.Tasks.Count(t => t.Enabled);
            string scopeLabel = _scope switch
            {
                TargetScope.AfterInstallOnly => "After-Install Only",
                TargetScope.PreInstallOnly   => "Pre-Install Only",
                TargetScope.Both             => "Both (Pre + Post)",
                _                            => _scope.ToString()
            };
            PageSubtitleText.Text = $"{enabledCount} of {_engine.Tasks.Count} tasks enabled  •  Scope: {scopeLabel}";
        }

        private void ScopeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;

            if (ScopePreRadio.IsChecked == true) _scope = TargetScope.PreInstallOnly;
            else if (ScopeBothRadio.IsChecked == true) _scope = TargetScope.Both;
            else _scope = TargetScope.AfterInstallOnly;

            UpdateScopeVisuals();
            UpdateHeaderSubtitle();
        }

        private void UpdateScopeVisuals()
        {
            if (!_initialized) return;

            string path = PreInstallPathBox.Text.Trim().Trim('"');
            bool hasValidPre = !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
            bool preNeeded = _scope is TargetScope.PreInstallOnly or TargetScope.Both;

            PreInstallWarningText.Visibility = (preNeeded && !hasValidPre) ? Visibility.Visible : Visibility.Collapsed;
            PreInstallCardBorder.BorderBrush = (preNeeded && !hasValidPre)
                ? (Brush)FindResource("AccentWarn")
                : (Brush)FindResource("BorderSubtle");

            foreach (var task in _engine.Tasks)
            {
                if (!_taskCards.TryGetValue(task.Id, out var card)) continue;

                bool activeForScope =
                    (!task.IsPreInstallOnly && !task.IsPostInstallOnly) ||
                    (task.IsPreInstallOnly && _scope is TargetScope.PreInstallOnly or TargetScope.Both) ||
                    (task.IsPostInstallOnly && _scope is TargetScope.AfterInstallOnly or TargetScope.Both);

                card.Opacity = activeForScope ? 1.0 : 0.50;
            }
        }

        private void PreInstallPathBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_initialized) return;
            UpdateScopeVisuals();
        }

        private void BrowsePreInstallButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "Select Extracted NVIDIA Driver / App Root Folder"
            };

            string current = PreInstallPathBox.Text.Trim().Trim('"');
            if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
            {
                dialog.InitialDirectory = current;
            }

            if (dialog.ShowDialog(this) == true)
            {
                PreInstallPathBox.Text = dialog.FolderName;
                if (_scope == TargetScope.AfterInstallOnly)
                {
                    ScopePreRadio.IsChecked = true;
                }
                _ = RefreshTargetsViewAsync();
            }
        }

        private void ClearPreInstallButton_Click(object sender, RoutedEventArgs e)
        {
            PreInstallPathBox.Text = "";
            if (_scope is TargetScope.PreInstallOnly or TargetScope.Both)
            {
                ScopeAfterRadio.IsChecked = true;
            }
            _ = RefreshTargetsViewAsync();
        }

        private void TaskToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!_initialized || sender is not CheckBox cb || cb.Tag is not string id) return;
            var task = _engine.Tasks.FirstOrDefault(t => t.Id == id);
            if (task != null)
            {
                task.Enabled = cb.IsChecked == true;
                UpdateHeaderSubtitle();
            }
        }

        private void PluginModeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;

            if (ModeDllRadio.IsChecked == true) _pluginMode = PluginCleanupMode.DeleteDllsOnly;
            else if (ModeBothRadio.IsChecked == true) _pluginMode = PluginCleanupMode.Both;
            else _pluginMode = PluginCleanupMode.DisableLoadOnly;
        }

        private void EnableAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var t in _engine.Tasks) t.Enabled = true;
            SyncUiFromTaskState();
        }

        private void DisableAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var t in _engine.Tasks) t.Enabled = false;
            SyncUiFromTaskState();
        }

        private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            var defaults = TelemetryEngine.CreateDefaultTasks().ToDictionary(t => t.Id, t => t.Enabled);
            foreach (var t in _engine.Tasks)
            {
                t.Enabled = defaults.TryGetValue(t.Id, out bool en) && en;
            }
            SyncUiFromTaskState();
        }

        private void SyncUiFromTaskState()
        {
            foreach (var t in _engine.Tasks)
            {
                if (_taskToggles.TryGetValue(t.Id, out var cb))
                {
                    cb.IsChecked = t.Enabled;
                }
            }
            UpdateHeaderSubtitle();
        }

        private void SetBusy(bool busy, string status)
        {
            _isBusy = busy;
            RunButton.IsEnabled = !busy;
            RestartServicesButton.IsEnabled = !busy;
            BrowsePreInstallButton.IsEnabled = !busy;
            ClearPreInstallButton.IsEnabled = !busy;
            RefreshTargetsButton.IsEnabled = !busy;
            CreateRestorePointButton.IsEnabled = !busy;
            OpenSystemProtectionButton.IsEnabled = !busy;
            ActivityProgressBar.IsIndeterminate = busy;
            StatusText.Text = status;
            RefreshPendingChangesIndicator();
        }

        private void AppendLog(string message, LogSeverity severity)
        {
            _engine.AppendPersistentLog(message, severity);
            if (_isClosing) return;

            Dispatcher.BeginInvoke(() =>
            {
                if (_isClosing) return;
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                string tag = severity switch
                {
                    LogSeverity.Success => "OK",
                    LogSeverity.Warning => "WARN",
                    LogSeverity.Error   => "ERROR",
                    LogSeverity.Header  => "HDR",
                    _                   => "INFO"
                };
                string formatted = $"[{stamp}] [{tag}] [S:{_engine.SessionId}] {message}";
                AppendLineToRichTextBox(formatted, severity, recordToDisk: false);

                if (_isBusy)
                {
                    StatusText.Text = message;
                }
            });
        }

        private void AppendLineToRichTextBox(string fullLine, LogSeverity severity, bool recordToDisk)
        {
            if (recordToDisk)
            {
                _engine.AppendPersistentLog(fullLine, severity);
            }

            _viewLogBuffer.AppendLine(fullLine);

            var colorBrush = severity switch
            {
                LogSeverity.Success => (Brush)FindResource("NvGreen"),
                LogSeverity.Warning => (Brush)FindResource("AccentWarn"),
                LogSeverity.Error   => (Brush)FindResource("AccentDangerText"),
                LogSeverity.Header  => (Brush)FindResource("AccentInfo"),
                _                   => (Brush)FindResource("TextPrimary")
            };

            var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
            p.Inlines.Add(new Run(fullLine) { Foreground = colorBrush });
            LogRichTextBox.Document.Blocks.Add(p);
            LogRichTextBox.ScrollToEnd();
        }

        private async void CreateRestorePointButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            SetBusy(true, "Creating Windows System Restore Point (this may take up to a minute)...");
            RestorePointStatusText.Text = "Status: Creating restore point via Windows System Restore...";
            RestorePointStatusText.Foreground = (Brush)FindResource("AccentWarn");

            RestorePointResult result;
            try
            {
                result = await Task.Run(() => _engine.CreateSystemRestorePoint(AppendLog));
            }
            finally
            {
                SetBusy(false, "Restore point operation finished.");
            }

            if (result.Success)
            {
                RestorePointStatusText.Text = $"Status: {result.Message} (\"{result.Description}\")";
                RestorePointStatusText.Foreground = (Brush)FindResource("NvGreen");
                StatusText.Text = result.Message;
                MessageBox.Show(
                    this,
                    $"{result.Message}\n\nDescription: {result.Description}",
                    "System Restore Point Created",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            RestorePointStatusText.Text = $"Status: Failed — {result.Message}";
            RestorePointStatusText.Foreground = (Brush)FindResource("AccentDangerText");

            if (result.ProtectionDisabled)
            {
                var choice = MessageBox.Show(
                    this,
                    "System Protection appears to be disabled on the system drive.\n\n" +
                    "Yes = Enable System Protection on the system drive and retry creating a restore point\n" +
                    "No = Open Windows System Protection settings (SystemPropertiesProtection.exe)\n" +
                    "Cancel = Dismiss\n\n" +
                    $"Details:\n{result.Diagnostics}",
                    "System Protection Disabled",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning);

                if (choice == MessageBoxResult.Yes)
                {
                    SetBusy(true, "Enabling System Protection and retrying restore point...");
                    var (enabledOk, enableOut) = await Task.Run(() => _engine.EnableSystemProtection(AppendLog));
                    if (enabledOk)
                    {
                        var retry = await Task.Run(() => _engine.CreateSystemRestorePoint(AppendLog));
                        SetBusy(false, retry.Message);
                        if (retry.Success)
                        {
                            RestorePointStatusText.Text = $"Status: {retry.Message} (\"{retry.Description}\")";
                            RestorePointStatusText.Foreground = (Brush)FindResource("NvGreen");
                            MessageBox.Show(this, retry.Message, "System Restore Point Created", MessageBoxButton.OK, MessageBoxImage.Information);
                        }
                        else
                        {
                            RestorePointStatusText.Text = $"Status: Failed — {retry.Message}";
                            RestorePointStatusText.Foreground = (Brush)FindResource("AccentDangerText");
                            MessageBox.Show(this, $"{retry.Message}\n\n{retry.Diagnostics}", "Restore Point Failed", MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                    }
                    else
                    {
                        SetBusy(false, "Failed to enable System Protection.");
                        MessageBox.Show(this, $"Could not enable System Protection automatically:\n\n{enableOut}", "System Protection Error", MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
                else if (choice == MessageBoxResult.No)
                {
                    OpenSystemProtectionButton_Click(sender, e);
                }
            }
            else
            {
                MessageBox.Show(
                    this,
                    $"{result.Message}\n\nDetails saved to {_engine.LogFilePath}:\n{result.Diagnostics}",
                    "Restore Point Failed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void OpenSystemProtectionButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                TelemetryEngine.OpenSystemProtectionDialog();
                AppendLog("[RP] Opened Windows System Protection settings (SystemPropertiesProtection.exe).", LogSeverity.Info);
            }
            catch (Exception ex)
            {
                AppendLog($"[RP] [ERROR] Failed to open SystemPropertiesProtection.exe: {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, ex.Message, "Unable to Open System Protection", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            var selected = _engine.Tasks.Where(t => t.Enabled).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Enable at least one task before running.", "No Tasks Selected",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            string prePath = PreInstallPathBox.Text.Trim().Trim('"');
            if (_scope == TargetScope.PreInstallOnly && (string.IsNullOrWhiteSpace(prePath) || !Directory.Exists(prePath)))
            {
                MessageBox.Show(this, "Select a valid Pre-Install extracted folder before running in Pre-Install Only mode.",
                    "Pre-Install Path Missing", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            bool needsAdmin = selected.Any(t =>
                t.RequiresAdmin && (_scope != TargetScope.PreInstallOnly || t.IsPostInstallOnly));

            if (needsAdmin && !TelemetryEngine.IsAdmin())
            {
                MessageBox.Show(this,
                    "One or more selected tasks require Administrator privileges. Restart this executable as Administrator or disable post-install/registry tasks.",
                    "Administrator Required", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var options = new RunOptions
            {
                Scope = _scope,
                PreInstallPath = prePath,
                PluginMode = _pluginMode,
                SelectedTasks = selected
            };

            LogNav.IsChecked = true;
            SetBusy(true, "Running selected tasks...");

            RunSummary? summary = null;
            try
            {
                summary = await Task.Run(() => _engine.Execute(options, AppendLog));
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Unhandled failure: {ex.GetType().FullName}: {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, ex.Message, "Execution Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false, "Completed.");
                RefreshPendingChangesIndicator();
                _ = RefreshTargetsViewAsync();
            }

            if (summary != null && summary.LiveSystemModified)
            {
                RestartBannerBorder.Visibility = Visibility.Visible;
                var result = MessageBox.Show(this,
                    "Live system files or registry keys were modified.\n\nRestart NVDisplay.ContainerLocalSystem and NvContainerLocalSystem now?",
                    "Restart NVIDIA Services",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes)
                {
                    await RestartServicesAsync();
                }
            }
        }

        private async void UndoAllChangesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            var (pending, _, sessions) = _engine.GetChangeCounts();
            if (pending == 0)
            {
                MessageBox.Show(this, "There are no pending tracked changes to undo.", "Nothing to Undo",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var confirm = MessageBox.Show(
                this,
                $"Revert all {pending} pending tracked change(s) across {sessions} session(s) in reverse order?\n\n" +
                "Files modified externally (e.g., after a driver update) will be skipped and logged rather than overwritten.",
                "Undo All Tracked Changes",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (confirm != MessageBoxResult.Yes) return;

            SetBusy(true, "Reverting tracked changes...");
            UndoSummary? summary = null;
            try
            {
                summary = await Task.Run(() => _engine.UndoAllTrackedChanges(AppendLog));
            }
            catch (Exception ex)
            {
                AppendLog($"[UNDO] [ERROR] Unhandled rollback error: {ex.GetType().FullName}: {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, ex.Message, "Undo Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false, "Undo finished.");
                RefreshPendingChangesIndicator();
                _ = RefreshTargetsViewAsync();
            }

            if (summary != null)
            {
                if (summary.LiveSystemModified)
                {
                    RestartBannerBorder.Visibility = Visibility.Visible;
                }

                string msg =
                    $"Restored: {summary.Restored}\n" +
                    $"Already original: {summary.AlreadyOriginal}\n" +
                    $"Skipped (external change / missing): {summary.SkippedExternal}\n" +
                    $"Failed: {summary.Failed}\n\n" +
                    $"Full details logged to:\n{_engine.LogFilePath}";

                MessageBox.Show(
                    this,
                    msg,
                    "Undo Summary",
                    MessageBoxButton.OK,
                    summary.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

                if (summary.LiveSystemModified)
                {
                    var restart = MessageBox.Show(
                        this,
                        "Live system files or registry keys were reverted.\n\nRestart NVDisplay.ContainerLocalSystem and NvContainerLocalSystem now?",
                        "Restart NVIDIA Services",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);
                    if (restart == MessageBoxResult.Yes)
                    {
                        await RestartServicesAsync();
                    }
                }
            }
        }

        private async void RestartServicesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            LogNav.IsChecked = true;
            await RestartServicesAsync();
        }

        private async Task RestartServicesAsync()
        {
            SetBusy(true, "Restarting NVIDIA services...");
            try
            {
                await Task.Run(() => _engine.RestartNvidiaServices(AppendLog));
                RestartBannerBorder.Visibility = Visibility.Collapsed;
            }
            finally
            {
                SetBusy(false, "Service restart finished.");
                _ = RefreshTargetsViewAsync();
            }
        }

        private async void RefreshTargetsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            await RefreshTargetsViewAsync();
            StatusText.Text = "Targets and service status refreshed.";
        }

        private async Task RefreshTargetsViewAsync()
        {
            string prePath = PreInstallPathBox.Text.Trim().Trim('"');
            try
            {
                var data = await Task.Run(() => (
                    DispStatus: TelemetryEngine.GetServiceStatus("NVDisplay.ContainerLocalSystem"),
                    AppStatus: TelemetryEngine.GetServiceStatus("NvContainerLocalSystem"),
                    AfterRoots: TelemetryEngine.GetAfterInstallRoots(),
                    PreDirs: TelemetryEngine.GetPreInstallDisplayDriverDirs(prePath)
                ));

                if (_isClosing) return;

                ServiceDisplayStatusText.Text = data.DispStatus;
                ServiceDisplayStatusText.Foreground = data.DispStatus == "RUNNING"
                    ? (Brush)FindResource("NvGreen")
                    : (Brush)FindResource("TextSecondary");

                ServiceAppStatusText.Text = data.AppStatus;
                ServiceAppStatusText.Foreground = data.AppStatus == "RUNNING"
                    ? (Brush)FindResource("NvGreen")
                    : (Brush)FindResource("TextSecondary");

                AfterInstallListPanel.Children.Clear();
                if (data.AfterRoots.Count == 0)
                {
                    AfterInstallListPanel.Children.Add(new TextBlock
                    {
                        Text = "No NVIDIA after-install directories found on this system.",
                        Foreground = (Brush)FindResource("TextMuted"),
                        FontSize = 12
                    });
                }
                else
                {
                    foreach (string dir in data.AfterRoots)
                    {
                        AfterInstallListPanel.Children.Add(new TextBlock
                        {
                            Text = $"•  {dir}",
                            FontFamily = (FontFamily)FindResource("MonoFont"),
                            FontSize = 11.5,
                            Foreground = (Brush)FindResource("TextPrimary"),
                            Margin = new Thickness(0, 2, 0, 2),
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                }

                PreInstallListPanel.Children.Clear();
                if (string.IsNullOrWhiteSpace(prePath))
                {
                    PreInstallListPanel.Children.Add(new TextBlock
                    {
                        Text = "No Pre-Install folder selected.",
                        Foreground = (Brush)FindResource("TextMuted"),
                        FontSize = 12
                    });
                }
                else if (data.PreDirs.Count == 0)
                {
                    PreInstallListPanel.Children.Add(new TextBlock
                    {
                        Text = $"No Display.Driver subfolder detected under {prePath}.",
                        Foreground = (Brush)FindResource("AccentWarn"),
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    foreach (string dir in data.PreDirs)
                    {
                        PreInstallListPanel.Children.Add(new TextBlock
                        {
                            Text = $"•  {dir}",
                            FontFamily = (FontFamily)FindResource("MonoFont"),
                            FontSize = 11.5,
                            Foreground = (Brush)FindResource("TextPrimary"),
                            Margin = new Thickness(0, 2, 0, 2),
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[WARN] Failed to refresh targets view: {ex.Message}", LogSeverity.Warning);
            }
        }

        private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_engine.DataRoot);
                Process.Start(new ProcessStartInfo
                {
                    FileName = _engine.DataRoot,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Could not open data folder '{_engine.DataRoot}': {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, ex.Message, "Open Folder Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void OpenLogFileButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Directory.CreateDirectory(_engine.DataRoot);
                if (!File.Exists(_engine.LogFilePath))
                {
                    File.WriteAllText(_engine.LogFilePath, "", new UTF8Encoding(false));
                }
                Process.Start(new ProcessStartInfo
                {
                    FileName = _engine.LogFilePath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Could not open log file '{_engine.LogFilePath}': {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, ex.Message, "Open Log File Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopyLogButton_Click(object sender, RoutedEventArgs e)
        {
            string fullText = _engine.ReadFullLogFileText();
            if (string.IsNullOrEmpty(fullText))
            {
                fullText = _viewLogBuffer.ToString();
            }

            if (fullText.Length > 0)
            {
                Clipboard.SetText(fullText);
                StatusText.Text = $"Full persistent log copied to clipboard ({fullText.Length:N0} chars).";
            }
            else
            {
                StatusText.Text = "Log is empty.";
            }
        }

        private void ClearLogButton_Click(object sender, RoutedEventArgs e)
        {
            _viewLogBuffer.Clear();
            LogRichTextBox.Document.Blocks.Clear();
            StatusText.Text = "Log view cleared (saved log file and undo history preserved).";
        }

        private void OpenGuru3dButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(AppInfo.Guru3dUrl);
        }

        private void SourceLink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            OpenUrl(e.Uri.AbsoluteUri);
            e.Handled = true;
        }

        private void OpenUrl(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Could not open URL '{url}': {ex.Message}", LogSeverity.Error);
                MessageBox.Show(this, $"Could not open browser for:\n{url}\n\n{ex.Message}", "Open Link Failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }
}