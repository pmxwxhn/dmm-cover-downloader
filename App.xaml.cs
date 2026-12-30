using Microsoft.UI.Xaml;

namespace DmmCover;

public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();

        UnhandledException += (s, e) =>
        {
            AppLog.Error("App.UnhandledException", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            AppLog.Error("AppDomain", e.ExceptionObject as Exception ?? new Exception("unknown"));
        TaskScheduler.UnobservedTaskException += (s, e) =>
        {
            AppLog.Error("TaskScheduler", e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        AppLog.Write("OnLaunched");
        _window = new MainWindow();
        _window.Activate();
    }
}
