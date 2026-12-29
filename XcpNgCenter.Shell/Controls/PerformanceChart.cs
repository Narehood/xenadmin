using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using XcpNgCenter.Shell.Services;
using XcpNgCenter.Shell.Services.Performance;
using XcpNgCenter.Shell.ViewModels;

namespace XcpNgCenter.Shell.Controls;

/// <summary>
/// Multi-series RRD chart with time-axis labels and pointer hover readouts.
/// </summary>
public sealed class PerformanceChart : Control
{
    public static readonly StyledProperty<IEnumerable<PerformanceSeriesView>?> SeriesProperty =
        AvaloniaProperty.Register<PerformanceChart, IEnumerable<PerformanceSeriesView>?>(nameof(Series));

    public static readonly StyledProperty<RrdArchiveInterval> IntervalProperty =
        AvaloniaProperty.Register<PerformanceChart, RrdArchiveInterval>(nameof(Interval), RrdArchiveInterval.FiveSecond);

    public static readonly StyledProperty<double?> YAxisMaxProperty =
        AvaloniaProperty.Register<PerformanceChart, double?>(nameof(YAxisMax));

    public static readonly StyledProperty<long?> PinnedTicksProperty =
        AvaloniaProperty.Register<PerformanceChart, long?>(nameof(PinnedTicks));

    public long? PinnedTicks
    {
        get => GetValue(PinnedTicksProperty);
        set => SetValue(PinnedTicksProperty, value);
    }

    public static readonly StyledProperty<bool> FillAreaProperty =
        AvaloniaProperty.Register<PerformanceChart, bool>(nameof(FillArea));

