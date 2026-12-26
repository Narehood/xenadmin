using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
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
            Assert.True(items.ContainerFromIndex(rows.Count - 1)!.Focus());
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

    [Fact]
    public Task TabAndShiftTabReachRowsBeyondTheInitiallyRealizedContainers()
    {
        var rows = new ObservableCollection<AlertItemRow>(
            Enumerable.Range(0, 24).Select(i => new AlertItemRow(new TestAlert(i))));
        return WithAlerts(rows, (window, items, scroll) =>
        {
            var last = rows.Count - 1;
            Assert.Null(items.ContainerFromIndex(last));
            Assert.True(items.ContainerFromIndex(0)!.Focus());
            Traverse(0, last, RawInputModifiers.None);
            Assert.True(scroll.Offset.Y > scroll.Viewport.Height);
            Assert.Null(items.ContainerFromIndex(0));
            Traverse(last, 0, RawInputModifiers.Shift);

            void Traverse(int index, int end, RawInputModifiers modifiers)
            {
                // Each alert has several tab stops. Never skip an alert or leave the pane early.
                var step = Math.Sign(end - index);
                for (int key = 0; key < rows.Count * 5 && index != end; key++)
                {
                    window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
                    window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
                    Dispatcher.UIThread.RunJobs();
                    window.UpdateLayout();
                    var focused = Assert.IsAssignableFrom<Control>(window.FocusManager!.GetFocusedElement());
                    if (ReferenceEquals(rows[index], focused.DataContext))
                        continue;

                    index += step;
                    Assert.Same(rows[index], focused.DataContext);
                }
                Assert.Equal(end, index);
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
            // Apply the control templates before constructing the window, without starting a shell profile.
            var theme = new FluentTheme();
            var styles = Application.Current!.Styles;
            styles.Add(theme);
            MainWindow? window = null;
            try
            {
                window = new MainWindow { Width = 960, Height = 640 };
                var items = window.FindControl<ItemsControl>("GlobalAlertItems")!;
                items.ItemsSource = rows;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                var scroll = items.FindAncestorOfType<ScrollViewer>()!;
                verify(window, items, scroll);
            }
            finally
            {
                window?.Close();
                styles.Remove(theme);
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
