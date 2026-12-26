using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using XenAdmin;
using XenAdmin.Actions;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class ActionLogRenderingTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public Task FullHistoryRecyclesRowsAndUpdatesLiveCommands()
        => WithLogs((window, main, list, scroll) =>
        {
            var rows = main.ActionLogRows;
            Assert.Equal(ScrollBarVisibility.Disabled, scroll.HorizontalScrollBarVisibility);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(ShellActionHistory.MaxHistoryItems, list.ItemCount);
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 40);
            Assert.Null(list.ContainerFromIndex(rows.Count - 1));

            var first = ButtonFor(list, 0, "Copy");
            Assert.True(first.Focus());
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Assert.True(first.IsFocused);
            Assert.Same(rows[0], first.DataContext);
            Tab(window, RawInputModifiers.None);
            var firstDismiss = ButtonFor(list, 0, "Dismiss");
            Assert.True(firstDismiss.IsFocused);
            Assert.Same(rows[0], firstDismiss.CommandParameter);
            AssertVisible(firstDismiss, scroll);

            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            Assert.InRange(list.GetRealizedContainers().Count(), 1, 40);
            var last = rows[^1];
            var copy = ButtonFor(list, rows.Count - 1, "Copy");
            AssertVisible(copy, scroll);
            Assert.Same(main.CopyPropertyValueCommand, copy.Command);
            Assert.Equal(last.CopyText, copy.CommandParameter);
            var dismiss = ButtonFor(list, rows.Count - 1, "Dismiss");
            Assert.Same(main.DismissActionCommand, dismiss.Command);
            Assert.Same(last, dismiss.CommandParameter);
            dismiss.Command!.Execute(dismiss.CommandParameter);
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain(last, rows);
            AssertVisible(ButtonFor(list, rows.Count - 1, "Copy"), scroll);

            scroll.ScrollToHome();
            Dispatcher.UIThread.RunJobs();
            var pending = new DummyAction("Newest", "Running locally");
            Dispatcher.UIThread.RunJobs();
            Assert.Same(pending, rows[0].Action);
            var newestDismiss = ButtonFor(list, 0, "Dismiss");
            Assert.False(newestDismiss.IsVisible);
            pending.Run();
            Dispatcher.UIThread.RunJobs();
            Assert.True(newestDismiss.IsVisible);
            Assert.Same(rows[0], newestDismiss.CommandParameter);
        });

    [Fact]
    public Task TabAndShiftTabFollowHistoryAcrossBothViewportEdges()
        => WithLogs((window, main, list, scroll) =>
        {
            Assert.True(ButtonFor(list, 0, "Copy").Focus());
            const int steps = 60;
            for (var step = 1; step <= steps; ++step)
                Move(step, RawInputModifiers.None);
            Assert.True(scroll.Offset.Y > scroll.Viewport.Height);
            Assert.Null(list.ContainerFromIndex(0));
            for (var step = steps - 1; step >= 0; --step)
                Move(step, RawInputModifiers.Shift);

            void Move(int step, RawInputModifiers modifiers)
            {
                Tab(window, modifiers);
                var focused = Assert.IsType<Button>(window.FocusManager!.GetFocusedElement());
                var row = main.ActionLogRows[step / 2];
                Assert.Same(row, focused.DataContext);
                AssertVisible(focused, scroll);
                if (step % 2 == 0)
                    Assert.Equal(row.CopyText, focused.CommandParameter);
                else
                    Assert.Same(row, focused.CommandParameter);
            }
        });

    private static void Tab(Window window, RawInputModifiers modifiers)
    {
        window.KeyPressQwerty(PhysicalKey.Tab, modifiers);
        window.KeyReleaseQwerty(PhysicalKey.Tab, modifiers);
        Dispatcher.UIThread.RunJobs();
    }

    private static Button ButtonFor(ItemsControl list, int index, string caption)
    {
        var container = Assert.IsAssignableFrom<Control>(list.ContainerFromIndex(index));
        return container.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, caption));
    }

    private static void AssertVisible(Button button, ScrollViewer scroll)
    {
        Assert.True(button.IsEffectivelyVisible);
        var top = button.TranslatePoint(default, scroll)!.Value.Y;
        Assert.InRange(top, 0, scroll.Viewport.Height - button.Bounds.Height);
    }

    private Task WithLogs(Action<MainWindow, MainViewModel, ItemsControl, ScrollViewer> verify)
        => rendering.Run(() =>
        {
            // The rendering collection runs serially. Isolate the view model's profile and disable startup update checks.
            Assert.Empty(ConnectionsManager.History);
            var root = typeof(ShellPaths).GetField("_smokeRoot", BindingFlags.Static | BindingFlags.NonPublic)!;
            var previous = root.GetValue(null);
            var profile = Directory.CreateTempSubdirectory();
            root.SetValue(null, profile.FullName);
            try
            {
                using var settings = new ShellAppSettings();
                using var main = new MainViewModel(new SavedServerStore(), settings);
                using var history = new ShellActionHistory();
                history.Initialize();
                for (var i = 0; i < ShellActionHistory.MaxHistoryItems; ++i)
                {
                    var detail = i % 7 == 1 ? string.Concat(Enumerable.Repeat("wrapped details ", 26)) : $"Detail {i}";
                    new DummyAction($"Task {i}", detail).Run();
                }

                var window = new MainWindow();
                try
                {
                    window.Styles.Add(new FluentTheme());
                    var logs = window.GetLogicalDescendants().OfType<TabItem>().Single(t => Equals(t.Header, "Logs"));
                    var body = Assert.IsAssignableFrom<Control>(logs.Content);
                    logs.Content = null;
                    window.Content = body;
                    window.DataContext = main;
                    window.Show();
                    Dispatcher.UIThread.RunJobs();
                    verify(window, main, body.GetLogicalDescendants().OfType<ItemsControl>().Single(),
                        body.GetLogicalDescendants().OfType<ScrollViewer>().Single());
                }
                finally
                {
                    window.Close();
                }
            }
            finally
            {
                ConnectionsManager.History.Clear();
                root.SetValue(null, previous);
                profile.Delete(true);
            }
        });
}
