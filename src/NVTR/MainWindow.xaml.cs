// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.Collections.Generic;
using System.ComponentModel;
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
using System.Windows.Threading;
using Microsoft.Win32;

namespace NvidiaTelemetryReducer
{
    public partial class MainWindow : Window
    {
        private readonly TelemetryEngine _engine = new();
        private readonly StringBuilder _logBuffer = new();
        private readonly Dictionary<string, CheckBox> _taskToggles;
        private readonly Dictionary<string, Border> _taskCards;
        private readonly DispatcherTimer _prePathSaveTimer;

        private TargetScope _scope = TargetScope.AfterInstallOnly;
        private PluginCleanupMode _pluginMode = PluginCleanupMode.DisableLoadOnly;
        private bool _stopNvTopps = true;
        private bool _isBusy;
        private bool _restorePointCreated;
        private bool _suppressSettingsSave = true;
        private bool _settingsDirty;
        private readonly bool _initialized;
        private bool _ledgerWarningShown;
        private readonly bool _checkOldHistory;
        private readonly string? _lastVersion;
        private string? _lastDriver;

        // Set by App when the startup diagnostics found changes.json damaged and parked it.
        internal string? StartupLedgerSetAside { get; set; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public MainWindow() : this(null) { }

        public MainWindow(string? initialPreInstallPath)
        {
            InitializeComponent();
            Title = $"{AppInfo.AppName} {AppInfo.AppVersion}";
            SidebarVersionText.Text = AppInfo.AppVersion;

            _taskToggles = new Dictionary<string, CheckBox>
            {
                ["1"]  = Task1Toggle,
                ["2"]  = Task2Toggle,
                ["3"]  = Task3Toggle,
                ["4"]  = Task4Toggle,
                ["5"]  = Task5Toggle,
                ["6"]  = Task6Toggle,
                ["7"]  = Task7Toggle,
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
                ["9"]  = Task9Card,
                ["10"] = Task10Card
            };

            _prePathSaveTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(350)
            };
            _prePathSaveTimer.Tick += (_, _) =>
            {
                _prePathSaveTimer.Stop();
                SaveSettings();
            };

            // Load persisted settings before wiring up change handlers
            var saved = SettingsStore.LoadSettings(out bool existedOnDisk, out string? loadWarning);
            _lastVersion = existedOnDisk ? saved.LastAppVersion : null;
            // Settings that couldn't be read don't say which version it was, and saving now would replace them.
            _checkOldHistory = string.IsNullOrWhiteSpace(loadWarning) && CleanStart.ShouldCheck(_lastVersion, AppInfo.AppVersion);
            _engine.ApplyTaskStates(saved.TaskEnabledStates);
            _scope = saved.Scope;
            _pluginMode = saved.PluginMode;
            _stopNvTopps = !saved.KeepNvTopps;
            _lastDriver = saved.LastDriver;
            PreInstallPathBox.Text = saved.PreInstallPath;

            if (!string.IsNullOrWhiteSpace(initialPreInstallPath) && Directory.Exists(initialPreInstallPath))
            {
                PreInstallPathBox.Text = Path.GetFullPath(initialPreInstallPath);
                _scope = TargetScope.PreInstallOnly;
            }

            SyncScopeRadiosFromState();
            SyncPluginModeRadiosFromState();
            SyncUiFromTaskState();

            _initialized = true;
            _suppressSettingsSave = false;

            ConfigureAdminBadge();
            BackupPathDetailText.Text = _engine.SessionBackup;
            SettingsPathDetailText.Text = $"Settings: {SettingsStore.GetSettingsFilePath()}";
            LogPathDetailText.Text = $"Log file: {LogFile.GetDefaultLogFilePath()}";
            FooterBackupPath.Text = _engine.SessionBackup;

            UpdateTask6ModePanelState();
            UpdateScopeVisuals();
            UpdateNavUi();
            RefreshTargetsView();

            if (!string.IsNullOrWhiteSpace(loadWarning))
            {
                AppendLog($"[WARN] {loadWarning}", LogSeverity.Warning);
            }
            else if (existedOnDisk)
            {
                AppendLog($"Loaded saved settings from {SettingsStore.GetSettingsFilePath()} (Scope: {_scope}, Task #6 Mode: {_pluginMode}).", LogSeverity.Info);
            }
            else
            {
                AppendLog($"Initialized default settings ({AppInfo.AppVersion}; Task #6 Default: ON, DisableLoadOnly).", LogSeverity.Info);
            }

            MigrateLegacyBackups();
            UpdateUndoButton();
        }

        private void MigrateLegacyBackups()
        {
            try
            {
                int copied = DataPaths.MigrateLegacyTempBackups();
                if (copied > 0)
                {
                    AppendLog($"[INFO] Copied {copied} backup session(s) from an older NVTR version to {DataPaths.BackupRoot}. " +
                              "These runs can't be undone automatically, but the original files are in that folder.", LogSeverity.Info);
                }
            }
            catch (Exception ex)
            {
                // Old backups stay where they are, so a failed copy loses nothing. It just retries next launch.
                AppendLog($"[WARN] Could not copy old backups from {DataPaths.LegacyTempBackupRoot}: {ex.Message}", LogSeverity.Warning);
            }
        }

