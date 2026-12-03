using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using static MindWeave.I18n;

namespace MindWeave;

public partial class MainWindow
{
    private readonly List<TextDocument> agentDocuments = [];
    private string? agentDirectory;
    private CancellationTokenSource? agentCancellation;
    private bool agentBusy;

    private void ToggleApi_Click(object sender, RoutedEventArgs e) => ApiFields.Visibility = ApiFields.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    private void AttachDocuments_Click(object sender, RoutedEventArgs e)
    {
        if (agentBusy) return;
        var dialog = new OpenFileDialog { Filter = DocumentReader.Filter, Multiselect = true, CheckFileExists = true };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            foreach (var file in dialog.FileNames)
            {
                if (agentDocuments.Count >= 8) throw new InvalidOperationException(T("最多添加 8 份文档。"));
                agentDocuments.Add(DocumentReader.Read(file));
            }
        }
        catch (Exception ex) { ShowMessage(ex.Message); }
        RenderAttachments();
    }
    private void RenderAttachments()
    {
        AttachedDocumentsPanel.Children.Clear();
        foreach (var document in agentDocuments)
        {
            var row = new DockPanel(); var remove = new Button { Content = "×", Style = (Style)FindResource("TextButton"), Padding = new Thickness(8, 4, 8, 4) };
            remove.Click += (_, _) => { if (!agentBusy) { agentDocuments.Remove(document); RenderAttachments(); } };
            DockPanel.SetDock(remove, Dock.Right); row.Children.Add(remove);
            row.Children.Add(new TextBlock { Text = document.Name, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = (Brush)FindResource("TextSecondary") });
            AttachedDocumentsPanel.Children.Add(row);
        }
    }
    private void ChooseWorkFolder_Click(object sender, RoutedEventArgs e)
    {
        if (agentBusy) return;
        var dialog = new OpenFolderDialog { Title = T("工作目录") };
        if (dialog.ShowDialog(this) == true) { agentDirectory = dialog.FolderName; WorkFolderLabel.Text = agentDirectory; WorkFolderLabel.ToolTip = agentDirectory; }
    }
    private ProviderSettings CurrentProvider() => new()
    {
        Provider = ProviderBox.Text.Trim(), Protocol = (ProtocolBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "auto", Model = ModelBox.Text.Trim(), Endpoint = EndpointBox.Text.Trim(), ApiKey = ApiKeyBox.Password, Language = preferences.Language
    };
    private async void RunAgent_Click(object sender, RoutedEventArgs e)
    {
        if (agentBusy) return;
        if (CloudConsent.IsChecked != true) { ReviewStatus.Text = T("请先确认允许发送当前导图。"); return; }
        if (string.IsNullOrWhiteSpace(ApiKeyBox.Password)) { ApiFields.Visibility = Visibility.Visible; ReviewStatus.Text = T("请先填写 API 密钥。"); return; }
        if (string.IsNullOrWhiteSpace(AgentTaskBox.Text)) { AgentTaskBox.Focus(); return; }
        agentCancellation?.Dispose(); agentCancellation = new CancellationTokenSource();
        SavePreferences(); AgentResultPanel.Children.Clear(); SuggestionsList.Children.Clear(); currentSuggestions.Clear();
        SetAgentBusy(true);
        try
        {
            var snapshot = JsonSerializer.Deserialize<MindProject>(Serialize(current))!;
            var result = await AgentService.RunAsync(AgentTaskBox.Text, snapshot, agentDocuments.ToArray(), agentDirectory, AllowShellCheck.IsChecked == true, CurrentProvider(),
                (request, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    var dialog = new CommandApprovalWindow(this, request);
                    using var registration = token.Register(() => Dispatcher.BeginInvoke(() => { if (dialog.IsVisible) dialog.Close(); }));
                    return Task.FromResult(dialog.ShowDialog() == true);
                }, text => ReviewStatus.Text = text, agentCancellation.Token);
            ReviewStatus.Text = result.Message;
            if (result.Draft is { } draft)
            {
                var outline = new TreeView { Background = Brushes.Transparent, BorderThickness = new Thickness(0), MaxHeight = 260, Margin = new Thickness(0, 8, 0, 12) };
                var byParent = draft.Nodes.Where(n => n.ParentId is not null).GroupBy(n => n.ParentId!).ToDictionary(g => g.Key, g => g.ToList());
                TreeViewItem Branch(MindNode node)
                {
                    var item = new TreeViewItem { Header = node.Title, ToolTip = node.Body, IsExpanded = node.ParentId is null };
                    if (byParent.TryGetValue(node.Id, out var children)) foreach (var child in children) item.Items.Add(Branch(child));
                    return item;
                }
                foreach (var root in draft.Nodes.Where(n => n.ParentId is null)) outline.Items.Add(Branch(root));
                AgentResultPanel.Children.Add(outline);
                var accept = new Button { Content = T("采纳为新导图"), Style = (Style)FindResource("PrimaryButton") };
                accept.Click += (_, _) => { if (projects.Count >= 100) { ShowMessage(T("项目列表已达到 100 个上限。")); return; } AddProject(draft); accept.IsEnabled = false; };
                AgentResultPanel.Children.Add(accept);
            }
        }
        catch (OperationCanceledException) { ReviewStatus.Text = T("已取消。"); }
        catch (Exception ex) { ReviewStatus.Text = ex.Message; }
        finally { SetAgentBusy(false); }
    }
    private void SetAgentBusy(bool busy)
    {
        agentBusy = busy; RunAgentButton.IsEnabled = AnalyzeButton.IsEnabled = !busy;
        ApiFields.IsEnabled = AgentTaskBox.IsEnabled = AllowShellCheck.IsEnabled = !busy;
        CancelAnalysisButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
    }
    private void AddProject(MindProject project)
    {
        if (projects.Count >= 100) throw new InvalidOperationException(T("项目列表已达到 100 个上限。"));
        if (projects.Any(existing => existing.Id == project.Id))
        {
            var path = project.DocumentPath;
            project = JsonSerializer.Deserialize<MindProject>(Serialize(project))!;
            project.Id = Guid.NewGuid().ToString("N"); project.DocumentPath = path;
        }
        EndCanvasGesture();
        current = project; projects.Insert(0, project); selectedNode = null; selectedNodes.Clear(); undo.Clear(); redo.Clear(); pendingUndo = false; CancelLink();
        RenderProject(); FitCanvas(); SaveSoon();
    }
    private void SaveProject_Click(object sender, RoutedEventArgs e) => SaveDocument(false);
    private void SaveAs_Click(object sender, RoutedEventArgs e) => SaveDocument(true);
    private void SaveDocument(bool choosePath)
    {
        var path = choosePath ? null : current.DocumentPath;
        if (path is null)
        {
            var dialog = new SaveFileDialog { FileName = SafeFileName(current.Title), Filter = "MindWeave JSON|*.mindweave.json|FreeMind / Freeplane|*.mm", DefaultExt = ".mindweave.json" };
            if (dialog.ShowDialog(this) != true) return; path = dialog.FileName;
        }
        try { MapFiles.Save(current, path); current.DocumentPath = path; SaveNow(); CanvasStatus.Text = T("已保存"); }
        catch (Exception ex) { ShowMessage(T("无法保存：") + ex.Message); }
    }
    private static string SafeFileName(string title) => string.Concat(title.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
}

internal sealed class CommandApprovalWindow : Window
{
    public CommandApprovalWindow(Window owner, AgentToolRequest request)
    {
        Owner = owner; Title = "PowerShell"; Width = 660; Height = 470; WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; ResizeMode = ResizeMode.NoResize;
        Background = new SolidColorBrush(Color.FromRgb(35, 36, 37)); Foreground = Brushes.Gainsboro;
        var grid = new Grid { Margin = new Thickness(22) };
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); grid.RowDefinitions.Add(new RowDefinition()); grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = request.Reason, TextWrapping = TextWrapping.Wrap, MaxHeight = 70, Margin = new Thickness(0, 0, 0, 12), FontSize = 15 });
        var directory = new TextBlock { Text = request.WorkingDirectory, Foreground = Brushes.DarkGray, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 12) }; Grid.SetRow(directory, 1); grid.Children.Add(directory);
        var command = new TextBox { Text = request.Script, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(command, 2); grid.Children.Add(command);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var reject = new Button { Content = I18n.T("取消"), IsCancel = true, Margin = new Thickness(0, 0, 10, 0) }; reject.Click += (_, _) => DialogResult = false;
        var run = new Button { Content = I18n.T("运行此命令") }; run.Click += (_, _) => DialogResult = true;
        buttons.Children.Add(reject); buttons.Children.Add(run); Grid.SetRow(buttons, 3); grid.Children.Add(buttons); Content = grid;
    }
}
