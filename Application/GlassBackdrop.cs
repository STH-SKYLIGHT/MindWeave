using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MindWeave;

public sealed class GlassBackdrop : IDisposable
{
    private static readonly (double X, double Y, double Radius, double Phase)[] Seeds =
    [
        (.14, .28, .033, .3), (.36, .64, .029, 1.8), (.54, .29, .038, 3.5),
        (.74, .65, .032, 4.7), (.91, .32, .024, 2.5), (.14, .85, .018, 5.6)
    ];
    private readonly Image target;
    private readonly DispatcherTimer timer;
    private WriteableBitmap? bitmap;
    public WriteableBitmap? Frosted { get; private set; }
    public event Action? TextureChanged;
    public bool Animate { get; set; } = true;
    private float[] field = [];
    private float[] work = [];
    private byte[] pixels = [];
    private byte[] frostedPixels = [];
    private int height;
    private Point pointer = new(.5, .5), clickPoint;
    private double clickedAt = -1, lastTime;
    private bool disposed;

    public GlassBackdrop(Image target)
    {
        this.target = target;
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(42) };
        timer.Tick += (_, _) => RenderFrame();
        timer.Start();
    }

    public void UpdatePointer(Point location, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        var targetPoint = new Point(Math.Clamp(location.X / size.Width, 0, 1), Math.Clamp(location.Y / size.Height, 0, 1));
        pointer = new Point(pointer.X + (targetPoint.X - pointer.X) * .12, pointer.Y + (targetPoint.Y - pointer.Y) * .12);
    }

    public void Pulse(Point location, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        lastTime = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        if (lastTime - clickedAt < .45) return;
        clickPoint = new Point(Math.Clamp(location.X / size.Width, 0, 1), Math.Clamp(location.Y / size.Height, 0, 1));
        clickedAt = lastTime;
    }

    private void EnsureBitmap(double width, double actualHeight)
    {
        var nextHeight = Math.Clamp((int)Math.Round(256 * actualHeight / Math.Max(1, width)), 64, 256);
        if (bitmap is not null && height == nextHeight) return;
        height = nextHeight;
        bitmap = new WriteableBitmap(256, height, 96, 96, PixelFormats.Bgra32, null);
        Frosted = new WriteableBitmap(256, height, 96, 96, PixelFormats.Bgra32, null);
        field = new float[256 * height]; work = new float[field.Length]; pixels = new byte[field.Length * 4]; frostedPixels = new byte[pixels.Length];
        target.Source = bitmap;
        TextureChanged?.Invoke();
    }

    private void RenderFrame()
    {
        if (disposed || !target.IsVisible || Window.GetWindow(target)?.WindowState == WindowState.Minimized) return;
        if (!Animate && bitmap is not null) return;
        Refresh();
    }

    public void Refresh()
    {
        var size = (target.Parent as FrameworkElement)?.RenderSize ?? target.RenderSize;
        if (disposed || size.Width < 1 || size.Height < 1) return;
        EnsureBitmap(size.Width, size.Height);
        lastTime = Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        var aspect = size.Width / size.Height;
        var time = lastTime * .32;
        var pointerOffsetX = (pointer.X - .5) * .095;
        var pointerOffsetY = (pointer.Y - .5) * .075;
        Span<(double X, double Y, double R)> balls = stackalloc (double, double, double)[Seeds.Length];
        for (var i = 0; i < Seeds.Length; i++)
        {
            var seed = Seeds[i];
            var phase = time * (.65 + i * .09) + seed.Phase;
            var follow = i % 2 == 0 ? .8 : -.45;
            balls[i] = ((seed.X + .065 * Math.Sin(phase) + pointerOffsetX * follow) * aspect,
                seed.Y + .08 * Math.Cos(phase * .83 + seed.Phase) + pointerOffsetY * follow,
                seed.Radius * (1 + .28 * Math.Sin(phase * .71 + seed.Phase)));
        }
        var age = clickedAt < 0 ? 1 : (lastTime - clickedAt) / .7;
        var pulse = Ease(age * 8) * (1 - Ease(age));
        var pulseRadius = .075 + .065 * Ease(age);
        var pulseScale = 1 / (pulseRadius * pulseRadius);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < 256; x++)
        {
            var u = (x + .5) / 256; var v = (y + .5) / height;
            var px = u * aspect; var py = v; var sum = 0d;
            foreach (var ball in balls)
            {
                var dx = px - ball.X; var dy = py - ball.Y;
                sum += ball.R / (dx * dx + dy * dy + .008);
            }
            var dxp = px - clickPoint.X * aspect; var dyp = py - clickPoint.Y;
            var touch = pulse > 0 ? pulse * (1 - Ease((dxp * dxp + dyp * dyp) * pulseScale)) : 0;
            sum += touch * .14;
            var body = Ease((sum - .72) / .95);
            var shoulder = Ease((sum - .66) / .38) * (1 - Ease((sum - 1.04) / .58));
            var fade = .7 + .3 * Ease(Math.Min(Math.Min(u, 1 - u), Math.Min(v, 1 - v)) * 6);
            field[y * 256 + x] = (float)(18 + 7 * (1 - v) + fade * (body * (20 + 12 * (1 - v)) + shoulder * 7) + touch * 5);
        }
        Blur(1);
        for (var i = 0; i < field.Length; i++) SetGray(pixels, i, (byte)Math.Clamp((int)Math.Round(field[i]), 0, 255));
        for (var pass = 0; pass < 3; pass++) Blur(5);
        for (var i = 0; i < field.Length; i++) SetGray(frostedPixels, i, (byte)Math.Clamp((int)Math.Round(field[i]), 0, 255));
        bitmap?.WritePixels(new Int32Rect(0, 0, 256, height), pixels, 256 * 4, 0);
        Frosted?.WritePixels(new Int32Rect(0, 0, 256, height), frostedPixels, 256 * 4, 0);
    }

    private static void SetGray(byte[] targetPixels, int index, byte gray)
    {
        var offset = index * 4;
        targetPixels[offset] = gray; targetPixels[offset + 1] = gray; targetPixels[offset + 2] = gray; targetPixels[offset + 3] = 255;
    }

    private void Blur(int radius)
    {
        var weight = 1f / (radius * 2 + 1);
        for (var y = 0; y < height; y++)
        {
            var row = y * 256; var sum = 0f;
            for (var k = -radius; k <= radius; k++) sum += field[row + Math.Clamp(k, 0, 255)];
            for (var x = 0; x < 256; x++)
            {
                work[row + x] = sum * weight;
                sum += field[row + Math.Min(x + radius + 1, 255)] - field[row + Math.Max(x - radius, 0)];
            }
        }
        for (var x = 0; x < 256; x++)
        {
            var sum = 0f;
            for (var k = -radius; k <= radius; k++) sum += work[Math.Clamp(k, 0, height - 1) * 256 + x];
            for (var y = 0; y < height; y++)
            {
                field[y * 256 + x] = sum * weight;
                sum += work[Math.Min(y + radius + 1, height - 1) * 256 + x] - work[Math.Max(y - radius, 0) * 256 + x];
            }
        }
    }

    private static double Ease(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true; timer.Stop(); target.Source = null;
        field = []; work = []; pixels = []; frostedPixels = []; bitmap = Frosted = null; TextureChanged = null;
    }
}

