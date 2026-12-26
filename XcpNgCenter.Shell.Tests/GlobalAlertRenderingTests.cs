using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using XenAdmin.Alerts;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class GlobalAlertRenderingTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task GlobalAlertsRealizeOnlyTheViewportAndKeepSelectionWithTheRow()
    {
        var rows = new ObservableCollection<AlertItemRow>(
            Enumerable.Range(0, 128).Select(i => new AlertItemRow(new TestAlert(i))));
        rows[^1].CanDismiss = false;
        return WithAlerts(rows, (window, items, scroll) =>
        {
            CheckBox CheckRow(int index)
            {
                window.UpdateLayout();
                Assert.InRange(items.GetRealizedContainers().Count(), 1, rows.Count / 2);
                var container = items.ContainerFromIndex(index);
                Assert.NotNull(container);
                var row = rows[index];
                Assert.Same(row, container.DataContext);
                var controls = container.GetVisualDescendants();
                var buttons = controls.OfType<Button>().ToArray();
                Assert.Contains(buttons, b => b.Content is "Copy" && Equals(b.CommandParameter, row.CopyText));
                Assert.Contains(buttons, b => Equals(b.Content, row.FixLinkText) && ReferenceEquals(b.CommandParameter, row));
                return Assert.Single(controls.OfType<CheckBox>());
            }

            CheckRow(0).IsChecked = true;
            Assert.True(rows[0].IsSelected);
            scroll.ScrollToEnd();
            var last = CheckRow(rows.Count - 1);
            Assert.False(last.IsChecked);
            Assert.False(last.IsEnabled);

            // After a jump to the end, the newly realized rows can be in reverse visual-tree order.
            var lastCopy = items.ContainerFromIndex(rows.Count - 1)!.GetVisualDescendants()
                .OfType<Button>().Single(button => button.Content is "Copy");
            Assert.True(lastCopy.Focus());
            window.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            window.KeyReleaseQwerty(PhysicalKey.Tab, RawInputModifiers.Shift);
            Assert.Same(rows[^2], Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement()).DataContext);

            rows.Insert(0, new AlertItemRow(new TestAlert(-1)));
            window.UpdateLayout();
            scroll.ScrollToHome();
            Assert.False(CheckRow(0).IsChecked);
            Assert.True(CheckRow(1).IsChecked);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task TabAndShiftTabReachRowsBeyondTheInitiallyRealizedContainers(bool tallAlert)
    {
        // An alert taller than the viewport can leave the next row entirely unrealized.
        var longDescription = tallAlert ? string.Join("\n", Enumerable.Repeat("Detail", 100)) : null;
        var rows = new ObservableCollection<AlertItemRow>();
        var stops = new List<(AlertItemRow Row, string? Button)>();
        for (var i = 0; i < 24; i++)
        {
            var row = new AlertItemRow(new TestAlert(i, i == 12 ? longDescription : null)) { CanDismiss = i % 5 != 1 };
            rows.Add(row);
            if (row.CanDismiss)
                stops.Add((row, null));
            stops.Add((row, "Copy"));
            stops.Add((row, "Fix"));
        }

        return WithAlerts(rows, (window, items, scroll) =>
        {
            Assert.Null(items.ContainerFromIndex(rows.Count - 1));
            var first = items.ContainerFromIndex(0)!.GetVisualDescendants().OfType<CheckBox>().Single();
            Assert.True(first.Focus());
            for (var i = 1; i < stops.Count; i++)
                Move(i, RawInputModifiers.None);
            Assert.True(scroll.Offset.Y > scroll.Viewport.Height);
            Assert.Null(items.ContainerFromIndex(0));
            for (var i = stops.Count - 2; i >= 0; i--)
                Move(i, RawInputModifiers.Shift);

            void Move(int index, RawInputModifiers modifiers)
            {
                window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                var focused = Assert.IsAssignableFrom<Button>(window.FocusManager!.GetFocusedElement());
                var (row, button) = stops[index];
                Assert.Same(row, focused.DataContext);
                if (button == null)
                    Assert.IsType<CheckBox>(focused);
                else
                    Assert.Equal(button, focused.Content);
                var top = focused.TranslatePoint(default, scroll)!.Value.Y;
                Assert.InRange(top, 0, scroll.Viewport.Height - focused.Bounds.Height);
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task ChangesAboveTheViewportKeepTheSameAlertInView(bool insert)
    {
        // Jump from taller rows to shorter ones so that the panel's height estimate changes.
        var rows = new ObservableCollection<AlertItemRow>();
        for (var i = 0; i < 128; i++)
        {
            var lines = i switch { 37 => 100, < 12 => 5, _ => 1 };
            var description = string.Join("\n", Enumerable.Repeat("Detail", lines));
            rows.Add(new AlertItemRow(new TestAlert(i, description)));
        }

        return WithAlerts(rows, (window, items, scroll) =>
        {
            void Layout()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
            }

            scroll.Offset = scroll.Offset.WithY(scroll.ScrollBarMaximum.Y / 2);
            Layout();
            var anchor = Assert.IsType<AlertItemRow>(scroll.CurrentAnchor?.DataContext);
            Assert.InRange(rows.IndexOf(anchor), 1, rows.Count - 2);
            if (insert)
                rows.Insert(0, new AlertItemRow(new TestAlert(-1)));
            else
                rows.RemoveAt(0);
            Layout();

            var container = items.ContainerFromIndex(rows.IndexOf(anchor));
            Assert.NotNull(container);
            Assert.Same(anchor, container.DataContext);
            var top = container.TranslatePoint(default, scroll)!.Value.Y;
            Assert.True(top < scroll.Viewport.Height && top + container.Bounds.Height > 0);

            scroll.ScrollToHome();
            Layout();
            rows.Insert(0, new AlertItemRow(new TestAlert(-2)));
            Layout();
            Assert.Equal(0, scroll.Offset.Y);
            Assert.Same(rows[0], items.ContainerFromIndex(0)?.DataContext);
        });
    }

    private Task WithAlerts(ObservableCollection<AlertItemRow> rows, Action<MainWindow, ItemsControl, ScrollViewer> verify)
        => rendering.Run(() =>
        {
            // Real command bindings determine which buttons can receive focus. Keep the
            // profile local to this test and restore the view model's global privacy binding.
            var privacy = typeof(IdentifierPrivacy).GetField("_settings", BindingFlags.NonPublic | BindingFlags.Static)!;
            var previousSettings = privacy.GetValue(null);
            var profile = Directory.CreateTempSubdirectory("global-alert-rendering-");
            var theme = new FluentTheme();
            var styles = Application.Current!.Styles;
            styles.Add(theme);
            try
            {
                using var settings = new ShellAppSettings(Path.Combine(profile.FullName, "app-settings.json"));
                var store = new SavedServerStore(Path.Combine(profile.FullName, "saved-servers.json"));
                using var main = new MainViewModel(store, settings);
                // A keyboard traversal can outlast the startup update delay. Keep it offline.
                typeof(MainViewModel).GetMethod("DisposeUpdateCheck", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(main, null);
                main.OpenGlobalAlertsCommand.Execute(null);
                var window = new MainWindow { Width = 960, Height = 640, DataContext = main };
                try
                {
                    var items = window.FindControl<ItemsControl>("GlobalAlertItems")!;
                    items.ItemsSource = rows;
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    verify(window, items, items.FindAncestorOfType<ScrollViewer>()!);
                }
                finally
                {
                    window.DataContext = null;
                    window.Close();
                }
            }
            finally
            {
                privacy.SetValue(null, previousSettings);
                styles.Remove(theme);
                profile.Delete(true);
            }
        });

    private sealed class TestAlert(int index, string? description = null) : Alert
    {
        public override string Title => $"Alert {index}";
        public override string Description => description ?? (index % 3 == 0 ? "First line\nSecond line" : "Short");
        public override string AppliesTo => "Pool";
        public override AlertPriority Priority => AlertPriority.Priority3;
        public override string FixLinkText => "Fix";
        public override Action FixLinkAction => () => { };
    }
}