        protected override void OnContentRendered(EventArgs e)
        {
            base.OnContentRendered(e);
            if (_ledgerWarningShown) return;
            _ledgerWarningShown = true;

            // The startup diagnostics normally park it first; the engine's own load is the fallback.
            string? aside = StartupLedgerSetAside;
            string? message = NewerLedgerMessage();
            string title = message == null ? "Undo history set aside" : "Newer NVTR needed";
            if (message != null)
            {
                // Already in the log, the startup diagnostics put it there.
            }
            else if (aside != null)
            {
                message = StartupDiagnostics.FormatLedgerSetAsideWarning(aside, DataPaths.BackupRoot);
            }
            else if (_engine.Ledger.LastSetAside is { } late)
            {
                message = StartupDiagnostics.FormatLedgerSetAsideWarning(late, DataPaths.BackupRoot);
                AppendLog("[WARN] " + message, LogSeverity.Warning);
            }
            Dispatcher.BeginInvoke(() => AskOnLaunch(message, title));
        }

        // One at a time, and the services first: until they run, parts of NVIDIA's software don't work.
        private async void AskOnLaunch(string? ledgerMessage, string title)
        {
            await OfferServiceStartAsync();

            if (ledgerMessage != null) MessageBox.Show(this, ledgerMessage, title, MessageBoxButton.OK, MessageBoxImage.Warning);
            else if (_checkOldHistory) OfferCleanStart();
            else OfferReapply();
        }

