using Avalonia.Media;
using Avalonia.Media.Immutable;
using CommunityToolkit.Mvvm.ComponentModel;
using XcpNgCenter.Shell.Services.Performance;

namespace XcpNgCenter.Shell.ViewModels;

public sealed class PerformanceSeriesView : ObservableObject
{
    public PerformanceSeriesView(
        string id,
        string name,
        string colorHex,
        IReadOnlyList<RrdPoint> points,
        string? units = null,
        string? layoutId = null)
    {
        Id = id;
        Name = name;
        ColorHex = colorHex;
        Points = points;
        Units = units ?? "";
        LayoutId = layoutId ?? id;
    }

    public string Id { get; }
    public string Name { get; }
    public string ColorHex { get; }
    public IReadOnlyList<RrdPoint> Points { get; }
    public string Units { get; }
    public string LayoutId { get; }

    private ImmutableSolidColorBrush? _seriesBrush;
    public ImmutableSolidColorBrush SeriesBrush
    {
        get => _seriesBrush ??= new(Color.Parse(ColorHex));
        internal set => SetProperty(ref _seriesBrush, value);
    }

    private RrdPoint? _hoverSample;

    internal RrdPoint? HoverSample
    {
        get => _hoverSample;
        set
        {
            if (SetProperty(ref _hoverSample, value))
                OnPropertyChanged(nameof(Readout));
        }
    }

    public string Readout => HoverSample is { } sample ? FormatReading(sample) : LatestReading;
    internal string LatestReading => Points.Count == 0 ? "" : FormatReading(Points[0]);

    private string FormatReading(RrdPoint point)
    {
        var value = PerformanceValueFormatter.Format(point.Value, Units, Id);
        return IsPercentUnit && point.Value >= 0 && double.IsFinite(point.Value)
            ? $"{Name}: {value}%" : $"{Name}: {value}";
    }

    public bool IsPercentUnit =>
        Units is "percent" or "(fraction)"
        || Units.Contains("percent", StringComparison.OrdinalIgnoreCase);
}

public partial class PerformanceGraphRow : ObservableObject
{
    public PerformanceGraphRow(
        string title,
        IReadOnlyList<PerformanceSeriesView> series,
        RrdArchiveInterval interval,
        double? yAxisMax = null,
        GraphLayoutDefinition? layout = null,
        string availabilityNotice = "")
    {
        Title = title;
        Interval = interval;
        Series = Array.AsReadOnly(series.ToArray());
        YAxisMax = yAxisMax;
        HasData = series.Any(s => s.Points.Count > 0);
        LatestSummary = HasData
            ? string.Join(" · ", series.Where(s => s.Points.Count > 0).Select(s => s.LatestReading))
            : "Waiting for samples…";
        Layout = layout;
        AvailabilityNotice = availabilityNotice;
    }

    public string Title { get; }

    public RrdArchiveInterval Interval { get; }

    public GraphLayoutDefinition? Layout { get; }

    public string AvailabilityNotice { get; }

    /// <summary>
    /// When set (e.g. 100 for CPU %), the chart Y-axis uses this fixed maximum instead of the data peak.
    /// </summary>
    public double? YAxisMax { get; }

    public IReadOnlyList<PerformanceSeriesView> Series { get; }

    public bool HasData { get; }

    public string LatestSummary { get; }

    [ObservableProperty]
    private long? _pinnedTicks;

    // A saved selection includes sources that have not reported samples yet.
    private IEnumerable<string> SelectedSources => Layout?.DataSourceLeaves ?? Series.Select(s => s.Id);

    internal static (long Start, long End)? PlotRange(IReadOnlyList<PerformanceSeriesView> series)
    {
        // RrdSeries.MergePoints keeps samples newest first. Only traces span time.
        var start = long.MaxValue;
        var end = long.MinValue;
        foreach (var item in series)
        {
            if (item.Points.Count < 2)
                continue;
            start = Math.Min(start, item.Points[^1].Ticks);
            end = Math.Max(end, item.Points[0].Ticks);
        }
        return start <= end ? (start, end) : null;
    }

    internal static void RestorePins(IReadOnlyList<PerformanceGraphRow> previous, IReadOnlyList<PerformanceGraphRow> rows)
    {
        if (!previous.Any(row => row.PinnedTicks != null))
            return;

        // Layout edits can move graphs. Match identical copies in display order, once each.
        var remaining = previous.ToList();
        foreach (var row in rows)
        {
            var match = remaining.FindIndex(old => old.Interval == row.Interval && old.Title == row.Title
                && old.SelectedSources.SequenceEqual(row.SelectedSources));
            if (match < 0)
                continue;

            var pin = remaining[match].PinnedTicks;
            remaining.RemoveAt(match);
            if (pin is { } ticks && PlotRange(row.Series) is { } range
                && range.Start <= ticks && ticks <= range.End)
                row.PinnedTicks = ticks;
        }
    }
}
