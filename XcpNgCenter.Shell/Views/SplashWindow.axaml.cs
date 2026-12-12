using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using XcpNgCenter.Shell.Services;

namespace XcpNgCenter.Shell.Views;

public partial class SplashWindow : Window
{
    public SplashWindow()
    {
        InitializeComponent();
        // Prefer the calendar build stamped at compile time (year.month.day.revision).
        BuildTagText.Text = ShellVersionInfo.TagDisplay;
        VersionText.Text = ShellVersionInfo.Codename;
        Loaded += (_, _) => StartAnimation();
    }

    // Keep motion on the compositor while the UI thread constructs the main window.
    private void StartAnimation()
    {
        if (ElementComposition.GetElementVisual(Banner) is not { } host)
            return;

        var compositor = host.Compositor;
        var outline = compositor.CreateCustomVisual(new Outline(Banner.CornerRadius.TopLeft));
        outline.Size = new Vector(Banner.Bounds.Width, Banner.Bounds.Height);
        ElementComposition.SetElementChildVisual(Banner, outline);
        outline.SendHandlerMessage(true);

        for (var i = 0; i < Dots.Children.Count; i++)
        {
            var pulse = compositor.CreateScalarKeyFrameAnimation();
            pulse.Duration = TimeSpan.FromMilliseconds(900);
            pulse.IterationBehavior = AnimationIterationBehavior.Forever;
            pulse.InsertKeyFrame(0, 0.4f);
            pulse.InsertKeyFrame(0.18f + i * 0.18f, 1);
            pulse.InsertKeyFrame(0.46f + i * 0.18f, 0.4f);
            pulse.InsertKeyFrame(1, 0.4f);
            ElementComposition.GetElementVisual(Dots.Children[i])?.StartAnimation(nameof(CompositionVisual.Opacity), pulse);
        }

        Closed += (_, _) =>
        {
            outline.SendHandlerMessage(false);
            ElementComposition.SetElementChildVisual(Banner, null);
        };
    }

    private sealed class Outline(double radius) : CompositionCustomVisualHandler
    {
        private static readonly Color Orange = Color.Parse(ShellAppearance.DefaultAccent);
        private static readonly Color Track = Color.FromArgb(45, Orange.R, Orange.G, Orange.B);
        private static readonly ImmutableGradientStop[] Stops =
        [
            new(0, Orange),
            new(0.012, Track),
            new(0.68, Track),
            new(0.92, Orange),
            new(1, Orange)
        ];
        private bool _running;
        private TimeSpan _start;

        public override void OnMessage(object message)
        {
            _running = message is true;
            if (!_running) return;
            _start = CompositionNow;
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnAnimationFrameUpdate()
        {
            if (!_running) return;
            Invalidate();
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext context)
        {
            const double stroke = 2;
            const double lapMilliseconds = 1600;
            var bounds = new Rect(0, 0, EffectiveSize.X, EffectiveSize.Y).Deflate(stroke / 2);
            var angle = (CompositionNow - _start).TotalMilliseconds % lapMilliseconds * (360d / lapMilliseconds);
            var brush = new ImmutableConicGradientBrush(Stops, angle: angle);
            context.DrawRectangle(new ImmutablePen(brush, stroke), bounds, (float)(radius - stroke / 2));
        }
    }
}