    public static readonly StyledProperty<Color> PlotColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(PlotColor), Color.Parse("#1A222A"));

    public Color PlotColor
    {
        get => GetValue(PlotColorProperty);
        set => SetValue(PlotColorProperty, value);
    }

    public static readonly StyledProperty<Color> GridColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(GridColor), Color.Parse("#2E3943"));

    public Color GridColor
    {
        get => GetValue(GridColorProperty);
        set => SetValue(GridColorProperty, value);
    }

    public static readonly StyledProperty<Color> LabelColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(LabelColor), Color.Parse("#9AA6B2"));

    public Color LabelColor
    {
        get => GetValue(LabelColorProperty);
        set => SetValue(LabelColorProperty, value);
    }

    public static readonly StyledProperty<Color> TitleColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(TitleColor), Color.Parse("#F2F4F6"));

    public Color TitleColor
    {
        get => GetValue(TitleColorProperty);
        set => SetValue(TitleColorProperty, value);
    }

    public static readonly StyledProperty<Color> AccentColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(AccentColor), Color.Parse("#F07318"));

    public Color AccentColor
    {
        get => GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    public static readonly StyledProperty<Color> TooltipColorProperty =
        AvaloniaProperty.Register<PerformanceChart, Color>(nameof(TooltipColor), Color.Parse("#F0161C22"));

    public Color TooltipColor
    {
        get => GetValue(TooltipColorProperty);
        set => SetValue(TooltipColorProperty, value);
    }

    private Point? _pointer;
    private long? _hoverTicks;
    private static FontFamily? _chartFontFamily;

    static PerformanceChart()
    {
        AffectsRender<PerformanceChart>(
            SeriesProperty,
            IntervalProperty,
            YAxisMaxProperty,
            FillAreaProperty,
            PlotColorProperty,
            GridColorProperty,
            LabelColorProperty,
            TitleColorProperty,
            AccentColorProperty,
            TooltipColorProperty,
            BoundsProperty);
        ClipToBoundsProperty.OverrideDefaultValue<PerformanceChart>(true);
    }

    private static FontFamily ChartFontFamily => _chartFontFamily ??= ResolveChartFont();

    private static FontFamily ResolveChartFont()
    {
        try
        {
            if (Application.Current?.Resources.TryGetResource("Font.Outfit", null, out var resource) == true
                && resource is FontFamily family)
                return family;
        }
        catch
        {
            // Fall through to embedded family name.
        }

        return new FontFamily(
            "avares://XcpNgCenter.Shell/Assets/Fonts/Outfit-Regular.ttf#Outfit," +
            "avares://XcpNgCenter.Shell/Assets/Fonts/Outfit-SemiBold.ttf#Outfit," +
            "avares://XcpNgCenter.Shell/Assets/Fonts/Outfit-Bold.ttf#Outfit");
    }

    private static Typeface ChartTypeface => new(ChartFontFamily);

    public PerformanceChart()
    {
        Cursor = new Cursor(StandardCursorType.Cross);
    }

    public IEnumerable<PerformanceSeriesView>? Series
    {
        get => GetValue(SeriesProperty);
        set => SetValue(SeriesProperty, value);
    }

    public RrdArchiveInterval Interval
    {
        get => GetValue(IntervalProperty);
        set => SetValue(IntervalProperty, value);
    }

    /// <summary>Fixed Y-axis maximum (e.g. 100 for CPU %). Null = scale to data peak.</summary>
    public double? YAxisMax
    {
        get => GetValue(YAxisMaxProperty);
        set => SetValue(YAxisMaxProperty, value);
    }

    public bool FillArea
    {
        get => GetValue(FillAreaProperty);
        set => SetValue(FillAreaProperty, value);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed)
            return;

        UpdateHover(point.Position);
        if (_hoverTicks is { } ticks)
        {
            SetCurrentValue(PinnedTicksProperty, PinnedTicks == null ? ticks : null);
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        UpdateHover(e.GetPosition(this));
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        UpdateHover(null);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_pointer != null)
            UpdateHover(null);
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SeriesProperty && change.OldValue is IEnumerable<PerformanceSeriesView> old)
            foreach (var series in old)
                series.HoverSample = null;

        if ((change.Property == PlotColorProperty || change.Property == SeriesProperty) && Series is { } seriesList)
        {
            // Large CPU graphs repeat a small palette. Share one brush per color.
            var brushes = new Dictionary<string, ImmutableSolidColorBrush>();
            foreach (var item in seriesList)
            {
                if (!brushes.TryGetValue(item.ColorHex, out var brush))
                    brushes[item.ColorHex] = brush = new(ReadableSeriesColor(item.ColorHex, PlotColor));
                item.SeriesBrush = brush;
            }
        }

        if (change.Property == PinnedTicksProperty || change.Property == SeriesProperty ||
            (_pointer != null && (change.Property == BoundsProperty || change.Property == YAxisMaxProperty)))
            UpdateHover(_pointer);
    }

    private List<PerformanceSeriesView> PlottedSeries() =>
        Series?.Where(s => s.Points.Count > 1).ToList() ?? [];

    private (Rect Plot, bool ByteAxis, long MinX, long MaxX) GetPlot(List<PerformanceSeriesView> series)
    {
        var byteAxis = YAxisMax is > 0 && series.Count > 0 && series.All(s => s.Units == "bytes");
        var left = byteAxis ? 64 : 10;
        var plot = new Rect(left, 10, Math.Max(1, Bounds.Width - left - 10), Math.Max(1, Bounds.Height - 10 - 28));
        // RrdSeries.MergePoints keeps each archive newest first.
        var min = series.Count == 0 ? 0 : series.Min(s => s.Points[^1].Ticks);
        var max = series.Count == 0 ? 0 : series.Max(s => s.Points[0].Ticks);
        return (plot, byteAxis, min, Math.Max(min + 1, max));
    }

    // Update the wrapping legend on input, outside Render. Relayout of the
    // legend below the plot never moves the chart under the pointer.
    private void UpdateHover(Point? pointer)
    {
        _pointer = pointer;
        var series = PlottedSeries();
        var (plot, _, minX, maxX) = GetPlot(series);
        _hoverTicks = PinnedTicks;
        if (_hoverTicks == null && series.Count != 0 && pointer is { } pt && plot.Contains(pt))
            _hoverTicks = minX + (long)((pt.X - plot.X) / plot.Width * (maxX - minX));
        foreach (var item in series)
            item.HoverSample = _hoverTicks is { } ticks ? Nearest(item.Points, ticks) : null;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (Bounds.Width < 8 || Bounds.Height < 8)
            return;

        var seriesList = PlottedSeries();
        var (plot, byteAxis, minX, maxX) = GetPlot(seriesList);

        context.FillRectangle(new SolidColorBrush(PlotColor), plot, 4);

        if (seriesList.Count == 0)
        {
            var msg = new FormattedText(
                "No samples yet",
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                ChartTypeface,
                12,
                new SolidColorBrush(LabelColor));
            context.DrawText(msg, new Point(plot.X + 12, plot.Y + plot.Height / 2 - 6));
            return;
        }

        var fixedMax = YAxisMax;
        var maxY = fixedMax is > 0
            ? fixedMax.Value
            : seriesList.SelectMany(s => s.Points).Where(p => p.Value >= 0).DefaultIfEmpty(new(0, 1)).Max(p => p.Value);
        if (maxY <= 0)
            maxY = 1;

        var gridPen = new Pen(new SolidColorBrush(GridColor), 1);
        for (var i = 1; i < 4; i++)
        {
            var y = plot.Y + plot.Height * i / 4.0;
            context.DrawLine(gridPen, new Point(plot.X, y), new Point(plot.Right, y));
        }

        if (fixedMax is > 0)
            DrawYAxis(context, plot, maxY, byteAxis);

        DrawTimeAxis(context, plot, minX, maxX);

        foreach (var series in seriesList)
        {
            var brush = series.SeriesBrush;
            var pen = new Pen(brush, 1.75);
            var points = series.Points
                .Where(p => p.Value >= 0)
                .OrderBy(p => p.Ticks)
                .ToList();
            if (points.Count < 2)
                continue;

            if (FillArea)
            {
                var fill = new StreamGeometry();
                using (var fillContext = fill.Open())
                {
                    var firstX = MapX(plot, points[0].Ticks, minX, maxX);
                    fillContext.BeginFigure(new Point(firstX, plot.Bottom), true);
                    foreach (var point in points)
                    {
                        fillContext.LineTo(new Point(
                            MapX(plot, point.Ticks, minX, maxX),
                            MapY(plot, point.Value, maxY)));
                    }

                    var lastX = MapX(plot, points[^1].Ticks, minX, maxX);
                    fillContext.LineTo(new Point(lastX, plot.Bottom));
                    fillContext.EndFigure(true);
                }

                var color = brush.Color;
                context.DrawGeometry(
                    new SolidColorBrush(Color.FromArgb(42, color.R, color.G, color.B)),
                    null,
                    fill);
            }

            var geo = new StreamGeometry();
            using (var ctx = geo.Open())
            {
                for (var i = 0; i < points.Count; i++)
                {
                    var p = points[i];
                    var x = MapX(plot, p.Ticks, minX, maxX);
                    var y = MapY(plot, p.Value, maxY);
                    if (i == 0)
                        ctx.BeginFigure(new Point(x, y), false);
                    else
                        ctx.LineTo(new Point(x, y));
                }
            }

            context.DrawGeometry(null, pen, geo);
        }

        if (_hoverTicks is { } ticks)
            DrawHover(context, plot, seriesList, minX, maxX, maxY, ticks);
    }

    private void DrawYAxis(DrawingContext context, Rect plot, double maxY, bool byteAxis)
    {
        var muted = new SolidColorBrush(LabelColor);
        for (var i = 0; i <= 4; i++)
        {
            var fraction = i / 4.0;
            var value = maxY * (1.0 - fraction);
            var y = plot.Y + plot.Height * fraction;
            var label = byteAxis ? PerformanceValueFormatter.Format(value, "bytes")
                : maxY <= 100 && Math.Abs(maxY - 100) < 0.01
                ? $"{value:0}%"
                : $"{value:0.##}";
            var text = new FormattedText(
                label,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                ChartTypeface,
                9,
                muted);
            var ty = y - text.Height / 2;
            if (i == 0)
                ty = plot.Y;
            else if (i == 4)
                ty = plot.Bottom - text.Height;
            context.DrawText(text, new Point(byteAxis ? plot.X - text.Width - 8 : plot.X + 4, ty));
        }
    }

    private void DrawTimeAxis(DrawingContext context, Rect plot, long minX, long maxX)
    {
        var span = TimeSpan.FromTicks(Math.Max(1, maxX - minX));
        var (tickCount, format) = ResolveAxisStyle(Interval, span);
        var muted = new SolidColorBrush(LabelColor);
        var tickPen = new Pen(new SolidColorBrush(GridColor), 1);

        for (var i = 0; i <= tickCount; i++)
        {
            var t = minX + (maxX - minX) * i / tickCount;
            var x = MapX(plot, t, minX, maxX);
            context.DrawLine(tickPen, new Point(x, plot.Bottom), new Point(x, plot.Bottom + 4));

            var label = LocalDisplayTime(t).ToString(format);
            var text = new FormattedText(
                label,
                System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                ChartTypeface,
                10,
                muted);

            var tx = x - text.Width / 2;
            if (i == 0)
                tx = plot.X;
            else if (i == tickCount)
                tx = plot.Right - text.Width;

            context.DrawText(text, new Point(tx, plot.Bottom + 6));
        }
    }

    private void DrawHover(
        DrawingContext context,
        Rect plot,
        List<PerformanceSeriesView> seriesList,
        long minX,
        long maxX,
        double maxY,
        long hoverTicks)
    {
        var pt = new Point(MapX(plot, hoverTicks, minX, maxX), PinnedTicks != null ? plot.Y : _pointer?.Y ?? plot.Y);
        var crossPen = new Pen(new SolidColorBrush(Color.FromArgb(128, AccentColor.R, AccentColor.G, AccentColor.B)), 1.25);
        context.DrawLine(crossPen, new Point(pt.X, plot.Y), new Point(pt.X, plot.Bottom));

        foreach (var series in seriesList)
        {
            if (series.HoverSample is not { } sample)
                continue;
            var x = MapX(plot, sample.Ticks, minX, maxX);
            var y = MapY(plot, sample.Value, maxY);
            context.DrawEllipse(series.SeriesBrush, null, new Point(x, y), 3.5, 3.5);
        }

        // Only the timestamp floats over the plot, regardless of the CPU count.
        var text = new FormattedText(
            (PinnedTicks != null ? "Pinned · " : "") + LocalDisplayTime(hoverTicks).ToString("G"),
            System.Globalization.CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,
            ChartTypeface,
            11,
            new SolidColorBrush(ShellAppearance.ReadableColor(TitleColor, TooltipColor)));
        const double pad = 8;
        var width = text.Width + pad * 2;
        var height = text.Height + pad * 2;
        var boxX = pt.X + 14 + width <= plot.Right ? pt.X + 14 : Math.Max(plot.X, pt.X - width - 14);
        var boxY = Math.Max(plot.Y, pt.Y - height - 8);
        var box = new Rect(boxX, boxY, width, height);
        context.FillRectangle(new SolidColorBrush(TooltipColor), box, 6);
        context.DrawRectangle(new Pen(new SolidColorBrush(AccentColor), 1), box, 6);
        context.DrawText(text, new Point(boxX + pad, boxY + pad));
    }

    private static (int TickCount, string Format) ResolveAxisStyle(RrdArchiveInterval interval, TimeSpan span)
        => interval switch
        {
            RrdArchiveInterval.FiveSecond => (5, span.TotalMinutes <= 15 ? "HH:mm:ss" : "HH:mm"),
            RrdArchiveInterval.OneMinute => (6, "HH:mm"),
            RrdArchiveInterval.OneHour => (7, "MMM d HH:mm"),
            RrdArchiveInterval.OneDay => (6, "MMM d"),
            _ => (5, "g")
        };

    internal static DateTime LocalDisplayTime(long utcTicks, TimeZoneInfo? timeZone = null)
        => TimeZoneInfo.ConvertTimeFromUtc(new DateTime(utcTicks, DateTimeKind.Utc), timeZone ?? TimeZoneInfo.Local);

    private static RrdPoint? Nearest(IReadOnlyList<RrdPoint> points, long ticks)
    {
        RrdPoint? best = null;
        var bestDistance = long.MaxValue;
        for (var i = 0; i < points.Count; i++)
        {
            var point = points[i];
            if (point.Value < 0 || !double.IsFinite(point.Value))
                continue;
            var distance = Math.Abs(point.Ticks - ticks);
            // Newest first, so keep the earlier sample on a tie.
            if (distance <= bestDistance)
            {
                best = point;
                bestDistance = distance;
            }
        }

        return best;
    }

    private static double MapX(Rect plot, long ticks, long minX, long maxX)
        => plot.X + (ticks - minX) * plot.Width / (maxX - minX);

    private static double MapY(Rect plot, double value, double maxY)
        => plot.Bottom - Math.Clamp(value / maxY, 0, 1) * plot.Height;

    /// <summary>
    /// Series ink for lines, area fills, and hover markers. Shifts <paramref name="colorHex"/>
    /// only as far as needed to stay readable on <paramref name="plotColor"/>.
    /// </summary>
    internal static Color ReadableSeriesColor(string colorHex, Color plotColor) =>
        ShellAppearance.ReadableColor(Color.Parse(colorHex), plotColor);

}
