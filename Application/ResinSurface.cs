using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MindWeave;

// The editor atlas supplies masks; the shared blurred field supplies the glass behind text.
public sealed class ResinSurface : FrameworkElement
{
    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(ResinSurface), new PropertyMetadata(false, StateChanged));
    public static readonly DependencyProperty HoverProperty = DependencyProperty.Register(nameof(Hover), typeof(bool), typeof(ResinSurface), new PropertyMetadata(false, StateChanged));
    public static readonly DependencyProperty QuietProperty = DependencyProperty.Register(nameof(Quiet), typeof(bool), typeof(ResinSurface), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty AmountProperty = DependencyProperty.Register(nameof(Amount), typeof(double), typeof(ResinSurface), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Brush Film = GlassMaterials.Film(.64), Contour = GlassMaterials.Contour(1), Selection = GlassMaterials.Selection(1);
    private static readonly Brush Gold = new SolidColorBrush(Color.FromRgb(211, 190, 29));
    private static readonly Brush Wash = new LinearGradientBrush(Color.FromArgb(50, 225, 207, 35), Color.FromArgb(0, 225, 207, 35), 0);
    private static readonly Pen Rim = new(new SolidColorBrush(Color.FromArgb(34, 173, 178, 173)), 1);
    private MainWindow? host;
    private Rect sourceRect = Rect.Empty;
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public bool Hover { get => (bool)GetValue(HoverProperty); set => SetValue(HoverProperty, value); }
    public bool Quiet { get => (bool)GetValue(QuietProperty); set => SetValue(QuietProperty, value); }
    private double Amount { get => (double)GetValue(AmountProperty); set => SetValue(AmountProperty, value); }

    public ResinSurface()
    {
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            Detach();
            host = Window.GetWindow(this) as MainWindow;
            if (host is not null && !host.SceneRoot.IsAncestorOf(this)) host = null;
            BeginAnimation(AmountProperty, null); Amount = Active ? 1 : Hover ? .65 : 0;
            if (host?.Backdrop is { } backdrop)
            {
                backdrop.TextureChanged += InvalidateVisual;
                LayoutUpdated += UpdateMapping;
            }
            UpdateMapping(null, EventArgs.Empty);
        };
        Unloaded += (_, _) =>
        {
            Detach();
            BeginAnimation(AmountProperty, null);
        };
    }

    private void Detach()
    {
        if (host?.Backdrop is { } backdrop) backdrop.TextureChanged -= InvalidateVisual;
        LayoutUpdated -= UpdateMapping; host = null; sourceRect = Rect.Empty;
    }

    private void UpdateMapping(object? sender, EventArgs e)
    {
        if (host is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        // LayoutUpdated can run after removal, before WPF delivers Unloaded.
        if (!host.SceneRoot.IsAncestorOf(this))
        {
            if (!sourceRect.IsEmpty) { sourceRect = Rect.Empty; InvalidateVisual(); }
            return;
        }
        var bounds = TransformToAncestor(host.SceneRoot).TransformBounds(new Rect(RenderSize));
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var next = new Rect(-bounds.X * ActualWidth / bounds.Width, -bounds.Y * ActualHeight / bounds.Height,
            host.SceneRoot.ActualWidth * ActualWidth / bounds.Width, host.SceneRoot.ActualHeight * ActualHeight / bounds.Height);
        if (next == sourceRect) return;
        sourceRect = next; InvalidateVisual();
    }

    private static void StateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var surface = (ResinSurface)d;
        surface.BeginAnimation(AmountProperty, new DoubleAnimation(surface.Active ? 1 : surface.Hover ? .65 : 0, TimeSpan.FromSeconds(.13))
        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth <= 1 || ActualHeight <= 1) return;
        var rect = new Rect(.5, .5, ActualWidth - 1, ActualHeight - 1);
        dc.PushClip(new RectangleGeometry(rect, 6, 6));
        dc.PushOpacity(Quiet ? Amount * .7 : 1);
        if (host?.Backdrop.Frosted is { } image && sourceRect.Width > 0) dc.DrawImage(image, sourceRect);
        else dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(39, 40, 41)), null, rect);
        dc.DrawRectangle(Film, null, rect);
        dc.DrawRoundedRectangle(null, Rim, rect, 6, 6);
        dc.Pop();
        if (Amount > .001)
        {
            dc.PushOpacity(Amount);
            dc.PushOpacityMask(Selection); dc.DrawRectangle(Wash, null, rect); dc.Pop();
            dc.PushOpacity(.30); dc.PushOpacityMask(Contour); dc.DrawRectangle(Gold, null, rect); dc.Pop(); dc.Pop();
            dc.Pop();
        }
        dc.Pop();
    }
}