public static class GlassMaterials
{
    private static readonly BitmapImage Atlas = LoadAtlas();
    private static readonly Dictionary<(int X, int Y, int Width, int Height), CroppedBitmap> Regions = [];
    private static BitmapImage LoadAtlas()
    {
        var image = new BitmapImage();
        image.BeginInit(); image.UriSource = new Uri("pack://application:,,,/MindWeave;component/Assets/EventWorkflowGlass.png");
        image.CacheOption = BitmapCacheOption.OnLoad; image.EndInit(); image.Freeze();
        return image;
    }

    public static ImageBrush Film(double opacity = .35) => Slice(0, 0, 256, 128, opacity);
    public static ImageBrush Selection(double opacity = .2) => Slice(256, 0, 256, 128, opacity);
    public static ImageBrush Contour(double opacity = .36) => Slice(256, 128, 256, 128, opacity);
    public static ImageBrush Hatches(double opacity = .2) => Slice(128, 128, 128, 64, opacity);
    private static ImageBrush Slice(double x, double y, double width, double height, double opacity)
    {
        var key = ((int)x, (int)y, (int)width, (int)height);
        if (!Regions.TryGetValue(key, out var region))
        {
            region = new CroppedBitmap(Atlas, new Int32Rect(key.Item1, key.Item2, key.Item3, key.Item4)); region.Freeze(); Regions[key] = region;
        }
        var brush = new ImageBrush(region)
        {
            Stretch = Stretch.Fill, TileMode = TileMode.None, Opacity = opacity
        };
        brush.Freeze();
        return brush;
    }
}
