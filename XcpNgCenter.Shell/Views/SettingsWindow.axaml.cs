using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell.Views;

public partial class SettingsWindow : Window
{
    private DesktopDiagnostics.Launch[] _history = [];
    private DesktopDiagnostics.Integrity? _integrity;
    private readonly CancellationTokenSource _closed = new();

    public SettingsWindow()
    {
        InitializeComponent();
        IntegrityPanel.IsVisible = OperatingSystem.IsWindows();
        RuntimeDetails.Text = DesktopDiagnostics.EnvironmentSummary;
        Closed += (_, _) => { _closed.Cancel(); _closed.Dispose(); };
        DiagnosticsTab.PropertyChanged += async (_, change) =>
        {
            if (change.Property != TabItem.IsSelectedProperty || !DiagnosticsTab.IsSelected) return;
            StartupHistory.Text = "Reading recent launches…";
            try
            {
                _history = await Task.Run(() => DesktopDiagnostics.ReadHistory(ShellPaths.GetLogRoot()));
                StartupHistory.Text = _history.Length == 0 ? "No startup history available."
                    : string.Join(Environment.NewLine, _history.Select(entry => entry.ToString()));
            }
            catch (Exception) { StartupHistory.Text = "Startup history could not be read."; }
        };
    }

    private async void OnComparePackage(object? sender, RoutedEventArgs e)
    {
        var token = _closed.Token;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose the trusted ZIP for this version",
                FileTypeFilter = [new FilePickerFileType("Windows package") { Patterns = ["*.zip"] }]
            });
            if (files.Count == 0) return;
            _integrity = null;
            ComparePackage.IsEnabled = false;
            CompareProgress.IsVisible = true;
            IntegrityStatus.Text = "Checking application files…";
            using var file = files[0];
            var path = ShellFilePicker.LocalPathOrNull(file);
            if (path == null)
            {
                IntegrityStatus.Text = "Save the ZIP locally before comparing it.";
                return;
            }
            _integrity = await Task.Run(() => DesktopDiagnostics.CompareLocalZip(path, AppContext.BaseDirectory, token), token);
            IntegrityStatus.Text = _integrity.ToString();
        }
        catch (OperationCanceledException) { }
        catch (Exception) { IntegrityStatus.Text = "Could not compare files. Choose a complete, readable Windows release ZIP."; }
        finally
        {
            ComparePackage.IsEnabled = true;
            CompareProgress.IsVisible = false;
        }
    }

    private async void OnExportDiagnostics(object? sender, RoutedEventArgs e)
    {
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export diagnostics", SuggestedFileName = "xcpng-diagnostics.json", DefaultExtension = "json"
            });
            if (file == null) return;
            await using (var output = await file.OpenWriteAsync())
            {
                if (output.CanSeek) output.SetLength(0);
                await using var writer = new StreamWriter(output);
                await writer.WriteAsync(DesktopDiagnostics.Report(_history, _integrity));
            }
            ExportStatus.Text = "Diagnostics exported.";
        }
        catch (Exception) { ExportStatus.Text = "Could not write the report. Choose a writable location."; }
    }

    public SettingsWindow(ViewModels.MainViewModel main, Services.ShellAppSettings settings) : this()
    {
        DataContext = new ViewModels.SettingsViewModel(main, settings, Close);
    }
}
