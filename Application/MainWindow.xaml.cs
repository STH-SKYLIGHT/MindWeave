using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using static MindWeave.I18n;

namespace MindWeave;

public partial class MainWindow : Window
{
    private readonly ObservableCollection<MindProject> projects;
    private readonly List<MindNode> selectedNodes = [];
    private readonly Stack<string> undo = new(), redo = new();
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly GlassBackdrop backdrop;
    private readonly MediaPlayer clickPlayer = new();
    private MindProject current;
    private MindNode? selectedNode, draggedNode;
    private Point dragStart, panStart, panOrigin, marqueeStart;
    private readonly Dictionary<string, Point> dragOrigins = [];
    private bool dragRecorded;
    private bool panning, marquing, changingControls, linkMode, pendingUndo;
    private double zoom = 1, panX, panY, lastSound;
    private string? linkSource;
    private CancellationTokenSource? reviewCancellation;
    private List<RelationSuggestion> currentSuggestions = [];
    private string? reviewedSnapshot;
    private readonly Dictionary<string, Border> nodeCards = [];
    private readonly Dictionary<string, TreeViewItem> outlineItems = [];
    private (string Id, string? ParentId)[] outlineStructure = [];
    private string? outlineProjectId;

    public MainWindow()
    {
        InitializeComponent();
        KeyDown += Window_KeyDown;
        CanvasViewport.LostMouseCapture += (_, e) => { if (ReferenceEquals(e.OriginalSource, CanvasViewport)) EndCanvasGesture(); };
        projects = new ObservableCollection<MindProject>(ProjectStore.Load());
        current = projects[0];
        backdrop = new GlassBackdrop(BackdropImage);
        saveTimer.Tick += (_, _) => SaveNow();
        clickPlayer.Open(new Uri(System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "editorclick.mp3"), UriKind.Absolute));
        clickPlayer.Volume = .42;
        InitializeShell();
        RootGrid.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler((_, _) => PlayClick()), true);
        RootGrid.MouseMove += (_, e) => backdrop.UpdatePointer(e.GetPosition(RootGrid), RootGrid.RenderSize);
        RootGrid.PreviewMouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source && FindVisualParent<ButtonBase>(source) is null)
                backdrop.Pulse(e.GetPosition(RootGrid), RootGrid.RenderSize);
        };
        Closing += (_, e) =>
        {
            if (!TrySave()) e.Cancel = !Confirm("无法保存：", "自动缓存失败，仍要关闭？未手动保存的修改将丢失。");
            else SavePreferences();
        };
        Closed += (_, _) => { reviewCancellation?.Cancel(); agentCancellation?.Cancel(); saveTimer.Stop(); backdrop.Dispose(); clickPlayer.Close(); };
        NodeTitleBox.LostKeyboardFocus += (_, _) => pendingUndo = false;
        NodeBodyBox.LostKeyboardFocus += (_, _) => pendingUndo = false;
        RenderProjectList();
        RenderProject();
    }

    private static T? FindVisualParent<T>(DependencyObject child) where T : DependencyObject
    {
        while (child is not null)
        {
            if (child is T match) return match;
            child = child is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(child) : LogicalTreeHelper.GetParent(child);
        }
        return null;
    }

    private void PlayClick()
    {
        if (!preferences.Sound) return;
        var now = Environment.TickCount64 / 1000d;
        if (now - lastSound < .045) return;
        lastSound = now;
        try { clickPlayer.Stop(); clickPlayer.Position = TimeSpan.Zero; clickPlayer.Play(); } catch { }
    }

    private void RenderProjectList()
    {
        var previous = changingControls;
        changingControls = true;
        try
        {
            if (!ProjectList.Items.Cast<ListBoxItem>().Select(item => ((MindProject)item.Tag).Id).SequenceEqual(projects.Select(project => project.Id)))
            {
                ProjectList.Items.Clear();
                foreach (var project in projects)
                    ProjectList.Items.Add(new ListBoxItem { Tag = project, Padding = new Thickness(10, 8, 8, 8), Margin = new Thickness(0, 1, 0, 2), FontSize = 13 });
            }
            for (var i = 0; i < projects.Count; i++)
            {
                var item = (ListBoxItem)ProjectList.Items[i];
                item.Tag = projects[i]; item.Content = projects[i].Title;
                if (projects[i].Id == current.Id) ProjectList.SelectedItem = item;
            }
        }
        finally { changingControls = previous; }
    }

    private void RenderProject()
    {
        RenderSelection();
        RenderProjectList();
        RenderOutline();
    }

    private void RenderSelection()
    {
        var previous = changingControls;
        changingControls = true;
        try
        {
            ProjectTitleBox.Text = current.Title;
            TitleLabel.Text = current.Title;
            NodeTitleBox.Text = selectedNode?.Title ?? "";
            NodeBodyBox.Text = selectedNode?.Body ?? "";
            NodeTitleBox.IsEnabled = selectedNode is not null;
            NodeBodyBox.IsEnabled = selectedNode is not null;
            InspectorEmpty.Visibility = selectedNode is null ? Visibility.Visible : Visibility.Collapsed;
            NodeFields.Visibility = selectedNode is null ? Visibility.Collapsed : Visibility.Visible;
            NodePathText.Text = selectedNode is null ? "" : MindMapService.PathOf(selectedNode, current);
            NodeRelations.Children.Clear();
            if (selectedNode is not null)
            foreach (var relation in current.Relations.Where(r => r.From == selectedNode.Id || r.To == selectedNode.Id))
            {
                var other = current.Nodes.FirstOrDefault(n => n.Id == (relation.From == selectedNode.Id ? relation.To : relation.From));
                if (other is null) continue;
                var button = new Button { Content = other.Title, Style = (Style)FindResource("TextButton"), HorizontalContentAlignment = HorizontalAlignment.Left };
                button.Click += (_, _) => FocusNodes([other.Id]); NodeRelations.Children.Add(button);
            }
        }
        finally { changingControls = previous; }
        RenderMap();
        ApplyCanvasTransform();
    }

    private void RenderOutline()
    {
        var previous = changingControls;
        changingControls = true;
        try
        {
            var structure = current.Nodes.Select(node => (node.Id, node.ParentId));
            if (outlineProjectId != current.Id || !outlineStructure.SequenceEqual(structure))
            {
                OutlineTree.Items.Clear(); outlineItems.Clear();
                var children = current.Nodes.Where(node => node.ParentId is not null).GroupBy(node => node.ParentId!).ToDictionary(group => group.Key, group => group.ToList());
                foreach (var root in current.Nodes.Where(node => node.ParentId is null)) OutlineTree.Items.Add(CreateOutlineItem(root, children));
                outlineProjectId = current.Id; outlineStructure = structure.ToArray();
            }
            foreach (var node in current.Nodes)
            {
                var item = outlineItems[node.Id];
                item.Tag = node; item.Header = node.Title;
            }
            if (OutlineTree.SelectedItem is TreeViewItem selected && !ReferenceEquals(selected.Tag, selectedNode)) selected.IsSelected = false;
            if (selectedNode is not null && outlineItems.TryGetValue(selectedNode.Id, out var active)) active.IsSelected = true;
        }
        finally { changingControls = previous; }
    }

    private TreeViewItem CreateOutlineItem(MindNode node, Dictionary<string, List<MindNode>> children)
    {
        var item = new TreeViewItem { Header = node.Title, Tag = node, IsExpanded = !current.Collapsed.Contains(node.Id), FontSize = 13 };
        outlineItems.Add(node.Id, item);
        if (children.TryGetValue(node.Id, out var list)) foreach (var child in list) item.Items.Add(CreateOutlineItem(child, children));
        return item;
    }

    private void RenderMap()
    {
        foreach (var path in WorldCanvas.Children.OfType<System.Windows.Shapes.Path>().ToArray()) WorldCanvas.Children.Remove(path);
        var liveIds = current.Nodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in nodeCards.Keys.Where(id => !liveIds.Contains(id)).ToArray()) { WorldCanvas.Children.Remove(nodeCards[id]); nodeCards.Remove(id); }
        if (current.Nodes.Count == 0) return;
        var byId = current.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        foreach (var node in current.Nodes.Where(node => node.ParentId is not null && byId.ContainsKey(node.ParentId)))
        {
            var parent = byId[node.ParentId!];
            var x1 = WorldCanvas.Width / 2 + parent.X + 124; var y1 = WorldCanvas.Height / 2 + parent.Y + 38;
            var x2 = WorldCanvas.Width / 2 + node.X + 124; var y2 = WorldCanvas.Height / 2 + node.Y + 38;
            var reach = Math.Clamp(Math.Abs(x2 - x1) * .42, 55, 180);
            var geometry = new PathGeometry([new PathFigure(new Point(x1, y1), [new BezierSegment(new Point(x1 + Math.Sign(x2 - x1) * reach, y1), new Point(x2 - Math.Sign(x2 - x1) * reach, y2), new Point(x2, y2), true)], false)]);
            WorldCanvas.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(115, 164, 184, 178)), StrokeThickness = 1.5, IsHitTestVisible = false });
        }
        foreach (var relation in current.Relations)
        {
            if (!byId.TryGetValue(relation.From, out var first) || !byId.TryGetValue(relation.To, out var second)) continue;
            var x1 = WorldCanvas.Width / 2 + first.X + 124; var y1 = WorldCanvas.Height / 2 + first.Y + 38;
            var x2 = WorldCanvas.Width / 2 + second.X + 124; var y2 = WorldCanvas.Height / 2 + second.Y + 38;
            var geometry = new PathGeometry([new PathFigure(new Point(x1, y1), [new BezierSegment(new Point(x1 + (x2 - x1) * .4, y1 - 45), new Point(x1 + (x2 - x1) * .6, y2 - 45), new Point(x2, y2), true)], false)]);
            WorldCanvas.Children.Add(new System.Windows.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Color.FromArgb(180, 148, 191, 203)), StrokeThickness = 2, StrokeDashArray = new DoubleCollection { 3, 2 }, IsHitTestVisible = false });
        }
        foreach (var node in current.Nodes)
        {
            if (!nodeCards.TryGetValue(node.Id, out var card) || !ReferenceEquals(card.Tag, node))
            {
                if (card is not null) WorldCanvas.Children.Remove(card);
                card = CreateNodeCard(node); nodeCards[node.Id] = card;
                Panel.SetZIndex(card, 1); WorldCanvas.Children.Add(card);
            }
            var layers = (Grid)card.Child;
            var selected = selectedNodes.Contains(node);
            ((ResinSurface)layers.Children[0]).Active = selected;
            var text = (TextBlock)layers.Children[1];
            text.Text = string.IsNullOrWhiteSpace(node.Title) ? T("未命名主题") : node.Title;
            text.Foreground = (Brush)FindResource(selected ? "AccentGold" : "TextPrimary");
            Canvas.SetLeft(card, WorldCanvas.Width / 2 + node.X); Canvas.SetTop(card, WorldCanvas.Height / 2 + node.Y);
        }
    }

    private Border CreateNodeCard(MindNode node)
    {
        var selected = selectedNodes.Contains(node);
        var text = new TextBlock { Text = node.Title.Length == 0 ? T("未命名主题") : node.Title, Foreground = (Brush)FindResource(selected ? "AccentGold" : "TextPrimary"), FontSize = 14, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 52, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(17, 10, 17, 10), IsHitTestVisible = false };
        var layers = new Grid();
        var surface = new ResinSurface { Active = selected };
        layers.Children.Add(surface); layers.Children.Add(text);
        var card = new Border { Width = 248, Height = 76, Background = Brushes.Transparent, Child = layers, Tag = node, Cursor = Cursors.Hand };
        card.MouseEnter += (_, _) => surface.Hover = true;
        card.MouseLeave += (_, _) => surface.Hover = false;
        Canvas.SetLeft(card, WorldCanvas.Width / 2 + node.X); Canvas.SetTop(card, WorldCanvas.Height / 2 + node.Y);
        card.MouseLeftButtonDown += (_, e) =>
        {
            CanvasViewport.Focus();
            if (e.ClickCount > 1) { SelectOnly(node); ShowDrawer(1); NodeTitleBox.Focus(); NodeTitleBox.SelectAll(); e.Handled = true; return; }
            if (linkMode && linkSource is not null) { CompleteLink(node); e.Handled = true; return; }
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                EndCanvasGesture();
                if (!selectedNodes.Remove(node)) selectedNodes.Add(node);
                selectedNode = selectedNodes.LastOrDefault(); RenderProject(); e.Handled = true; return;
            }
            if (!selectedNodes.Contains(node)) SelectOnly(node);
            draggedNode = node; dragStart = e.GetPosition(CanvasViewport); dragRecorded = false;
            dragOrigins.Clear(); foreach (var item in selectedNodes) dragOrigins[item.Id] = new Point(item.X, item.Y);
            CanvasViewport.CaptureMouse(); e.Handled = true;
        };
        card.MouseRightButtonUp += (_, e) => { SelectOnly(node); ShowNodeMenu(CanvasViewport, e.GetPosition(CanvasViewport)); e.Handled = true; };
        return card;
    }

    private void ShowNodeMenu(FrameworkElement target, Point point)
    {
        var menu = CreateMenu();
        menu.Items.Add(MenuAction("新建子主题", () => AddNode(targetNode: selectedNode)));
        menu.Items.Add(MenuAction("新建同级主题", () => AddNode(sibling: true, targetNode: selectedNode)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuAction("建立关联", () => BeginLink(selectedNode)));
        menu.Items.Add(MenuAction("删除主题", DeleteSelection));
        menu.PlacementTarget = target; menu.Placement = PlacementMode.MousePoint; menu.IsOpen = true;
    }

    private ContextMenu CreateMenu() => new() { FontFamily = FontFamily, FontSize = 13 };

    private MenuItem MenuAction(string title, Action action)
    {
        var item = new MenuItem { Header = T(title) };
        item.Click += (_, _) => { PlayClick(); action(); };
        return item;
    }

    private void ApplyCanvasTransform()
    {
        if (CanvasViewport is null) return;
        CanvasScale.ScaleX = zoom; CanvasScale.ScaleY = zoom;
        CanvasTranslation.X = CanvasViewport.ActualWidth / 2 + panX - WorldCanvas.Width / 2 * zoom;
        CanvasTranslation.Y = CanvasViewport.ActualHeight / 2 + panY - WorldCanvas.Height / 2 * zoom;
        var spacing = Math.Clamp(32 * zoom, 24, 48);
        dots.Viewport = new Rect(panX % spacing, panY % spacing, spacing, spacing);
    }
    private void SelectOnly(MindNode? node) { EndCanvasGesture(); PlayClick(); pendingUndo = false; selectedNode = node; selectedNodes.Clear(); if (node is not null) selectedNodes.Add(node); RenderProject(); }
    private void RecordUndo() { undo.Push(Serialize(current)); if (undo.Count > 80) { var keep = undo.Take(80).Reverse().ToArray(); undo.Clear(); foreach (var state in keep) undo.Push(state); } redo.Clear(); }
    private static string Serialize(MindProject project) => JsonSerializer.Serialize(project);

    private void SaveSoon() { saveTimer.Stop(); saveTimer.Start(); }
    private void SaveNow() { saveTimer.Stop(); TrySave(); }
    private bool TrySave()
    {
        try { ProjectStore.Save(projects); return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CanvasStatus.Text = T("无法保存：") + ex.Message; return false; }
    }
    private void AddNode(MindNode? targetNode = null, bool sibling = false)
    {
        EndCanvasGesture();
        if (current.Nodes.Count >= 1600) { ShowMessage("主题数量已达到 1600 上限。"); return; }
        RecordUndo();
        if (current.Nodes.Count == 0)
        {
            var root = new MindNode { Title = T("新主题"), X = -124, Y = -38 }; current.Nodes.Add(root); SelectOnly(root); SaveSoon(); ShowDrawer(1); NodeTitleBox.Focus(); NodeTitleBox.SelectAll(); return;
        }
        targetNode ??= selectedNode ?? current.Nodes.FirstOrDefault(node => node.ParentId is null);
        var parentId = sibling ? targetNode?.ParentId ?? current.Nodes.FirstOrDefault(node => node.ParentId is null)?.Id : targetNode?.Id;
        var siblings = current.Nodes.Where(node => node.ParentId == parentId).ToArray();
        var parent = current.Nodes.FirstOrDefault(n => n.Id == parentId);
        var child = new MindNode { ParentId = parentId, Title = T("新主题"), X = (parent?.X ?? 0) + 310, Y = siblings.Length == 0 ? parent?.Y ?? 0 : siblings.Max(node => node.Y) + 112 };
        current.Nodes.Add(child); SelectOnly(child); SaveSoon(); ShowDrawer(1); NodeTitleBox.Focus(); NodeTitleBox.SelectAll();
    }

    private void DeleteSelection()
    {
        EndCanvasGesture();
        if (selectedNode is null) return;
        var target = selectedNode;
        if (!Confirm("删除主题", "删除此主题，并将它的子主题提升到上一级？")) return;
        RecordUndo();
        var removed = selectedNodes.Select(n => n.Id).ToHashSet(StringComparer.Ordinal);
        var byId = current.Nodes.ToDictionary(n => n.Id);
        foreach (var node in current.Nodes.Where(n => !removed.Contains(n.Id)))
            while (node.ParentId is { } parent && removed.Contains(parent)) node.ParentId = byId[parent].ParentId;
        current.Nodes.RemoveAll(n => removed.Contains(n.Id));
        var roots = current.Nodes.Where(n => n.ParentId is null).ToArray();
        foreach (var root in roots.Skip(1)) root.ParentId = roots[0].Id;
        current.Relations.RemoveAll(relation => removed.Contains(relation.From) || removed.Contains(relation.To));
        SelectOnly(target.ParentId is not null ? current.Nodes.FirstOrDefault(node => node.Id == target.ParentId) : current.Nodes.FirstOrDefault()); SaveSoon();
    }

    private void BeginLink(MindNode? node)
    {
        if (node is null) return;
        linkSource = node.Id; linkMode = true; CanvasStatus.Text = T("选择另一个主题以建立关联 · Esc 取消");
    }

    private void CompleteLink(MindNode node)
    {
        if (linkSource is null || linkSource == node.Id) { CancelLink(); return; }
        if (current.Relations.Any(relation => relation.From == linkSource && relation.To == node.Id || relation.To == linkSource && relation.From == node.Id)) { ShowMessage("这两个主题已经有关联。"); CancelLink(); return; }
        RecordUndo(); current.Relations.Add(new MindRelation { From = linkSource, To = node.Id });
        CancelLink(); SelectOnly(node); SaveSoon();
    }

    private void CancelLink() { linkMode = false; linkSource = null; CanvasStatus.Text = ""; }

    private bool Confirm(string title, string message) => new PromptWindow(this, T(title), T(message), null, true).ShowDialog() == true;
    private string? Prompt(string title, string message, string initial = "") => new PromptWindow(this, T(title), T(message), T(initial), false).ShowDialog() == true ? PromptWindow.Result : null;

    private void ShowMessage(string message) => new PromptWindow(this, "MindWeave", T(message), null, false, T("知道了")).ShowDialog();

    private void NewProject_Click(object sender, RoutedEventArgs e)
    {
        if (projects.Count >= 100) { ShowMessage("项目列表已达到 100 个上限。"); return; }
        var title = Prompt("新建项目", "项目名称", "未命名项目");
        if (title is null) return;
        AddProject(ProjectStore.Create(title));
    }

    private void ProjectList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (changingControls || ProjectList.SelectedItem is not ListBoxItem { Tag: MindProject project } || project.Id == current.Id) return;
        EndCanvasGesture();
        PlayClick();
        reviewCancellation?.Cancel(); CancelLink(); pendingUndo = false;
        current = project; selectedNode = null; selectedNodes.Clear(); undo.Clear(); redo.Clear(); zoom = 1; panX = panY = 0; currentSuggestions.Clear(); SuggestionsList.Children.Clear(); ReviewStatus.Text = ""; RenderProject(); FitCanvas();
    }

    private void ProjectTitle_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (changingControls || current is null) return;
        var title = ProjectTitleBox.Text.Trim();
        if (title.Length > 0) current.Title = title;
        TitleLabel.Text = current.Title;
        var root = current.Nodes.FirstOrDefault(node => node.ParentId is null);
        if (root is not null && root.Title == "新主题") root.Title = current.Title;
        RenderProjectList(); SaveSoon();
    }

    private void OutlineTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (changingControls || e.NewValue is not TreeViewItem { Tag: MindNode node }) return;
        if (ReferenceEquals(node, selectedNode) || !current.Nodes.Contains(node)) return;
        EndCanvasGesture(); PlayClick(); pendingUndo = false;
        selectedNode = node; selectedNodes.Clear(); selectedNodes.Add(node);
        // Selection can fire while WPF is generating containers; do not mutate that tree here.
        RenderSelection();
    }

    private void NodeTitle_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (changingControls || selectedNode is null) return;
        if (!pendingUndo) { RecordUndo(); pendingUndo = true; }
        selectedNode.Title = NodeTitleBox.Text; NodePathText.Text = MindMapService.PathOf(selectedNode, current); RenderMap(); RenderOutline(); SaveSoon();
    }

    private void NodeBody_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (changingControls || selectedNode is null) return;
        if (!pendingUndo) { RecordUndo(); pendingUndo = true; }
        selectedNode.Body = NodeBodyBox.Text; SaveSoon();
    }

    private void CanvasViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var point = e.GetPosition(CanvasViewport); var old = zoom; var next = Math.Clamp(zoom * (e.Delta > 0 ? 1.1 : 1 / 1.1), .2, 2.5);
        panX = point.X - CanvasViewport.ActualWidth / 2 - (point.X - CanvasViewport.ActualWidth / 2 - panX) * next / old;
        panY = point.Y - CanvasViewport.ActualHeight / 2 - (point.Y - CanvasViewport.ActualHeight / 2 - panY) * next / old;
        zoom = next; ApplyCanvasTransform(); e.Handled = true;
    }

    private void CanvasViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        CanvasViewport.Focus();
        if (e.OriginalSource is DependencyObject source && FindVisualParent<Border>(source) is { } border && FindVisualParent<Canvas>(border) == WorldCanvas) return;
        EndCanvasGesture();
        if (e.ChangedButton == MouseButton.Middle || e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space))
        { panning = true; panStart = e.GetPosition(CanvasViewport); panOrigin = new Point(panX, panY); CanvasViewport.CaptureMouse(); e.Handled = true; return; }
        if (e.ChangedButton != MouseButton.Left) return;
        marquing = true; marqueeStart = e.GetPosition(CanvasViewport); selectedNodes.Clear(); selectedNode = null; RenderProject();
        MarqueeBorder.Visibility = Visibility.Visible; Canvas.SetLeft(MarqueeBorder, marqueeStart.X); Canvas.SetTop(MarqueeBorder, marqueeStart.Y); MarqueeBorder.Width = 0; MarqueeBorder.Height = 0;
        CanvasViewport.CaptureMouse();
    }

    private void CanvasViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!CanvasViewport.IsMouseCaptured) { EndCanvasGesture(); return; }
        if (draggedNode is not null && e.LeftButton == MouseButtonState.Pressed)
        {
            var point = e.GetPosition(CanvasViewport); var delta = (point - dragStart) / zoom;
            if (!dragRecorded && delta.Length < 3) return;
            if (!dragRecorded) { RecordUndo(); dragRecorded = true; }
            foreach (var node in current.Nodes)
                if (dragOrigins.TryGetValue(node.Id, out var origin)) { node.X = origin.X + delta.X; node.Y = origin.Y + delta.Y; }
            RenderMap(); return;
        }
        if (panning)
        {
            var point = e.GetPosition(CanvasViewport); panX = panOrigin.X + point.X - panStart.X; panY = panOrigin.Y + point.Y - panStart.Y; ApplyCanvasTransform(); return;
        }
        if (!marquing) return;
        var currentPoint = e.GetPosition(CanvasViewport); var left = Math.Min(marqueeStart.X, currentPoint.X); var top = Math.Min(marqueeStart.Y, currentPoint.Y);
        var width = Math.Abs(marqueeStart.X - currentPoint.X); var height = Math.Abs(marqueeStart.Y - currentPoint.Y);
        Canvas.SetLeft(MarqueeBorder, left); Canvas.SetTop(MarqueeBorder, top); MarqueeBorder.Width = width; MarqueeBorder.Height = height;
        selectedNodes.Clear();
        var selection = new Rect(left, top, width, height);
        foreach (var child in WorldCanvas.Children.OfType<Border>())
        {
            var point = child.TransformToAncestor(CanvasViewport).Transform(new Point(0, 0));
            if (selection.IntersectsWith(new Rect(point, new Size(child.Width * zoom, child.Height * zoom))) && child.Tag is MindNode node) selectedNodes.Add(node);
        }
        selectedNode = selectedNodes.FirstOrDefault(); RenderMap();
    }

    private void CanvasViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if ((draggedNode is not null || marquing) && e.ChangedButton == MouseButton.Left) { EndCanvasGesture(); RenderProject(); return; }
        if (panning && e.ChangedButton is MouseButton.Middle or MouseButton.Left) EndCanvasGesture();
    }

    private void EndCanvasGesture()
    {
        if (draggedNode is null && !dragRecorded && !panning && !marquing && dragOrigins.Count == 0) return;
        if (dragRecorded) SaveSoon();
        draggedNode = null; dragRecorded = panning = marquing = false; dragOrigins.Clear();
        MarqueeBorder.Visibility = Visibility.Collapsed;
        if (CanvasViewport.IsMouseCaptured) CanvasViewport.ReleaseMouseCapture();
    }

    private void CanvasViewport_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && FindVisualParent<Border>(source) is { Tag: MindNode }) return;
        var menu = CreateMenu();
        menu.Items.Add(MenuAction("新建主题", () => AddNode()));
        if (selectedNode is not null) { menu.Items.Add(MenuAction("新建子主题", () => AddNode(targetNode: selectedNode))); menu.Items.Add(MenuAction("建立关联", () => BeginLink(selectedNode))); }
        menu.PlacementTarget = CanvasViewport; menu.Placement = PlacementMode.MousePoint; menu.IsOpen = true; e.Handled = true;
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e) { if (CanvasViewport is null) return; ApplyCanvasTransform(); }
    private void AddChild_Click(object sender, RoutedEventArgs e) => AddNode(targetNode: selectedNode);
    private void AddSibling_Click(object sender, RoutedEventArgs e) => AddNode(sibling: true, targetNode: selectedNode);
    private void Link_Click(object sender, RoutedEventArgs e) { if (linkMode) CancelLink(); else BeginLink(selectedNode); }
    private void DeleteNode_Click(object sender, RoutedEventArgs e) => DeleteSelection();
    private void NodeTab_Click(object sender, RoutedEventArgs e) => ShowDrawer(1);
    private void ReviewTab_Click(object sender, RoutedEventArgs e) => OpenReview();
    private void OpenReview_Click(object sender, RoutedEventArgs e) => OpenReview();
    private void OpenReview() => ShowDrawer(2);
    private void ZoomIn_Click(object sender, RoutedEventArgs e) { zoom = Math.Min(2.5, zoom * 1.15); ApplyCanvasTransform(); }
    private void ZoomOut_Click(object sender, RoutedEventArgs e) { zoom = Math.Max(.2, zoom / 1.15); ApplyCanvasTransform(); }
    private void Fit_Click(object sender, RoutedEventArgs e) => FitCanvas();

    private void FitCanvas()
    {
        if (current.Nodes.Count == 0) { zoom = 1; panX = panY = 0; ApplyCanvasTransform(); return; }
        var minX = current.Nodes.Min(node => node.X); var maxX = current.Nodes.Max(node => node.X) + 248;
        var minY = current.Nodes.Min(node => node.Y); var maxY = current.Nodes.Max(node => node.Y) + 76;
        zoom = Math.Clamp(Math.Min((CanvasViewport.ActualWidth - 80) / Math.Max(300, maxX - minX), (CanvasViewport.ActualHeight - 100) / Math.Max(220, maxY - minY)), .25, 1.25);
        panX = -(minX + maxX) / 2 * zoom; panY = -(minY + maxY) / 2 * zoom; ApplyCanvasTransform();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11) { ToggleFullscreen(); e.Handled = true; return; }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.S) { SaveDocument(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)); e.Handled = true; return; }
        if (e.Key == Key.Escape)
        {
            if (linkMode) CancelLink();
            else if (draggedNode is not null || marquing || panning)
            {
                foreach (var node in current.Nodes)
                    if (dragOrigins.TryGetValue(node.Id, out var origin)) { node.X = origin.X; node.Y = origin.Y; }
                EndCanvasGesture(); RenderProject();
            }
            else if (Drawer.IsVisible) CloseDrawer();
            else if (preferences.WindowMode == "fullscreen") ToggleFullscreen();
            e.Handled = true; return;
        }
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox) return;
        if (e.Key == Key.Escape && linkMode) { CancelLink(); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Z) { Undo_Click(sender, e); e.Handled = true; }
        else if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && e.Key == Key.Y) { Redo_Click(sender, e); e.Handled = true; }
        else if (e.Key == Key.Tab && selectedNode is not null) { AddNode(selectedNode); e.Handled = true; }
        else if (e.Key == Key.Enter && selectedNode is not null) { AddNode(sibling: true, targetNode: selectedNode); e.Handled = true; }
        else if (e.Key == Key.Delete && selectedNode is not null) DeleteSelection();
    }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        EndCanvasGesture();
        if (undo.Count == 0) return;
        redo.Push(Serialize(current)); current = JsonSerializer.Deserialize<MindProject>(undo.Pop())!; ReplaceCurrentProject(); pendingUndo = false; RenderProject(); SaveSoon();
    }

    private void Redo_Click(object sender, RoutedEventArgs e)
    {
        EndCanvasGesture();
        if (redo.Count == 0) return;
        undo.Push(Serialize(current)); current = JsonSerializer.Deserialize<MindProject>(redo.Pop())!; ReplaceCurrentProject(); pendingUndo = false; RenderProject(); SaveSoon();
    }

    private void ReplaceCurrentProject() { var index = projects.ToList().FindIndex(project => project.Id == current.Id); if (index >= 0) { current.DocumentPath = projects[index].DocumentPath; projects[index] = current; } selectedNode = current.Nodes.FirstOrDefault(node => node.Id == selectedNode?.Id); selectedNodes.Clear(); if (selectedNode is not null) selectedNodes.Add(selectedNode); }

    private void Import_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = MapFiles.OpenFilter, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (projects.Count >= 100) throw new InvalidDataException("项目列表已达到 100 个上限。");
            AddProject(MapFiles.Open(dialog.FileName));
        }
        catch (Exception ex) { ShowMessage(T("无法导入文件：") + ex.Message); }
    }

    private void Export_Click(object sender, RoutedEventArgs e)
    {
        if (current.Nodes.Count == 0) { ShowMessage("当前导图为空。"); return; }
        var dialog = new SaveFileDialog { FileName = SafeFileName(current.Title), Filter = MapFiles.ExportFilter };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            MapFiles.Save(current, dialog.FileName);
        }
        catch (Exception ex) { ShowMessage(T("无法导出文件：") + ex.Message); }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (agentBusy) return;
        if (!CloudConsent.IsChecked.GetValueOrDefault()) { ReviewStatus.Text = T("请先确认允许发送当前导图。"); return; }
        if (string.IsNullOrWhiteSpace(ApiKeyBox.Password)) { ApiFields.Visibility = Visibility.Visible; ReviewStatus.Text = T("请先填写 API 密钥。"); return; }
        if (current.Nodes.Count < 2) { ReviewStatus.Text = T("至少需要两个主题才能分析。"); return; }
        var settings = CurrentProvider();
        SavePreferences();
        var snapshot = Serialize(current);
        var reviewProject = JsonSerializer.Deserialize<MindProject>(snapshot)!;
        reviewCancellation?.Cancel(); reviewCancellation?.Dispose(); reviewCancellation = new CancellationTokenSource();
        SetAgentBusy(true); ReviewStatus.Text = T("正在审阅现有关系…"); currentSuggestions.Clear(); SuggestionsList.Children.Clear(); AgentResultPanel.Children.Clear();
        try
        {
            var results = await RelationReviewService.AnalyzeAsync(reviewProject, settings, reviewCancellation.Token);
            if (snapshot != Serialize(current)) { ReviewStatus.Text = T("导图已变更，请重新审阅。"); return; }
            currentSuggestions = results; reviewedSnapshot = snapshot;
            ReviewStatus.Text = currentSuggestions.Count == 0 ? T("没有发现需要提交的建议。") : preferences.Language == "en" ? $"{currentSuggestions.Count} suggestions" : $"{currentSuggestions.Count} 条建议";
            RenderSuggestions();
        }
        catch (OperationCanceledException) { ReviewStatus.Text = T("已取消。"); }
        catch (Exception ex) { ReviewStatus.Text = ex.Message; }
        finally { SetAgentBusy(false); }
    }

    private void RenderSuggestions()
    {
        SuggestionsList.Children.Clear();
        foreach (var suggestion in currentSuggestions)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 0, 0, 12) };
            var title = new TextBlock { Text = $"{KindName(suggestion.Kind)}  ·  {Math.Round(suggestion.Confidence * 100)}%", FontSize = 13, Foreground = suggestion.Kind switch { "merge" => (Brush)FindResource("AccentGold"), "connect" => (Brush)FindResource("AccentBlue"), _ => (Brush)FindResource("TextSecondary") }, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 7) };
            panel.Children.Add(title);
            for (var i = 0; i < suggestion.NodeIds.Count; i++)
            {
                if (i > 0) panel.Children.Add(new TextBlock { Text = "↔", Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 1, 0, 1) });
                var nodeId = suggestion.NodeIds[i]; var node = current.Nodes.FirstOrDefault(item => item.Id == nodeId);
                panel.Children.Add(new TextBlock { Text = node?.Title ?? T("已删除主题"), FontSize = 14, Foreground = (Brush)FindResource("TextPrimary"), TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = i < suggestion.Paths.Count ? suggestion.Paths[i] : "", FontSize = 12, Foreground = (Brush)FindResource("TextMuted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 5) });
            }
            panel.Children.Add(new TextBlock { Text = suggestion.Reason, FontSize = 13, Foreground = (Brush)FindResource("TextSecondary"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) });
            if (suggestion.Status.Length == 0)
            {
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 9, 0, 0) };
                var focus = new Button { Content = T("定位"), Margin = new Thickness(0, 0, 6, 0) }; focus.Click += (_, _) => FocusNodes(suggestion.NodeIds); actions.Children.Add(focus);
                var accept = new Button { Content = T(suggestion.Kind == "keepSeparate" ? "保持分开" : "采纳"), Style = suggestion.Kind == "merge" ? (Style)FindResource("PrimaryButton") : (Style)FindResource(typeof(Button)), Margin = new Thickness(0, 0, 6, 0) }; accept.Click += (_, _) => ApplySuggestion(suggestion); actions.Children.Add(accept);
                var reject = new Button { Content = T("忽略") }; reject.Click += (_, _) => { suggestion.Status = "ignored"; RenderSuggestions(); }; actions.Children.Add(reject);
                panel.Children.Add(actions);
            }
            else panel.Children.Add(new TextBlock { Text = T(suggestion.Status == "accepted" ? "已采纳" : suggestion.Status == "kept" ? "保持分开" : "已忽略"), FontSize = 12, Foreground = (Brush)FindResource("TextMuted"), Margin = new Thickness(0, 6, 0, 0) });
            var card = new Border { Padding = new Thickness(11), Child = panel };
            var film = new Grid { Margin = new Thickness(0, 0, 0, 10) }; film.Children.Add(new ResinSurface()); film.Children.Add(card);
            SuggestionsList.Children.Add(film);
        }
    }

    private static string KindName(string kind) => T(kind switch { "merge" => "合并建议", "connect" => "建立关联", _ => "保持分开" });

    private void ApplySuggestion(RelationSuggestion suggestion)
    {
        if (reviewedSnapshot != Serialize(current)) { ReviewStatus.Text = T("导图已变更，请重新审阅。"); return; }
        if (suggestion.Kind == "keepSeparate") { suggestion.Status = "kept"; RenderSuggestions(); return; }
        if (suggestion.Kind == "connect")
        {
            if (suggestion.NodeIds.Count != 2) return;
            var (a, b) = (suggestion.NodeIds[0], suggestion.NodeIds[1]);
            if (current.Relations.Any(relation => relation.From == a && relation.To == b || relation.From == b && relation.To == a)) { suggestion.Status = "accepted"; RenderSuggestions(); return; }
            RecordUndo(); current.Relations.Add(new MindRelation { From = a, To = b }); suggestion.Status = "accepted"; reviewedSnapshot = Serialize(current); RenderProject(); RenderSuggestions(); SaveSoon(); return;
        }
        var keep = current.Nodes.FirstOrDefault(node => node.Id == suggestion.KeepNodeId);
        var remove = current.Nodes.FirstOrDefault(node => suggestion.NodeIds.Contains(node.Id) && node.Id != suggestion.KeepNodeId);
        if (keep is null || remove is null) return;
        var mergedBody = !string.IsNullOrWhiteSpace(remove.Body) && !keep.Body.Contains(remove.Body, StringComparison.Ordinal) ? string.Join("\n\n", new[] { keep.Body, remove.Body }.Where(s => s.Length > 0)) : keep.Body;
        if (mergedBody.Length > 4000) { ShowMessage(preferences.Language == "en" ? "Combined notes exceed the limit. Edit the notes before merging." : "合并后的说明超过长度限制，请先整理说明再合并。"); return; }
        RecordUndo();
        keep.Body = mergedBody;
        foreach (var child in current.Nodes.Where(node => node.ParentId == remove.Id)) child.ParentId = keep.Id;
        current.Nodes.Remove(remove);
        foreach (var relation in current.Relations) { if (relation.From == remove.Id) relation.From = keep.Id; if (relation.To == remove.Id) relation.To = keep.Id; }
        current.Relations.RemoveAll(relation => relation.From == relation.To);
        current.Relations = current.Relations.DistinctBy(r => string.CompareOrdinal(r.From, r.To) < 0 ? (r.From, r.To) : (r.To, r.From)).ToList();
        suggestion.Status = "accepted"; reviewedSnapshot = Serialize(current);
        currentSuggestions.RemoveAll(s => s != suggestion && s.NodeIds.Contains(remove.Id));
        SelectOnly(keep); RenderSuggestions(); SaveSoon();
    }

    private void FocusNodes(List<string> ids)
    {
        var nodes = current.Nodes.Where(node => ids.Contains(node.Id)).ToArray(); if (nodes.Length == 0) return;
        EndCanvasGesture();
        selectedNodes.Clear(); selectedNodes.AddRange(nodes); selectedNode = nodes[0]; RenderProject();
        panX = -nodes.Average(node => node.X) * zoom; panY = -nodes.Average(node => node.Y) * zoom; ApplyCanvasTransform(); NodeTab_Click(this, new RoutedEventArgs());
    }

}
