using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using static MindWeave.I18n;

namespace MindWeave;

public partial class MainWindow
{
    private readonly UserSettings preferences = UserSettings.Load();
    private bool loadingPreferences;
    private int drawerPage;
    private string lastWindowMode = "borderless";
    private string activeWindowMode = "borderless";
    private WindowPlacement? windowPlacement;
    private readonly DrawingBrush dots = CreateDots();
    public GlassBackdrop Backdrop => backdrop;
    public FrameworkElement SceneRoot => RootGrid;

    private static DrawingBrush CreateDots()
    {
        var drawing = new GeometryDrawing(new SolidColorBrush(Color.FromArgb(29, 190, 197, 192)), null, new EllipseGeometry(new Point(16, 16), .8, .8));
        drawing.Freeze();
        return new DrawingBrush(drawing) { TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 32, 32), Viewport = new Rect(0, 0, 32, 32) };
    }

    private void InitializeShell()
    {
        loadingPreferences = true;
        I18n.Set(preferences.Language);
        LanguageBox.SelectedIndex = preferences.Language == "en" ? 1 : 0;
        WindowModeBox.SelectedIndex = preferences.WindowMode switch { "windowed" => 1, "fullscreen" => 2, _ => 0 };
        MotionCheck.IsChecked = preferences.Motion; SoundCheck.IsChecked = preferences.Sound;
        backdrop.Animate = preferences.Motion;
        ProviderBox.Text = preferences.Provider;
        ProtocolBox.SelectedItem = ProtocolBox.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == preferences.Protocol) ?? ProtocolBox.Items[0];
        ModelBox.Text = preferences.Model; EndpointBox.Text = preferences.Endpoint;
        DotField.Fill = dots;
        windowPlacement = new WindowPlacement(this, () => activeWindowMode);
        StateChanged += (_, _) => { UpdateWindowChrome(); windowPlacement.Refresh(); };
        Closed += (_, _) => windowPlacement.Dispose();
        ApplyWindowMode(preferences.WindowMode);
        loadingPreferences = false;
        Loaded += (_, _) => { ApplyCanvasTransform(); };
    }

    private void ShowDrawer(int page)
    {
        drawerPage = page;
        var pages = new[] { ProjectsScroll, InspectorScroll, ReviewScroll, SettingsScroll };
        var tabs = new[] { ProjectTab, NodeTab, ReviewTab, SettingsTab };
        for (var i = 0; i < pages.Length; i++) { pages[i].Visibility = i == page ? Visibility.Visible : Visibility.Collapsed; tabs[i].Tag = i == page ? "active" : null; }
        if (Drawer.Visibility != Visibility.Visible)
        {
            Drawer.Visibility = Visibility.Visible;
            var slide = new TranslateTransform(); Drawer.RenderTransform = slide;
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-16, 0, TimeSpan.FromSeconds(.16)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }
        DrawerHandle.Content = "‹";
        DrawerHandle.Margin = new Thickness(370, 0, 0, 0);
    }
    private void CloseDrawer() { Drawer.Visibility = Visibility.Collapsed; DrawerHandle.Content = "›"; DrawerHandle.Margin = new Thickness(0); }
    private void ToggleDrawer_Click(object sender, RoutedEventArgs e) { if (Drawer.IsVisible) CloseDrawer(); else ShowDrawer(drawerPage); }
    private void ProjectTab_Click(object sender, RoutedEventArgs e) => ShowDrawer(0);
    private void Settings_Click(object sender, RoutedEventArgs e) => ShowDrawer(3);

    private void ToolbarMenu(object sender, params MenuItem[] items)
    {
        var menu = CreateMenu(); foreach (var item in items) menu.Items.Add(item);
        menu.PlacementTarget = (UIElement)sender; menu.Placement = PlacementMode.Bottom; menu.VerticalOffset = 5; menu.IsOpen = true;
    }
    private void FileMenu_Click(object sender, RoutedEventArgs e) => ToolbarMenu(sender,
        MenuAction("新建项目", () => NewProject_Click(sender, e)), MenuAction("项目", () => ShowDrawer(0)),
        MenuAction("打开", () => Import_Click(sender, e)), MenuAction("保存", () => SaveDocument(false)),
        MenuAction("另存为", () => SaveDocument(true)), MenuAction("导出", () => Export_Click(sender, e)));
    private void EditMenu_Click(object sender, RoutedEventArgs e)
    {
        var undoItem = MenuAction("撤销", () => Undo_Click(sender, e)); undoItem.IsEnabled = undo.Count > 0;
        var redoItem = MenuAction("重做", () => Redo_Click(sender, e)); redoItem.IsEnabled = redo.Count > 0;
        ToolbarMenu(sender, undoItem, redoItem, MenuAction("新建子主题", () => AddNode(selectedNode)), MenuAction("新建同级主题", () => AddNode(selectedNode, true)),
            MenuAction(linkMode ? "取消关联" : "建立关联", () => Link_Click(sender, e)), MenuAction("删除主题", DeleteSelection));
    }
    private void ViewMenu_Click(object sender, RoutedEventArgs e) => ToolbarMenu(sender,
        MenuAction("放大", () => ZoomIn_Click(sender, e)), MenuAction("缩小", () => ZoomOut_Click(sender, e)),
        MenuAction("适配画布", FitCanvas), MenuAction("整理布局", () => { RecordUndo(); LayoutService.Apply(current, true); RenderProject(); FitCanvas(); SaveSoon(); }),
        MenuAction("全屏", ToggleFullscreen));

    private void Preferences_Changed(object sender, RoutedEventArgs e)
    {
        if (loadingPreferences || !IsLoaded) return;
        preferences.Language = (LanguageBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "zh-CN";
        var mode = (WindowModeBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "borderless";
        if (preferences.WindowMode != mode) ApplyWindowMode(mode);
        preferences.WindowMode = mode;
        preferences.Motion = MotionCheck.IsChecked == true; preferences.Sound = SoundCheck.IsChecked == true;
        backdrop.Animate = preferences.Motion;
        I18n.Set(preferences.Language); RenderSuggestions(); RenderMap();
        SavePreferences();
    }

    private void ApplyWindowMode(string mode)
    {
        activeWindowMode = mode;
        WindowState = WindowState.Normal;
        WindowStyle = mode == "windowed" ? WindowStyle.SingleBorderWindow : WindowStyle.None;
        ResizeMode = mode == "fullscreen" ? ResizeMode.NoResize : ResizeMode.CanResize;
        if (mode != "windowed") WindowState = WindowState.Maximized;
        UpdateWindowChrome(); windowPlacement?.Refresh();
    }
    private void UpdateWindowChrome()
    {
        var maximized = WindowState == WindowState.Maximized;
        WindowChrome.SetWindowChrome(this, activeWindowMode == "borderless" ? new WindowChrome
        {
            CaptionHeight = 0, ResizeBorderThickness = new Thickness(maximized ? 0 : 6),
            GlassFrameThickness = new Thickness(0), CornerRadius = new CornerRadius(0), UseAeroCaptionButtons = false
        } : null);
        MaximizeButton.Content = maximized ? "❐" : "□";
        MaximizeButton.SetResourceReference(ToolTipProperty, maximized ? "还原" : "最大化");
    }
    private void ToggleFullscreen()
    {
        var next = preferences.WindowMode == "fullscreen" ? lastWindowMode : "fullscreen";
        if (preferences.WindowMode != "fullscreen") lastWindowMode = preferences.WindowMode;
        loadingPreferences = true; ApplyWindowMode(next); preferences.WindowMode = next;
        WindowModeBox.SelectedIndex = next switch { "windowed" => 1, "fullscreen" => 2, _ => 0 }; loadingPreferences = false;
        SavePreferences();
    }
    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (FindVisualParent<ButtonBase>((DependencyObject)e.OriginalSource) is not null || preferences.WindowMode == "fullscreen") return;
        if (e.ClickCount == 2) Maximize_Click(sender, e);
        else if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }
    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) { if (preferences.WindowMode == "fullscreen") ToggleFullscreen(); else WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; }
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void SavePreferences()
    {
        preferences.Provider = ProviderBox.Text.Trim();
        preferences.Protocol = (ProtocolBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto";
        preferences.Model = ModelBox.Text.Trim(); preferences.Endpoint = EndpointBox.Text.Trim();
        try { preferences.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CanvasStatus.Text = T("无法保存：") + ex.Message; }
    }
    private void CancelAnalysis_Click(object sender, RoutedEventArgs e) { reviewCancellation?.Cancel(); agentCancellation?.Cancel(); }
}
