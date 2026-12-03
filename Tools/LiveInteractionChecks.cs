using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using MindWeave;

internal static class LiveInteractionChecks
{
    public static void Run()
    {
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var confirmations = 0;
        EventManager.RegisterClassHandler(typeof(PromptWindow), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            var dialog = (PromptWindow)sender;
            dialog.Opacity = 0; confirmations++; dialog.DialogResult = true;
        }));
        var window = new MainWindow { WindowState = WindowState.Normal, ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        var projects = (ObservableCollection<MindProject>)Get(window, "projects")!;
        projects.Clear(); var first = ProjectStore.Create("Live A"); var second = ProjectStore.Create("Live B"); projects.Add(first); projects.Add(second);
        Set(window, "current", first); Set(window, "selectedNode", null); ((List<MindNode>)Get(window, "selectedNodes")!).Clear();
        Call(window, "RenderProject");
        try
        {
            window.Show(); Flush();
            for (var i = 0; i < 20; i++)
            {
                Call(window, "AddNode", null, false);
                Click("ProjectTab"); Flush();
                var tree = (TreeView)window.FindName("OutlineTree");
                var root = (TreeViewItem)tree.Items[0];
                root.IsExpanded = false; Flush(); root.IsExpanded = true; Flush();
                var selectedItem = root.Items.Count > 0 ? (TreeViewItem)root.Items[0] : root;
                Select(selectedItem); Flush();
                Assert(ReferenceEquals(Get(window, "selectedNode"), selectedItem.Tag), "Tree selection updates the model");
                Assert(ReferenceEquals(tree.Items[0], root), "Selecting a node preserves live tree containers");
                ((TextBox)window.FindName("NodeTitleBox")).Text = "Renamed " + i; Flush();
                Assert(ReferenceEquals(tree.Items[0], root), "Renaming preserves live tree containers");
                Call(window, "Undo_Click", window, new RoutedEventArgs()); Flush();
                Call(window, "Redo_Click", window, new RoutedEventArgs()); Flush();
                if (i % 4 == 3)
                {
                    Call(window, "DeleteSelection"); Flush();
                    Call(window, "Undo_Click", window, new RoutedEventArgs()); Flush();
                }
                var list = (ListBox)window.FindName("ProjectList");
                var projectId = ((MindProject)Get(window, "current")!).Id;
                list.SelectedItem = list.Items.Cast<ListBoxItem>().First(item => ((MindProject)item.Tag).Id != projectId); Flush();
                Assert(((MindProject)Get(window, "current")!).Id != projectId, "Live project list switches maps");
                Assert(projects.All(MindMapService.IsValid), "Maps stay valid after live interactions");
                if (i % 5 == 4) Console.WriteLine($"PASS live interaction cycles {i + 1}/20");
            }
            Assert(confirmations == 5, "Delete confirmations were exercised");
        }
        finally { window.Close(); Application.Current.Shutdown(); }
        Console.WriteLine("PASS real WPF window, dispatcher, container generation, selection, rename, undo/redo, delete and project switching; data confined to test output.");

        void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        void Select(TreeViewItem item)
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(item) ?? new TreeViewItemAutomationPeer(item);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)!).Select();
        }
    }
    private static void Flush()
    {
        for (var i = 0; i < 3; i++)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }
    }
    private static void Assert(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static object? Get(object target, string name) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);
    private static void Set(object target, string name, object? value) => target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);
    private static object? Call(object target, string name, params object?[] args) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, args);
}
