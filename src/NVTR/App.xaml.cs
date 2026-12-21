// NVTR - Copyright (C) 2026 Exostenza and Brian (indep-arg). Technical information by m_w_h.
// SPDX-License-Identifier: GPL-3.0-only (with additional terms, see NOTICE)
using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NvidiaTelemetryReducer
{
    public partial class App : Application
    {
        private SingleInstance? _instance;

        private void Application_Startup(object sender, StartupEventArgs e)
        {
            _instance = SingleInstance.TryAcquire(SingleInstance.MutexName);
            if (_instance == null)
            {
                SingleInstance.ActivateOtherInstance();
                Shutdown();
                return;
            }
            Exit += (_, _) => _instance.Dispose();

            // Has to be first: the log, settings and MainWindow's engine field all read these paths.
            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData))
            {
                localAppData = AppContext.BaseDirectory;
            }
            DataPaths.Initialize(localAppData, Path.GetTempPath());

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += OnCurrentDomainUnhandledException;
            TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;

            string? ledgerSetAside = TelemetryEngine.LogSessionStartupDiagnostics();

            string? initialPath = (e.Args.Length > 0 && Directory.Exists(e.Args[0]))
                ? Path.GetFullPath(e.Args[0])
                : null;

            var window = new MainWindow(initialPath) { StartupLedgerSetAside = ledgerSetAside };
            window.Show();
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            TelemetryEngine.TryAppendCrashLog("DispatcherUnhandledException", e.Exception);
            MessageBox.Show(
                $"An unexpected UI error occurred and was logged to:\n{TelemetryEngine.GetDefaultLogFilePath()}\n\n{e.Exception.Message}",
                $"{TelemetryEngine.AppName} {TelemetryEngine.AppVersion} — Unexpected Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            e.Handled = true;
        }

        private static void OnCurrentDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            if (e.ExceptionObject is Exception ex)
            {
                TelemetryEngine.TryAppendCrashLog($"AppDomain.UnhandledException (IsTerminating={e.IsTerminating})", ex);
            }
            else
            {
                TelemetryEngine.TryAppendRawLogLine($"[ERROR] AppDomain.UnhandledException (IsTerminating={e.IsTerminating}): {e.ExceptionObject}");
            }
        }

        private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            TelemetryEngine.TryAppendCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
            e.SetObserved();
        }
    }
}