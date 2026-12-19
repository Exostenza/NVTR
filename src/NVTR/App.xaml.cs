// Developer: Exostenza | Technical information supplied by: m_w_h
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace NvidiaTelemetryReducer
{
    public partial class App : Application
    {
        private void Application_Startup(object sender, StartupEventArgs e)
        {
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

            TelemetryEngine.TryAppendRawLogLine(
                $"=== {TelemetryEngine.AppName} {TelemetryEngine.AppVersion} started " +
                $"(OS: {Environment.OSVersion.VersionString}, Runtime: {RuntimeInformation.FrameworkDescription}, Admin: {TelemetryEngine.IsAdmin()}) ===");

            string? initialPath = (e.Args.Length > 0 && Directory.Exists(e.Args[0]))
                ? Path.GetFullPath(e.Args[0])
                : null;

            var window = new MainWindow(initialPath);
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