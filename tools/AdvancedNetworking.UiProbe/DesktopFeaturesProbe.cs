using System.Diagnostics;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using XenAdmin.Core;
using XenAdmin.Network;
using XenAPI;
using Task = System.Threading.Tasks.Task;

sealed partial class ProbeApp
{
    private void CheckDesktopFeatures(IClassicDesktopStyleApplicationLifetime lifetime)
    {
        DispatcherTimer.RunOnce(async () =>
        {
            try
            {
                var splash = new SplashWindow();
                await ShowOffscreen(splash);
                var banner = splash.FindControl<Border>("Banner")!;
                Require(splash.TransparencyLevelHint.Contains(WindowTransparencyLevel.Transparent)
                    && splash.Background is ISolidColorBrush { Color.A: 0 }, "Splash requests transparent corners");
                Require(ElementComposition.GetElementChildVisual(banner) is CompositionCustomVisual { Size.X: > 0, Size.Y: > 0 },
                    "Splash animation covers a laid-out banner");
                var build = splash.FindControl<TextBlock>("BuildTagText")!;
                var status = banner.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.Text is "Starting" or ".").ToArray();
                Require(string.Concat(status.Select(text => text.Text)) == "Starting..."
                    && build.Foreground is ISolidColorBrush accent
                    && status.All(text => text.Foreground is ISolidColorBrush brush && brush.Color == accent.Color),
                    "Starting label and all three dots use the build number color");
                splash.Close();

                using var connection = new XenConnection { Hostname = "192.0.2.1" };
                var field = typeof(XenConnection).GetField("connectTask", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var state = Activator.CreateInstance(field.FieldType, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { "192.0.2.1", 1 }, null);
                field.FieldType.GetField("Connected")!.SetValue(state, true);
                field.SetValue(connection, state);
                connection.Cache.UpdateFrom(connection, [
                    new ObjectChange(typeof(Pool), "pool", new Pool { name_label = "Staging", master = new("host") }),
                    new ObjectChange(typeof(Host), "host", new Host { name_label = "Compute 1", uuid = "host-id",
                        enabled = true, metrics = new("metrics") }),
                    new ObjectChange(typeof(Host_metrics), "metrics", new Host_metrics { live = true, memory_total = 100, memory_free = 6 }),
                    new ObjectChange(typeof(VM), "vm", new VM { uuid = "vm-id", name_label = "Guest 1",
                        resident_on = new("host"), power_state = vm_power_state.Running })]);
                var server = new ServerNode { Name = "Staging", Connection = connection, IsConnected = true };
                var root = InfrastructureTreeBuilder.Build(server, connection);
                foreach (var mode in Enum.GetValues<InventoryMode>())
                {
                    var vm = new InventoryViewModel(mode, [root], settings!, _ => { });
                    var window = new InventoryWindow { DataContext = vm };
                    await ShowOffscreen(window);
                    if (mode == InventoryMode.Search)
                    {
                        window.FindControl<TextBox>("Filter")!.Text = "guest";
                        window.UpdateLayout();
                        Require(vm.Rows.Length == 1 && vm.Rows[0].Title == "Guest 1", "Search filters the synthetic inventory");
                        var star = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsEffectivelyVisible
                            && b.CommandParameter is InventoryRow { Title: "Guest 1" });
                        star.Command!.Execute(star.CommandParameter);
                        Require(vm.Rows[0].Favorite, "Favorite button updates the selected VM");
                    }
                    if (mode == InventoryMode.Bulk)
                    {
                        var check = window.GetVisualDescendants().OfType<CheckBox>().Single(b => b.IsEffectivelyVisible);
                        check.IsChecked = true;
                        Require(vm.SelectedCount == 1, "Bulk VM checkbox updates selection");
                    }
                    if (mode == InventoryMode.Health)
                        Require(vm.Rows.Single().Usage == 94 && vm.Rows.Single().NeedsAttention, "Health dashboard reports high memory usage");
                    await Capture(window, mode.ToString());
                    window.Close();
                }
                var schedule = new SnapshotScheduleWindow
                {
                    ValidateCreation = name => name == "Nightly" ? "Name already in use." : null
                };
                await ShowOffscreen(schedule);
                schedule.FindControl<ComboBox>("Frequency")!.SelectedIndex = 2;
                Require(schedule.FindControl<StackPanel>("DayPanel")!.IsEffectivelyVisible, "Weekly schedule exposes day picker");
                schedule.FindControl<TextBox>("PolicyName")!.Text = " Nightly ";
                schedule.GetVisualDescendants().OfType<Button>().Single(button => button.IsDefault)
                    .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                Require(schedule.IsVisible && schedule.FindControl<TextBlock>("Validation")!.Text == "Name already in use."
                    && schedule.FindControl<ComboBox>("Frequency")!.SelectedIndex == 2,
                    "Duplicate schedule stays editable with the weekly settings preserved");
                await Capture(schedule, "weekly");
                schedule.Close();
                var trust = new CertificateTrustWindow(new CertificateTrustRequest
                {
                    Kind = CertificateTrustKind.Changed, Hostname = "synthetic.example",
                    Subject = string.Concat(Enumerable.Repeat("OU=Long certificate subject, ", 50)),
                    Fingerprint = new string('A', 64), PreviousFingerprint = new string('B', 64)
                });
                await ShowOffscreen(trust);
                await Capture(trust, "long-subject");
                var scroll = trust.GetVisualDescendants().OfType<ScrollViewer>().First();
                Require(scroll.Extent.Height > scroll.Viewport.Height, "Long certificate details scroll");
                var accept = trust.GetVisualDescendants().OfType<Button>().Single(b => b.Content?.ToString() == "Trust new certificate");
                var position = accept.TranslatePoint(default, trust);
                Require(position.HasValue && position.Value.Y + accept.Bounds.Height <= trust.Bounds.Height,
                    "Certificate decision stays inside the window");
                trust.Close();
                var addServer = new AddServerWindow();
                await ShowOffscreen(addServer);
                await Capture(addServer, "connect");
                addServer.Close();
                var diagnostics = new SettingsWindow();
                await ShowOffscreen(diagnostics);
                diagnostics.FindControl<TabControl>("SettingsTabs")!.SelectedItem = diagnostics.FindControl<TabControl>("SettingsTabs")!
                    .Items.OfType<TabItem>().Single(tab => tab.Header?.ToString() == "Diagnostics");
                await Capture(diagnostics, "diagnostics");
                Require(diagnostics.FindControl<TextBlock>("RuntimeDetails")!.Text!.Contains(".NET"), "Diagnostics displays runtime version");
                diagnostics.Close();

                foreach (var behavior in new[] { "exit", "timeout", "ready" })
                {
                    var info = new ProcessStartInfo(Environment.ProcessPath!)
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true
                    };
                    info.ArgumentList.Add("--restart-child");
                    info.ArgumentList.Add(behavior);
                    using var child = new Process { StartInfo = info };
                    var started = await ShellUpdateInstaller.StartAndVerifyAsync(child,
                        TimeSpan.FromSeconds(behavior == "timeout" ? 1 : 10));
                    if (started)
                    {
                        try
                        {
                            await child.StandardInput.WriteLineAsync("verified");
                            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
                            Require(child.ExitCode == 0, "Ready child received the verification acknowledgement");
                        }
                        finally
                        {
                            if (!child.HasExited)
                            {
                                child.Kill(entireProcessTree: true);
                                await child.WaitForExitAsync();
                            }
                        }
                    }
                    Require(started == (behavior == "ready"), $"Updater verifies child behavior {behavior}");
                }
                File.WriteAllLines(Path.Combine(Evidence, "results.log"), checks);
                theme?.Dispose();
                settings?.Dispose();
                lifetime.Shutdown(0);
            }
            catch (Exception ex) { Fail(lifetime, ex); }
        }, TimeSpan.FromMilliseconds(100));

        async Task ShowOffscreen(Window window)
        {
            lifetime.MainWindow = window;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Position = new PixelPoint(-10000, -10000);
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Show();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            window.UpdateLayout();
        }

        async Task Capture(Window window, string name)
        {
            foreach (var width in new[] { window.Width, window.MinWidth }.Distinct())
            {
                window.Width = width;
                await Task.Delay(120);
                window.UpdateLayout();
                Require(window.Bounds.Width > 0 && window.Bounds.Height > 0, $"{name} laid out at width {width}");
                Render(window, $"{name}-{width}", 1);
            }
        }
    }
}
