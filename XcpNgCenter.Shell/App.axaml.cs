using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;

namespace XcpNgCenter.Shell;

public partial class App : Application
{
    private ShellThemeManager? _themeManager;

    public override void Initialize()
    {
        Program.Startup.Trace("application-resources");
        AvaloniaXamlLoader.Load(this);
        _themeManager = new ShellThemeManager(this, ShellBootstrap.AppSettings);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Prevent "last window closed" from exiting while we swap splash → main.
            // That race shows the splash, then immediately quits with no error dialog.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            desktop.Exit += (_, _) =>
            {
                _themeManager?.Dispose();
                ShellBootstrap.AppSettings.Dispose();
            };

            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            Program.Startup.Trace("splash-shown");

            Dispatcher.UIThread.Post(() => StartAfterSplashPaint(desktop, splash), DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async void StartAfterSplashPaint(
        IClassicDesktopStyleApplicationLifetime desktop,
        SplashWindow splash)
    {
        try
        {
            Program.Startup.Trace("bootstrap-begin");

            ShellBootstrap.Initialize();
            Program.Startup.Trace("bootstrap-done");

            if (Program.SafeMode)
                Program.Startup.Trace("safe-mode");
            var viewModel = await MainViewModel.CreateAsync(ShellBootstrap.AppSettings);
            Program.Startup.Trace("viewmodel-created");

            desktop.Exit += (_, _) => viewModel.Dispose();
            var main = new MainWindow { DataContext = viewModel };
            Program.Startup.Trace("mainwindow-created");

            // Assign the owner and close policy before Show can dispatch input.
            // Closing the main window during first layout must still exit.
            desktop.MainWindow = main;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            main.Show();
            main.Activate();
            Program.Startup.Trace("mainwindow-shown");

            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Loaded);
            splash.Close();
            if (!main.IsVisible)
                return;

            viewModel.StartPostWindowStartup();
            if (!await ShellUpdateInstaller.ConfirmDesktopReadyAsync())
            {
                Program.Startup.Trace("restart-unconfirmed");
                viewModel.StatusMessage = viewModel.ActionStatusMessage =
                    "The desktop opened, but the updater could not confirm the restart. The backup was retained.";
            }
            Program.Startup.MarkReady();
        }
        catch (Exception ex)
        {
            var details = Program.Startup.RecordFailure(ex);
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            if (ShellPaths.IsDesktopSmoke || ShellUpdateInstaller.VerifyingRestart)
            {
                Console.Error.WriteLine(details);
                desktop.Shutdown(1);
                return;
            }

            try
            {
                var dialog = new Window
                {
                    Title = ShellBranding.DisplayName + " - Startup failed",
                    Width = 560,
                    Height = 340,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    Content = new ScrollViewer
                    {
                        Content = new TextBlock
                        {
                            Text = details,
                            TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                            Margin = new Thickness(16)
                        }
                    }
                };
                desktop.MainWindow?.Hide();
                splash.Hide();
                desktop.MainWindow = dialog;
                dialog.Closed += (_, _) => desktop.Shutdown(1);
                dialog.Show();
            }
            catch
            {
                StartupDiagnostics.ReportWithoutDesktop(details);
                desktop.Shutdown(1);
            }
        }
    }
}
