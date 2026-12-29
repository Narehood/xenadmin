using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using XcpNgCenter.Shell.Controls;
using XcpNgCenter.Shell.Services.Performance;
using XcpNgCenter.Shell.ViewModels;
using XcpNgCenter.Shell.Views;
using Xunit;

namespace XcpNgCenter.Shell.Tests;

[Collection("Infrastructure rendering")]
public sealed class PerformanceChartRenderingTests(InfrastructureRenderingFixture rendering)
{
    [Fact]
    public void LegendHasColorBeforeTheChartIsAttached()
    {
        var series = CpuGraph(1).Series[0];
        var brush = Assert.IsType<ImmutableSolidColorBrush>(series.SeriesBrush);
        Assert.Equal(Color.Parse(series.ColorHex), brush.Color);
    }

    [Fact]
    public void PinsFollowReorderedGraphsAndOnlyOneMatchingCopy()
    {
        var pinned = CpuGraph(2);
        pinned.PinnedTicks = pinned.Series[0].Points[1].Ticks;
        var other = CpuGraph(1);
        var changedRange = new PerformanceGraphRow("CPU", pinned.Series, RrdArchiveInterval.OneMinute);
        var moved = CpuGraph(2);
        var duplicate = CpuGraph(2);

        PerformanceGraphRow.RestorePins([pinned, other], [changedRange, other, moved, duplicate]);

        Assert.Null(changedRange.PinnedTicks);
        Assert.Null(other.PinnedTicks);
        Assert.Equal(pinned.PinnedTicks, moved.PinnedTicks);
        Assert.Null(duplicate.PinnedTicks);
    }

    [Fact]
    public void PinSurvivesAGapBetweenTracesButSingleSamplesDoNotExtendThePlot()
    {
        PerformanceGraphRow Graph() => new("CPU", [
            new("cpu0", "CPU 0", "#F07318", [new(5, 20), new(0, 10)]),
            new("cpu1", "CPU 1", "#3DBE7A", [new(20, 80), new(15, 70)]),
            new("cpu2", "CPU 2", "#5B9BD5", [new(30, 60)])
        ], RrdArchiveInterval.FiveSecond);
        var previous = Graph();
        previous.PinnedTicks = 10;
        var next = Graph();
        PerformanceGraphRow.RestorePins([previous], [next]);
        Assert.Equal(10, next.PinnedTicks);

        previous.PinnedTicks = 25;
        var outside = Graph();
        PerformanceGraphRow.RestorePins([previous], [outside]);
        Assert.Null(outside.PinnedTicks);
    }

