using System.Collections.ObjectModel;
using Avalonia.Media;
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

    private ISolidColorBrush? _seriesBrush;
    public ISolidColorBrush? SeriesBrush
    {
        get => _seriesBrush;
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
        Series = new ObservableCollection<PerformanceSeriesView>(series);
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

    public ObservableCollection<PerformanceSeriesView> Series { get; }

    public bool HasData { get; }

    public string LatestSummary { get; }

    [ObservableProperty]
    private long? _pinnedTicks;

    // Polls replace rows. Keep a pin only while the same graph still covers that time.
    internal void RestorePin(PerformanceGraphRow previous)
    {
        if (previous.PinnedTicks is { } ticks && Interval == previous.Interval && Title == previous.Title
            && Series.Select(s => s.Id).SequenceEqual(previous.Series.Select(s => s.Id))
            && Series.Any(s => s.Points.Count > 1 && s.Points[^1].Ticks <= ticks && ticks <= s.Points[0].Ticks))
            PinnedTicks = ticks;
    }
}
