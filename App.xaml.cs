using System.Configuration;
using System.Data;
using System.Windows;
using LiveCaptioner.Services.Diagnostics;

namespace LiveCaptioner;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    public App()
    {
        DispatcherUnhandledException += (_, e) => AppLogger.Error("Unhandled UI exception.", e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            AppLogger.Error("Unhandled process exception.", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => AppLogger.Error("Unobserved task exception.", e.Exception);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppLogger.Shutdown();
        base.OnExit(e);
    }
}