        private async Task OfferServiceStartAsync()
        {
            if (_isBusy || !Elevation.IsAdmin()) return;
            try
            {
                var left = NvidiaServiceControl.FindLeftStopped();
                if (left.Count == 0) return;

                AppendLog($"[WARN] Still stopped since an earlier run: {string.Join(", ", left)}.", LogSeverity.Warning);
                var answer = MessageBox.Show(this, StoppedServices.Question(left), "NVIDIA services stopped",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (answer != MessageBoxResult.Yes)
                {
                    NvidiaServiceControl.ForgetLeftStopped();
                    return;
                }

                bool running = false;
                SetBusy(true, "Starting NVIDIA services...");
                try
                {
                    running = await Task.Run(() => NvidiaServiceControl.StartNvidiaServices(AppendLog, left));
                }
                finally
                {
                    SetBusy(false, running ? "NVIDIA services started." : "Some NVIDIA services didn't start.");
                    RefreshTargetsView();
                }
                if (!running)
                {
                    MessageBox.Show(this, "Some services didn't start, the Activity Log says which ones. Restarting Windows usually fixes it.",
                        "NVIDIA services stopped", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[WARN] Couldn't check if NVIDIA services were left stopped: {ex.Message}", LogSeverity.Warning);
                LogFile.TryAppendCrashLog("OfferServiceStartAsync", ex);
            }
        }

        private async void OfferCleanStart()
        {
            if (_isBusy) return;
            try
            {
                SetBusy(true, "Checking changes from the older version...");
                HistoryReport report;
                try
                {
                    report = await Task.Run(_engine.CheckHistory);
                }
                finally
                {
                    SetBusy(false, "Ready.");
                }

                foreach (var item in report.Items.Where(i => i.State == HistoryState.Problem))
                {
                    AppendLog($"[WARN] #{item.Entry.Sequence} can't be undone: {item.Why} ('{item.Target}').", LogSeverity.Warning);
                }

                // Saves the new version number, so this only comes up once whatever the answer is.
                SaveSettings();

                if (CleanStart.Question(report) is { } question)
                {
                    var answer = MessageBox.Show(this, question, "Start clean?", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    if (answer == MessageBoxResult.Yes && await ReadyToUndoAsync())
                    {
                        await RunUndoAsync("\n\nNow pick your tasks and apply them again.");
                    }
                }
                else if (CleanStart.UntrackedNote(_lastVersion, report) is { } note)
                {
                    MessageBox.Show(this, note, "Updated from an older NVTR", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                AppendLog($"[WARN] Couldn't check the changes from the older version: {ex.Message}", LogSeverity.Warning);
                LogFile.TryAppendCrashLog("OfferCleanStart", ex);
            }
        }

        private async void OfferReapply()
        {
            if (_isBusy) return;
            try
            {
                string? driver = SystemInfo.ReadNvidiaDriverVersion();
                if (DriverUpdate.Question(_lastDriver, driver, DriverUpdate.TasksToReapply(_engine.Tasks)) is not { } question) return;

                AppendLog($"NVIDIA driver changed since the last run: {_lastDriver} -> {driver}.", LogSeverity.Info);
                var answer = MessageBox.Show(this, question, "NVIDIA driver changed", MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (answer == MessageBoxResult.Yes)
                {
                    // A finished run saves the new driver. If this one gets cancelled, it asks again next time.
                    await ExecuteSelectedTasksAsync("Reapply", reapply: true);
                    return;
                }
                _lastDriver = driver;
                SaveSettings();
            }
            catch (Exception ex)
            {
                AppendLog($"[WARN] Couldn't offer to apply your tasks again: {ex.Message}", LogSeverity.Warning);
                LogFile.TryAppendCrashLog("OfferReapply", ex);
            }
        }

        private string? NewerLedgerMessage()
        {
            try
            {
                _engine.Ledger.Load();
            }
            catch (NewerLedgerException ex)
            {
                return ex.Message;
            }
            catch
            {
                // Anything else shows up where the ledger actually gets used.
            }
            return null;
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
                int captionColor = 0x00141414; // BGR for #141414
                _ = DwmSetWindowAttribute(hwnd, 35, ref captionColor, sizeof(int));
            }
            catch { }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            // Closing now would kill the run before it starts NVIDIA's services again.
            if (_isBusy)
            {
                e.Cancel = true;
                MessageBox.Show(this,
                    "NVTR is still working. It'll finish in a moment and start NVIDIA's services again.",
                    "Still working",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (_prePathSaveTimer.IsEnabled || _settingsDirty)
            {
                _prePathSaveTimer.Stop();
                SaveSettings();
            }
            base.OnClosing(e);
        }

        private void SaveSettings()
        {
            if (!_initialized || _suppressSettingsSave) return;
            _prePathSaveTimer.Stop();

            var settings = new AppSettings
            {
                Scope = _scope,
                PreInstallPath = PreInstallPathBox.Text.Trim().Trim('"'),
                PluginMode = _pluginMode,
                KeepNvTopps = !_stopNvTopps,
                LastDriver = _lastDriver,
                TaskEnabledStates = _engine.SnapshotTaskStates()
            };

            if (SettingsStore.SaveSettings(settings, out string? error))
            {
                _settingsDirty = false;
            }
            else if (!string.IsNullOrWhiteSpace(error))
            {
                AppendLog($"[WARN] {error}", LogSeverity.Warning);
            }
        }

        private void SyncScopeRadiosFromState()
        {
            ScopeAfterRadio.IsChecked = _scope == TargetScope.AfterInstallOnly;
            ScopePreRadio.IsChecked = _scope == TargetScope.PreInstallOnly;
            ScopeBothRadio.IsChecked = _scope == TargetScope.Both;
        }

        private void SyncPluginModeRadiosFromState()
        {
            ModeRegRadio.IsChecked = _pluginMode == PluginCleanupMode.DisableLoadOnly;
            ModeDllRadio.IsChecked = _pluginMode == PluginCleanupMode.DeleteDllsOnly;
            ModeBothRadio.IsChecked = _pluginMode == PluginCleanupMode.Both;
            StopNvToppsToggle.IsChecked = _stopNvTopps;
        }

        private void UpdateTask6ModePanelState()
        {
            bool task6On = Task6Toggle.IsChecked == true;
            Task6ModePanel.IsEnabled = !_isBusy && task6On;
            Task6ModePanel.Opacity = task6On ? 1.0 : 0.45;
        }

        private void ConfigureAdminBadge()
        {
            if (Elevation.IsAdmin())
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

        private void NavButton_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;
            UpdateNavUi();
        }

        private void UpdateNavUi()
        {
            bool onBasic = BasicNav.IsChecked == true;
            bool onTasks = TasksNav.IsChecked == true;
            bool onTargets = TargetsNav.IsChecked == true;
            bool onLog = LogNav.IsChecked == true;
            bool onAbout = AboutNav.IsChecked == true;

            BasicView.Visibility = onBasic ? Visibility.Visible : Visibility.Collapsed;
            TasksView.Visibility = onTasks ? Visibility.Visible : Visibility.Collapsed;
            TargetsView.Visibility = onTargets ? Visibility.Visible : Visibility.Collapsed;
            LogView.Visibility = onLog ? Visibility.Visible : Visibility.Collapsed;
            AboutView.Visibility = onAbout ? Visibility.Visible : Visibility.Collapsed;

            RunButton.Visibility = onBasic ? Visibility.Collapsed : Visibility.Visible;
            UndoAllTasksButton.Visibility = onTasks ? Visibility.Visible : Visibility.Collapsed;

            if (onBasic) PageTitleText.Text = "Basic Mode";
            else if (onTasks) PageTitleText.Text = "Tasks";
            else if (onTargets) { PageTitleText.Text = "Targets & Services"; RefreshTargetsView(); }
            else if (onLog) PageTitleText.Text = "Activity Log";
            else if (onAbout) PageTitleText.Text = "About & License";

            UpdateHeaderSubtitle();
        }

        private void UpdateHeaderSubtitle()
        {
            if (!_initialized) return;
            if (BasicNav.IsChecked == true)
            {
                PageSubtitleText.Text = "Safe defaults in one click";
                return;
            }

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

        private void GoToTasksButton_Click(object sender, RoutedEventArgs e)
        {
            TasksNav.IsChecked = true;
        }

        private void ScopeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;

            if (ScopePreRadio.IsChecked == true) _scope = TargetScope.PreInstallOnly;
            else if (ScopeBothRadio.IsChecked == true) _scope = TargetScope.Both;
            else _scope = TargetScope.AfterInstallOnly;

            UpdateScopeVisuals();
            UpdateHeaderSubtitle();

            if (!_suppressSettingsSave)
            {
                _settingsDirty = true;
                SaveSettings();
            }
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
            if (!_suppressSettingsSave)
            {
                _settingsDirty = true;
                _prePathSaveTimer.Stop();
                _prePathSaveTimer.Start();
            }
        }

        private void PreInstallPathBox_LostFocus(object sender, RoutedEventArgs e)
        {
            if (!_initialized || _suppressSettingsSave) return;
            if (_prePathSaveTimer.IsEnabled || _settingsDirty)
            {
                SaveSettings();
            }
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
                _suppressSettingsSave = true;
                try
                {
                    PreInstallPathBox.Text = dialog.FolderName;
                    if (_scope == TargetScope.AfterInstallOnly)
                    {
                        _scope = TargetScope.PreInstallOnly;
                        ScopePreRadio.IsChecked = true;
                    }
                }
                finally
                {
                    _suppressSettingsSave = false;
                }

                _settingsDirty = true;
                SaveSettings();
                UpdateScopeVisuals();
                UpdateHeaderSubtitle();
                RefreshTargetsView();
            }
        }

        private void ClearPreInstallButton_Click(object sender, RoutedEventArgs e)
        {
            _suppressSettingsSave = true;
            try
            {
                PreInstallPathBox.Text = "";
                if (_scope == TargetScope.PreInstallOnly || _scope == TargetScope.Both)
                {
                    _scope = TargetScope.AfterInstallOnly;
                    ScopeAfterRadio.IsChecked = true;
                }
            }
            finally
            {
                _suppressSettingsSave = false;
            }

            _settingsDirty = true;
            SaveSettings();
            UpdateScopeVisuals();
            UpdateHeaderSubtitle();
            RefreshTargetsView();
        }

        private void TaskToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!_initialized || sender is not CheckBox cb || cb.Tag is not string id) return;
            var task = _engine.Tasks.FirstOrDefault(t => t.Id == id);
            if (task != null)
            {
                task.Enabled = cb.IsChecked == true;
                if (id == "6")
                {
                    UpdateTask6ModePanelState();
                }
                UpdateHeaderSubtitle();
                _settingsDirty = true;
                SaveSettings();
            }
        }

        private void PluginModeRadio_Checked(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;

            if (ModeDllRadio.IsChecked == true) _pluginMode = PluginCleanupMode.DeleteDllsOnly;
            else if (ModeBothRadio.IsChecked == true) _pluginMode = PluginCleanupMode.Both;
            else _pluginMode = PluginCleanupMode.DisableLoadOnly;

            if (!_suppressSettingsSave)
            {
                _settingsDirty = true;
                SaveSettings();
            }
        }

        private void StopNvToppsToggle_Changed(object sender, RoutedEventArgs e)
        {
            if (!_initialized) return;
            _stopNvTopps = StopNvToppsToggle.IsChecked == true;
            if (!_suppressSettingsSave)
            {
                _settingsDirty = true;
                SaveSettings();
            }
        }

        private void EnableAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var t in _engine.Tasks) t.Enabled = true;
            SyncUiFromTaskState();
            UpdateTask6ModePanelState();
            _settingsDirty = true;
            SaveSettings();
        }

        private void DisableAllButton_Click(object sender, RoutedEventArgs e)
        {
            foreach (var t in _engine.Tasks) t.Enabled = false;
            SyncUiFromTaskState();
            UpdateTask6ModePanelState();
            _settingsDirty = true;
            SaveSettings();
        }

        private void ResetDefaultsButton_Click(object sender, RoutedEventArgs e)
        {
            _suppressSettingsSave = true;
            try
            {
                _engine.ApplyBasicDefaults();
                _pluginMode = PluginCleanupMode.DisableLoadOnly;
                _stopNvTopps = true;
                SyncPluginModeRadiosFromState();
                SyncUiFromTaskState();
                UpdateTask6ModePanelState();
            }
            finally
            {
                _suppressSettingsSave = false;
            }

            _settingsDirty = true;
            SaveSettings();
            StatusText.Text = "Defaults restored.";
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
            BasicEnableButton.IsEnabled = !busy;
            RunButton.IsEnabled = !busy;
            RestartServicesButton.IsEnabled = !busy;
            BrowsePreInstallButton.IsEnabled = !busy;
            ClearPreInstallButton.IsEnabled = !busy;
            RefreshTargetsButton.IsEnabled = !busy;
            CreateRestorePointBasicButton.IsEnabled = !busy;
            CreateRestorePointTasksButton.IsEnabled = !busy;
            OpenSystemProtectionBasicButton.IsEnabled = !busy;
            OpenSystemProtectionTasksButton.IsEnabled = !busy;
            EnableAllButton.IsEnabled = !busy;
            DisableAllButton.IsEnabled = !busy;
            ResetDefaultsButton.IsEnabled = !busy;
            ScopeAfterRadio.IsEnabled = !busy;
            ScopePreRadio.IsEnabled = !busy;
            ScopeBothRadio.IsEnabled = !busy;
            PreInstallPathBox.IsEnabled = !busy;

            foreach (var cb in _taskToggles.Values)
            {
                cb.IsEnabled = !busy;
            }

            UpdateTask6ModePanelState();
            UpdateUndoButton();
            ActivityProgressBar.IsIndeterminate = busy;
            StatusText.Text = status;
        }

        private void UpdateUndoButton()
        {
            int pending = 0;
            try
            {
                pending = _engine.Ledger.Counts().Pending;
            }
            catch (Exception ex)
            {
                AppendLog($"[WARN] Couldn't read the change ledger: {ex.Message}", LogSeverity.Warning);
            }
            foreach (var button in new[] { UndoAllBasicButton, UndoAllTasksButton })
            {
                button.Content = $"Undo All Changes ({pending})";
                button.IsEnabled = !_isBusy && pending > 0;
            }
        }

        private void AppendLog(string message, LogSeverity severity)
        {
            LogFile.TryAppendRawLogLine(message);

            Dispatcher.BeginInvoke(() =>
            {
                string stamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture); // UI text: user's own clock format
                string line = $"[{stamp}] {message}";
                _logBuffer.AppendLine(line);

                var colorBrush = severity switch
                {
                    LogSeverity.Success => (Brush)FindResource("NvGreen"),
                    LogSeverity.Warning => (Brush)FindResource("AccentWarn"),
                    LogSeverity.Error   => (Brush)FindResource("AccentDanger"),
                    LogSeverity.Header  => (Brush)FindResource("AccentInfo"),
                    _                   => (Brush)FindResource("TextPrimary")
                };

                var p = new Paragraph { Margin = new Thickness(0, 1, 0, 1) };
                p.Inlines.Add(new Run($"[{stamp}] ") { Foreground = (Brush)FindResource("TextMuted") });
                p.Inlines.Add(new Run(message) { Foreground = colorBrush });
                LogRichTextBox.Document.Blocks.Add(p);
                LogRichTextBox.ScrollToEnd();

                if (_isBusy)
                {
                    StatusText.Text = message;
                }
            });
        }

        private async void BasicEnableButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            _suppressSettingsSave = true;
            try
            {
                _scope = TargetScope.AfterInstallOnly;
                _pluginMode = PluginCleanupMode.DisableLoadOnly;
                _stopNvTopps = true;
                _engine.ApplyBasicDefaults();
                SyncScopeRadiosFromState();
                SyncPluginModeRadiosFromState();
                SyncUiFromTaskState();
                UpdateTask6ModePanelState();
                UpdateScopeVisuals();
            }
            finally
            {
                _suppressSettingsSave = false;
            }

            _settingsDirty = true;
            SaveSettings();
            ShowBasicResult("Settings saved, not applied yet.", "TextSecondary");

            if (!Elevation.IsAdmin())
            {
                MessageBox.Show(this,
                    "Your settings are saved, but applying them needs admin rights. Run NVTR as administrator and click Enable Basic Settings again.",
                    "Admin rights needed",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            await ExecuteSelectedTasksAsync("Basic Mode");
        }

        private void ShowBasicResult(string text, string brushKey)
        {
            BasicLastActionText.Text = text;
            BasicLastActionText.Foreground = (Brush)FindResource(brushKey);
        }

        private static string TimeNow() => DateTime.Now.ToString("HH:mm:ss", CultureInfo.CurrentCulture);

        private async void RunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (_prePathSaveTimer.IsEnabled || _settingsDirty)
            {
                SaveSettings();
            }
            await ExecuteSelectedTasksAsync("Tasks");
        }

        // reapply only touches what's installed, even if the saved scope points at an extracted installer.
        private async Task ExecuteSelectedTasksAsync(string sourceLabel, bool reapply = false)
        {
            var scope = reapply ? TargetScope.AfterInstallOnly : _scope;
            var selected = reapply
                ? DriverUpdate.TasksToReapply(_engine.Tasks)
                : _engine.Tasks.Where(t => t.Enabled).ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show(this, "Turn on at least one task first.", "Nothing selected",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // Checked here so nobody answers all the other questions first. Execute checks it again.
            if (NewerLedgerMessage() is { } newer)
            {
                AppendLog("[ERROR] Not running: " + newer, LogSeverity.Error);
                MessageBox.Show(this, newer, "Newer NVTR needed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string prePath = PreInstallPathBox.Text.Trim().Trim('"');
            if (scope == TargetScope.PreInstallOnly && (string.IsNullOrWhiteSpace(prePath) || !Directory.Exists(prePath)))
            {
                MessageBox.Show(this, "Pick the extracted installer folder first, Pre-Install Only needs it.",
                    "No folder picked", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (scope is TargetScope.PreInstallOnly or TargetScope.Both &&
                !string.IsNullOrWhiteSpace(prePath) && Directory.Exists(prePath))
            {
                // Reads the DriverStore folder list, so off the UI thread.
                string? refusal = await Task.Run(() => _engine.WhyPreInstallRefused(prePath));
                if (refusal != null)
                {
                    AppendLog($"[ERROR] Pre-install folder refused: {refusal}.", LogSeverity.Error);
                    MessageBox.Show(this,
                        $"That folder can't be used: {refusal}. Pick the folder you extracted the NVIDIA installer to.",
                        "Wrong folder", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            bool needsAdmin = selected.Any(t =>
                t.RequiresAdmin && (scope != TargetScope.PreInstallOnly || t.IsPostInstallOnly));

            if (needsAdmin && !Elevation.IsAdmin())
            {
                MessageBox.Show(this,
                    "Some of the selected tasks need admin rights. Run NVTR as administrator, or turn off the post-install and registry tasks.",
                    "Admin rights needed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (scope != TargetScope.PreInstallOnly && !await WaitForNvidiaAppsClosedAsync())
            {
                return;
            }

            // Pre-install only edits an extracted folder, a restore point wouldn't cover anything there.
            if (!_restorePointCreated && scope != TargetScope.PreInstallOnly)
            {
                var ask = MessageBox.Show(this,
                    "Create a restore point first? (recommended)\n\n" +
                    "Yes: create one, then run.\nNo: run without one.\nCancel: don't run.",
                    "System Restore Point",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Question);

                if (ask == MessageBoxResult.Cancel) return;
                if (ask == MessageBoxResult.Yes)
                {
                    var rp = await CreateRestorePointAsync();
                    if (!rp.Success)
                    {
                        var goOn = MessageBox.Show(this,
                            $"The restore point wasn't created:\n{rp.Message}\n\nRun anyway without one?",
                            "System Restore Point",
                            MessageBoxButton.YesNo,
                            MessageBoxImage.Warning);
                        if (goOn != MessageBoxResult.Yes) return;
                    }
                }
            }

            var options = new RunOptions
            {
                Scope = scope,
                PreInstallPath = prePath,
                PluginMode = _pluginMode,
                StopNvTopps = _stopNvTopps,
                SelectedTasks = selected
            };

            LogNav.IsChecked = true;
            SetBusy(true, $"Running {sourceLabel} tasks...");

            RunSummary? summary = null;
            try
            {
                summary = await Task.Run(() => _engine.Execute(options, AppendLog));
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Unhandled failure: {ex.Message}", LogSeverity.Error);
                LogFile.TryAppendCrashLog($"ExecuteSelectedTasksAsync ({sourceLabel})", ex);
                MessageBox.Show(this, ex.Message, "Execution Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false, summary == null ? "Stopped by an error, see the Activity Log." : $"Finished: {summary.Counts}.");
                RefreshTargetsView();
            }

            if (summary == null)
            {
                ShowBasicResult("Stopped by an error, see the Activity Log.", "AccentWarn");
                return;
            }

            var counts = summary.Counts;
            ShowBasicResult($"Last run at {TimeNow()}: {counts}.", counts.HasProblems ? "AccentWarn" : "NvGreen");
            if (scope != TargetScope.PreInstallOnly && counts.Changed + counts.AlreadySet > 0 &&
                SystemInfo.ReadNvidiaDriverVersion() is { } driver)
            {
                _lastDriver = driver;
                SaveSettings();
            }

            if (counts.ProblemText() is { } problems)
            {
                MessageBox.Show(this, problems, "Finished with problems", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            if (summary.LiveSystemModified && !summary.ServicesRestarted)
            {
                await OfferServiceRestartAsync();
            }
        }

        // Asks until they're closed or the user gives up. We don't kill them: the user might have unsaved stuff open.
        private async Task<bool> WaitForNvidiaAppsClosedAsync()
        {
            var open = NvidiaApps.FindOpenNvidiaApps();
            while (true)
            {
                if (open.Count == 0) return true;

                var answer = MessageBox.Show(this,
                    $"Please close {string.Join(" and ", open)} first.\n\n" +
                    "NVTR changes files they use, and while they're open they can lock them or write their own settings back over the changes.\n\n" +
                    "Close them, then click OK. Cancel stops here.",
                    "Close NVIDIA apps first",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Information);

                if (answer != MessageBoxResult.OK)
                {
                    AppendLog($"Stopped: {string.Join(" and ", open)} still open.", LogSeverity.Warning);
                    return false;
                }

                // Busy while waiting, so a second click can't start another run meanwhile.
                SetBusy(true, "Waiting for NVIDIA apps to close...");
                try { open = await NvidiaApps.WaitForNvidiaAppsToClose(TimeSpan.FromSeconds(5)); }
                finally { SetBusy(false, "Ready."); }
            }
        }

        private async Task OfferServiceRestartAsync()
        {
            RestartBannerBorder.Visibility = Visibility.Visible;
            var result = MessageBox.Show(this,
                "Files or registry values changed.\n\nRestart the NVIDIA services now?",
                "Restart NVIDIA services",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (result == MessageBoxResult.Yes)
            {
                await RestartServicesAsync();
            }
        }

        private async void UndoAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            int pending = _engine.Ledger.Counts().Pending;
            if (pending == 0 || !await ReadyToUndoAsync()) return;

            var confirm = MessageBox.Show(this,
                $"Undo {pending} tracked change(s)?\n\n" +
                "Files and registry values go back to how they were before NVTR changed them, newest first. " +
                "Anything that changed since NVTR wrote it (a new driver, a manual edit) is skipped, not overwritten.",
                "Undo All Changes",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            await RunUndoAsync();
        }

        private async Task<bool> ReadyToUndoAsync()
        {
            if (!Elevation.IsAdmin())
            {
                MessageBox.Show(this,
                    "Undo changes NVIDIA files and registry values, so it needs admin rights. Run NVTR as administrator and try again.",
                    "Admin rights needed", MessageBoxButton.OK, MessageBoxImage.Warning);
                return false;
            }
            return await WaitForNvidiaAppsClosedAsync();
        }

        private async Task RunUndoAsync(string whatNext = "")
        {
            LogNav.IsChecked = true;
            SetBusy(true, "Undoing tracked changes...");

            UndoSummary? summary = null;
            try
            {
                summary = await Task.Run(() => _engine.UndoAllTrackedChanges(AppendLog));
            }
            catch (Exception ex)
            {
                AppendLog($"[ERROR] Undo failed: {ex.Message}", LogSeverity.Error);
                LogFile.TryAppendCrashLog("RunUndoAsync", ex);
                MessageBox.Show(this, ex.Message, "Undo Error", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                SetBusy(false, "Undo finished.");
                RefreshTargetsView();
            }

            if (summary == null) return;

            // Undone on purpose, so the next driver update has nothing to offer.
            _lastDriver = null;
            SaveSettings();

            // Otherwise Basic Mode keeps showing the run that was just undone.
            int notRestored = summary.SkippedExternal + summary.Failed;
            ShowBasicResult(
                $"Undone at {TimeNow()}: {summary.Restored} restored, {summary.SkippedExternal} skipped, {summary.Failed} failed.",
                notRestored > 0 ? "AccentWarn" : "TextSecondary");

            string result = $"Restored {summary.Restored}. Already original {summary.AlreadyOriginal}. " +
                            $"Skipped {summary.SkippedExternal} (changed since NVTR wrote them). Failed {summary.Failed}.";
            if (notRestored > 0)
            {
                result += "\n\nThe Activity Log has the details for each one.";
            }
            MessageBox.Show(this, result + whatNext, "Undo Finished", MessageBoxButton.OK,
                summary.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

            if (summary.LiveSystemModified && !summary.ServicesRestarted)
            {
                await OfferServiceRestartAsync();
            }
        }

        private async void CreateRestorePointButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            await CreateRestorePointAsync();
        }

        private async Task<RestorePointResult> CreateRestorePointAsync()
        {
            SetRestorePointStatus("Status: making one, Windows can take a minute...", "AccentWarn");
            SetBusy(true, "Creating system restore point...");

            RestorePointResult result;
            try
            {
                result = await Task.Run(() => RestorePoint.Create(AppendLog));
            }
            finally
            {
                SetBusy(false, "Restore point step finished.");
            }

            if (result.Success)
            {
                _restorePointCreated = true;
                SetRestorePointStatus($"Status: {result.Message}", "NvGreen");
                return result;
            }

            SetRestorePointStatus($"Status: couldn't make one. {result.Message}", "AccentDangerText");

            if (result.ProtectionDisabled)
            {
                var open = MessageBox.Show(this,
                    "System Protection looks turned off for the system drive, so Windows can't create a restore point.\n\n" +
                    "Open System Protection settings to turn it on?",
                    "System Protection Is Off",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                if (open == MessageBoxResult.Yes)
                {
                    OpenSystemProtection();
                }
            }

            return result;
        }

        private void SetRestorePointStatus(string text, string brushKey)
        {
            var brush = (Brush)FindResource(brushKey);
            foreach (var label in new[] { RestorePointStatusBasicText, RestorePointStatusTasksText })
            {
                label.Text = text;
                label.Foreground = brush;
            }
        }

        private void OpenSystemProtectionButton_Click(object sender, RoutedEventArgs e) => OpenSystemProtection();

        private void OpenSystemProtection()
        {
            try
            {
                RestorePoint.OpenSystemProtectionDialog();
            }
            catch (Exception ex)
            {
                AppendLog($"[RP] Could not open System Protection settings: {ex.Message}", LogSeverity.Warning);
                MessageBox.Show(this, ex.Message, "Open System Protection Failed", MessageBoxButton.OK, MessageBoxImage.Error);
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
                await Task.Run(() => NvidiaServiceControl.RestartNvidiaServices(AppendLog));
                RestartBannerBorder.Visibility = Visibility.Collapsed;
            }
            finally
            {
                SetBusy(false, "Service restart finished.");
                RefreshTargetsView();
            }
        }

        private void RefreshTargetsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            RefreshTargetsView();
            StatusText.Text = "Refreshed.";
        }

        private void RefreshTargetsView()
        {
            string dispStatus = NvidiaServiceControl.GetServiceStatus("NVDisplay.ContainerLocalSystem");
            string appStatus = NvidiaServiceControl.GetServiceStatus("NvContainerLocalSystem");

            ServiceDisplayStatusText.Text = dispStatus;
            ServiceDisplayStatusText.Foreground = string.Equals(dispStatus, "Running", StringComparison.OrdinalIgnoreCase)
                ? (Brush)FindResource("NvGreen")
                : (Brush)FindResource("TextSecondary");

            ServiceAppStatusText.Text = appStatus;
            ServiceAppStatusText.Foreground = string.Equals(appStatus, "Running", StringComparison.OrdinalIgnoreCase)
                ? (Brush)FindResource("NvGreen")
                : (Brush)FindResource("TextSecondary");

            AfterInstallListPanel.Children.Clear();
            var afterRoots = NvidiaPaths.GetAfterInstallRoots();
            if (afterRoots.Count == 0)
            {
                AfterInstallListPanel.Children.Add(new TextBlock
                {
                    Text = "No installed NVIDIA folders found.",
                    Foreground = (Brush)FindResource("TextMuted"),
                    FontSize = 12
                });
            }
            else
            {
                foreach (string dir in afterRoots)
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
            string prePath = PreInstallPathBox.Text.Trim().Trim('"');
            var preDirs = NvidiaPaths.GetPreInstallDisplayDriverDirs(prePath);
            if (string.IsNullOrWhiteSpace(prePath))
            {
                PreInstallListPanel.Children.Add(new TextBlock
                {
                    Text = "No pre-install folder picked.",
                    Foreground = (Brush)FindResource("TextMuted"),
                    FontSize = 12
                });
            }
            else if (preDirs.Count == 0)
            {
                PreInstallListPanel.Children.Add(new TextBlock
                {
                    Text = $"No Display.Driver folder under {prePath}.",
                    Foreground = (Brush)FindResource("AccentWarn"),
                    FontSize = 12,
                    TextWrapping = TextWrapping.Wrap
                });
            }
            else
            {
                foreach (string dir in preDirs)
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

        private void UserGuideButton_Click(object sender, RoutedEventArgs e)
        {
            var guide = new UserGuideWindow { Owner = this };
            guide.ShowDialog();
        }

        private void GitHubButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(AppInfo.GitHubUrl);
        }

        private void Guru3DButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(AppInfo.Guru3DUrl);
        }

        private void OpenBackupButton_Click(object sender, RoutedEventArgs e)
        {
            string targetDir = Directory.Exists(_engine.SessionBackup) ? _engine.SessionBackup : _engine.BackupRoot;
            Directory.CreateDirectory(targetDir);
            OpenPath(targetDir);
        }

        private void OpenAppDataButton_Click(object sender, RoutedEventArgs e)
        {
            string dir = DataPaths.DataRoot;
            Directory.CreateDirectory(dir);
            OpenPath(dir);
        }

        private void ReportIssueButton_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new IssueReportWindow(
                _engine,
                _scope,
                PreInstallPathBox.Text.Trim().Trim('"'),
                _pluginMode,
                _logBuffer.ToString())
            {
                Owner = this
            };

            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.SavedReportPath))
            {
                StatusText.Text = $"Diagnostic report saved: {dialog.SavedReportPath}";
            }
        }

        private void OpenLogFileButton_Click(object sender, RoutedEventArgs e)
        {
            string logPath = LogFile.GetDefaultLogFilePath();
            if (File.Exists(logPath))
            {
                OpenPath(logPath);
            }
            else
            {
                string dir = DataPaths.DataRoot;
                Directory.CreateDirectory(dir);
                OpenPath(dir);
            }
        }

        private void CopyLogButton_Click(object sender, RoutedEventArgs e)
        {
            if (_logBuffer.Length > 0)
            {
                try
                {
                    Clipboard.SetText(_logBuffer.ToString());
                    StatusText.Text = "Activity log copied to clipboard.";
                }
                catch (Exception ex)
                {
                    StatusText.Text = $"Clipboard error: {ex.Message}";
                }
            }
        }

        private void ClearLogButton_Click(object sender, RoutedEventArgs e)
        {
            _logBuffer.Clear();
            LogRichTextBox.Document.Blocks.Clear();
            StatusText.Text = "View cleared, nvtr.log keeps everything.";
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
                MessageBox.Show(this, $"Could not open URL:\n{url}\n\n{ex.Message}", "Open Link Failed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenPath(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, $"Could not open path:\n{path}\n\n{ex.Message}", "Open Path Failed",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}