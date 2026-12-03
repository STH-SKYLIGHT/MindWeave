using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MindWeave;

internal static class InteractionChecks
{
    public static void Run()
    {
        var window = new MainWindow();
        var root = (Grid)window.Content;
        var surfaces = new HashSet<ResinSurface>();
        var projects = (ObservableCollection<MindProject>)Get(window, "projects")!;
        projects.Clear();
        var first = ProjectStore.Create("First"); var second = ProjectStore.Create("Second");
        projects.Add(first); projects.Add(second); Set(window, "current", first);
        Set(window, "selectedNode", null); ((List<MindNode>)Get(window, "selectedNodes")!).Clear();
        Call(window, "RenderProject"); Call(window, "ShowDrawer", 0);
        try
        {
            Layout();
            var surface = new ResinSurface { Width = 120, Height = 60 };
            root.Children.Add(surface); Layout();
            root.Children.Remove(surface);
            Call(surface, "UpdateMapping", null, EventArgs.Empty);
            Assert((Rect)Get(surface, "sourceRect")! == Rect.Empty, "Detached material skips stale layout mapping before Unloaded");
            surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            Assert(SubscriptionCount(surface) == 0, "Unloaded material releases backdrop subscription");
            root.Children.Add(surface); Layout();
            surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            Assert(SubscriptionCount(surface) == 1, "Repeated Loaded does not duplicate subscriptions");
            Assert(!((Rect)Get(surface, "sourceRect")!).IsEmpty, "Reattached material resumes glass mapping");
            root.Children.Remove(surface); Layout();

            for (var i = 0; i < 30; i++)
            {
                Call(window, "AddNode", null, false); Layout();
                var project = (MindProject)Get(window, "current")!;
                var outline = (TreeView)window.FindName("OutlineTree");
                ((TreeViewItem)outline.Items[0]).IsSelected = true; Layout();
                ((TextBox)window.FindName("NodeTitleBox")).Text = "Root " + i; Layout();
                Call(window, "Undo_Click", window, new RoutedEventArgs()); Layout();
                Call(window, "Redo_Click", window, new RoutedEventArgs()); Layout();
                Call(window, "ShowDrawer", i % 4); Layout();
                Call(window, "CloseDrawer"); Layout();
                Call(window, "ShowDrawer", 0); Layout();
                var list = (ListBox)window.FindName("ProjectList");
                list.SelectedItem = list.Items.Cast<ListBoxItem>().First(item => ((MindProject)item.Tag).Id != project.Id); Layout();
                Assert(((MindProject)Get(window, "current")!).Id != project.Id, "Project selection switches to the other map", quiet: true);
                Assert(MindMapService.IsValid((MindProject)Get(window, "current")!), "Cycle " + i + " preserves map integrity", quiet: true);
            }
            Console.WriteLine("PASS 30 cycles of add, list selection, rename, undo/redo, drawer and project switching");
            SeedDrag(); Call(window, "AddNode", null, false); AssertGestureEnded("Add node during drag"); Layout();
            SeedDrag(); Call(window, "SelectOnly", ((MindProject)Get(window, "current")!).Nodes[0]); AssertGestureEnded("Change selection during drag"); Layout();
            SeedDrag(); Call(window, "Undo_Click", window, new RoutedEventArgs()); AssertGestureEnded("Undo during drag"); Layout();
            SeedDrag(); Call(window, "Redo_Click", window, new RoutedEventArgs()); AssertGestureEnded("Redo during drag"); Layout();
            SeedDrag();
            var projectList = (ListBox)window.FindName("ProjectList");
            projectList.SelectedItem = projectList.Items.Cast<ListBoxItem>().First(item => !ReferenceEquals(item.Tag, Get(window, "current")));
            AssertGestureEnded("Switch project during drag"); Layout();
            SeedDrag();
            ((FrameworkElement)window.FindName("CanvasViewport")).RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = System.Windows.Input.Mouse.LostMouseCaptureEvent });
            AssertGestureEnded("Lost mouse capture clears drag");
            SeedDrag(); Call(window, "AddProject", ProjectStore.Create("Imported")); AssertGestureEnded("Import during drag"); Layout();
            var originalId = first.Id;
            Call(window, "AddProject", first); Layout();
            Assert(projects.Select(project => project.Id).Distinct().Count() == projects.Count && first.Id == originalId, "Repeated import preserves original project and uses a unique cache identity");
            Assert(surfaces.All(surface => SubscriptionCount(surface) <= 1), "Live materials have no duplicate callbacks");
        }
        finally
        {
            ((DispatcherTimer)Get(window, "saveTimer")!).Stop();
            foreach (var surface in surfaces) surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            window.Backdrop.Dispose(); ((MediaPlayer)Get(window, "clickPlayer")!).Close();
        }
        Console.WriteLine("PASS interaction regression checks; no user data written");

        int SubscriptionCount(ResinSurface target) => (Get(window.Backdrop, "TextureChanged") as Delegate)?.GetInvocationList().Count(callback => ReferenceEquals(callback.Target, target)) ?? 0;
        void SeedDrag()
        {
            var node = ((MindProject)Get(window, "current")!).Nodes[0];
            Set(window, "draggedNode", node); Set(window, "dragRecorded", true);
            var origins = (Dictionary<string, Point>)Get(window, "dragOrigins")!; origins.Clear(); origins[node.Id] = new Point(node.X, node.Y);
        }
        void AssertGestureEnded(string label) => Assert(Get(window, "draggedNode") is null && !(bool)Get(window, "dragRecorded")! && ((Dictionary<string, Point>)Get(window, "dragOrigins")!).Count == 0, label);
        void Layout()
        {
            // Exercise the interval between tree removal and WPF's deferred Unloaded event.
            foreach (var old in surfaces.Where(surface => !root.IsAncestorOf(surface)).ToArray())
            {
                Call(old, "UpdateMapping", null, EventArgs.Empty);
                old.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent)); surfaces.Remove(old);
                Assert(SubscriptionCount(old) == 0, "Removed material no longer retains its window", quiet: true);
            }
            root.Measure(new Size(1440, 900)); root.Arrange(new Rect(0, 0, 1440, 900)); root.UpdateLayout();
            Call(window, "ApplyCanvasTransform");
            foreach (var surface in Descendants(root).OfType<ResinSurface>())
                if (surfaces.Add(surface)) surface.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            root.UpdateLayout();
        }
    }
    private static void Assert(bool value, string message, bool quiet = false) { if (!value) throw new InvalidOperationException(message); if (!quiet) Console.WriteLine("PASS " + message); }
    private static object? Get(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
    private static IEnumerable<DependencyObject> Descendants(DependencyObject node)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