    [Fact]
    public Task EveryCpuWrapsAndTracksThePointerWithoutMovingThePlot()
        => WithGraph(32, (window, items, graph) =>
        {
            Assert.EndsWith("CPU 31: 31%", graph.LatestSummary);
            var chart = Chart(items);
            var labels = Labels(items);
            Assert.Equal(graph.Series.Count, labels.Length);
            var narrow = CheckLabels(false);
            Assert.True(narrow >= 3);

            var positions = labels.Select(label => label.TranslatePoint(default, items)).ToArray();
            var origin = chart.TranslatePoint(default, window)!.Value;
            window.MouseMove(origin + new Point(20, 60), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            CheckLabels(true);
            Assert.Equal(positions, labels.Select(label => label.TranslatePoint(default, items)));
            Assert.Equal(origin, chart.TranslatePoint(default, window)!.Value);
            window.MouseMove(origin + new Point(20, 170), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            CheckLabels(false);

            items.Width = 900;
            chart.PlotColor = Colors.White;
            window.UpdateLayout();
            Assert.True(CheckLabels(false) < narrow);
            Assert.Equal(PerformanceChart.ReadableSeriesColor("#F07318", Colors.White), graph.Series[0].SeriesBrush.Color);
            Assert.Same(graph.Series[0].SeriesBrush, graph.Series[1].SeriesBrush);

            int CheckLabels(bool hover)
            {
                window.UpdateLayout();
                for (var i = 0; i < labels.Length; i++)
                {
                    var label = labels[i];
                    Assert.Equal($"CPU {i}: {(hover ? 100 - i : i)}%", label.Text);
                    var corner = label.TranslatePoint(default, items)!.Value;
                    Assert.InRange(corner.X, 0, items.Bounds.Width - label.Bounds.Width);
                    Assert.InRange(corner.Y, chart.Bounds.Height, items.Bounds.Height - label.Bounds.Height);
                }
                return labels.Select(label => label.TranslatePoint(default, items)!.Value.Y).Distinct().Count();
            }
        });

    [Fact]
    public Task CanReadTheLastCpuAtAPinnedTimeAfterScrollingAndPolling()
        => WithGraph(256, (window, items, graph) =>
        {
            var scroll = items.GetVisualAncestors().OfType<ScrollViewer>().First();
            ClickPlot();
            Assert.NotNull(graph.PinnedTicks);
            window.MouseMove(new Point(5, 5), RawInputModifiers.None);
            var next = CpuGraph(256);
            PerformanceGraphRow.RestorePins([graph], [next]);
            items.ItemsSource = new[] { next };
            window.UpdateLayout();
            scroll.ScrollToEnd();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Assert.True(scroll.Offset.Y > Chart(items).Bounds.Height);
            var last = Labels(items)[^1];
            Assert.InRange(last.TranslatePoint(default, scroll)!.Value.Y, 0, scroll.Viewport.Height - last.Bounds.Height);
            Assert.Equal("CPU 255: 45%", last.Text);

            scroll.ScrollToHome();
            window.UpdateLayout();
            ClickPlot();
            window.MouseMove(new Point(5, 5), RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();
            Assert.Null(next.PinnedTicks);
            Assert.Equal("CPU 255: 55%", last.Text);

            var expired = CpuGraph(256, 10);
            PerformanceGraphRow.RestorePins([graph], [expired]);
            Assert.Null(expired.PinnedTicks);

            void ClickPlot()
            {
                var point = Chart(items).TranslatePoint(new Point(20, 60), window)!.Value;
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
                Dispatcher.UIThread.RunJobs();
            }
        });

    private static PerformanceChart Chart(ItemsControl items) =>
        items.GetVisualDescendants().OfType<PerformanceChart>().Single();

    private static TextBlock[] Labels(ItemsControl items) =>
        items.GetVisualDescendants().OfType<TextBlock>().Where(label => label.DataContext is PerformanceSeriesView).ToArray();

    private static PerformanceGraphRow CpuGraph(int count, int seconds = 0)
    {
        var now = new DateTime(2026, 12, 29, 12, 0, seconds).Ticks;
        var series = Enumerable.Range(0, count).Select(i => new PerformanceSeriesView(
            $"host:test:cpu{i}", $"CPU {i}", "#F07318",
            [new(now, i % 100), new(now - TimeSpan.TicksPerSecond * 5, 100 - i % 100)], "(fraction)")).ToArray();
        return new PerformanceGraphRow("CPU", series, RrdArchiveInterval.FiveSecond, 100);
    }

    private Task WithGraph(int count, Action<MainWindow, ItemsControl, PerformanceGraphRow> verify)
        => rendering.Run(() =>
        {
            // Exercise the real Performance template without connecting to a pool.
            var window = new MainWindow { Width = 960, Height = 640 };
            try
            {
                window.Styles.Add(new FluentTheme());
                var tab = window.GetLogicalDescendants().OfType<TabItem>().Single(t => Equals(t.Header, "Performance"));
                var body = Assert.IsAssignableFrom<Control>(tab.Content);
                tab.Content = null;
                window.Content = body;
                var graph = CpuGraph(count);
                var items = window.FindControl<ItemsControl>("PerformanceGraphItems")!;
                items.IsVisible = true;
                items.ItemsSource = new[] { graph };
                items.Width = 450;
                window.Show();
                Dispatcher.UIThread.RunJobs();
                verify(window, items, graph);
            }
            finally
            {
                window.Close();
            }
        });
}
