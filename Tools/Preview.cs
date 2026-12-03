using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MindWeave;

internal static class Preview
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Contains("--windows")) { var nativeApp = new App(); nativeApp.InitializeComponent(); if (args.Contains("--interactions")) LiveInteractionChecks.Run(); else WindowChecks.Run(); return; }
        if (args.Contains("--protocols")) { ProtocolChecks.Run().GetAwaiter().GetResult(); return; }
        if (args.Contains("--interactions")) { var interactionApp = new App(); interactionApp.InitializeComponent(); InteractionChecks.Run(); return; }
        var output = Path.GetFullPath(args.Length > 0 ? args[0] : "Preview");
        Directory.CreateDirectory(output);
        var app = new App(); app.InitializeComponent();
        if (args.Contains("--checks")) FunctionalChecks.Run(Path.GetFullPath("Tools/simple.doc"));
        var window = new MainWindow();
        var root = (Grid)window.Content;
        var project = new MindProject { Title = "未命名项目" };
        Set(window, "current", project);
        Call(window, "RenderProject");
        Layout(); Capture("01-empty");
        Assert(((FrameworkElement)window.FindName("Drawer")).Visibility == Visibility.Collapsed, "Drawer starts closed");
        Assert(((Canvas)window.FindName("WorldCanvas")).Children.Count == 0, "Initial map is empty");
        Assert(((FrameworkElement)window.FindName("CanvasViewport")).ActualWidth == root.ActualWidth, "Canvas fills window");
        Assert(window.WindowStyle == WindowStyle.None && window.WindowState == WindowState.Maximized, "Borderless starts maximized");
        Assert(window.Icon is not null, "Window icon loads from embedded ICO");

        project.Title = "MindWeave";
        var center = new MindNode { Title = "项目", X = -150, Y = -40 };
        var design = new MindNode { Title = "界面设计", ParentId = center.Id, X = 180, Y = -175 };
        var agent = new MindNode { Title = "智能体接入", ParentId = center.Id, X = 180, Y = 95 };
        project.Nodes.AddRange([center, design, agent]);
        Set(window, "selectedNode", design);
        ((List<MindNode>)Get(window, "selectedNodes")!).Add(design);
        Call(window, "RenderProject"); Call(window, "ShowDrawer", 1); Layout(); Capture("02-node");
        Assert(MindMapService.IsValid(project), "Sample map validates");
        Call(window, "ShowDrawer", 2); ((TextBox)window.FindName("AgentTaskBox")).Text = "读取项目文档，整理为思维导图，并指出可以合并的任务。"; Layout(); Capture("03-agent");
        var provider = (TextBox)window.FindName("ProviderBox");
        var model = (TextBox)window.FindName("ModelBox"); var endpoint = (TextBox)window.FindName("EndpointBox");
        model.Text = "my-model-v3"; endpoint.Text = "https://api.example.test/v1"; provider.Text = "自定义服务商";
        var connection = (ProviderSettings)Call(window, "CurrentProvider")!;
        Assert(connection.Provider == provider.Text && connection.Model == model.Text && connection.Endpoint == endpoint.Text, "Custom provider names do not overwrite models or endpoints");
        var before = ((FrameworkElement)window.FindName("CanvasViewport")).ActualWidth;
        Call(window, "ShowDrawer", 3); ((ComboBox)window.FindName("LanguageBox")).SelectedIndex = 1; I18n.Set("en"); Layout(); Capture("04-settings-en");
        Assert(app.Resources["智能体"].Equals("Agent"), "Language switch updates resources");
        Assert(((FrameworkElement)window.FindName("CanvasViewport")).ActualWidth == before, "Drawer does not resize canvas");
        ((ComboBox)window.FindName("LanguageBox")).SelectedIndex = 0; I18n.Set("zh-CN");
        Layout(960, 640); Capture("05-compact");
        Call(window, "ApplyWindowMode", "windowed"); Assert(window.WindowStyle == WindowStyle.SingleBorderWindow, "Windowed mode restores native border");
        Call(window, "ApplyWindowMode", "fullscreen"); Assert(window.WindowStyle == WindowStyle.None && window.ResizeMode == ResizeMode.NoResize && window.WindowState == WindowState.Maximized, "Fullscreen mode applies");
        Call(window, "ApplyWindowMode", "borderless"); Assert(window.WindowStyle == WindowStyle.None && window.ResizeMode == ResizeMode.CanResize, "Borderless remains resizable");
        var viewport = (FrameworkElement)window.FindName("CanvasViewport");
        var anchor = ((FrameworkElement)((Canvas)window.FindName("WorldCanvas")).Children.OfType<Border>().First(b => ReferenceEquals(b.Tag, center)));
        var expected = new Point(viewport.ActualWidth / 2 + center.X, viewport.ActualHeight / 2 + center.Y);
        Assert((anchor.TranslatePoint(new Point(), viewport) - expected).Length < 1, "Map coordinates align with viewport");
        window.Backdrop.Dispose();
        Console.WriteLine("Offscreen WPF rendering and layout checks passed. No user data written; no cloud requests.");

        void Layout(double width = 1440, double height = 900)
        {
            root.Measure(new Size(width, height)); root.Arrange(new Rect(0, 0, width, height)); root.UpdateLayout();
            Call(window, "ApplyCanvasTransform");
            var drawer = (FrameworkElement)window.FindName("Drawer"); drawer.RenderTransform = Transform.Identity;
            window.Backdrop.Refresh();
            foreach (var surface in Descendants(root).OfType<ResinSurface>()) surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            root.UpdateLayout();
        }
        void Capture(string name)
        {
            var image = new RenderTargetBitmap((int)root.ActualWidth, (int)root.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render(root);
            var pixels = new byte[4]; image.CopyPixels(new Int32Rect((int)root.ActualWidth - 80, (int)root.ActualHeight - 80, 1, 1), pixels, 4, 0);
            Assert(pixels[3] == 255, "Background is present in " + name);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(output, name + ".png")); encoder.Save(file);
        }
    }
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); Console.WriteLine("PASS " + message); }
    private static object? Get(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Set(object target, string name, object value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? Call(object target, string name, params object[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
