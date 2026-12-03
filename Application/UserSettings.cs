using System.IO;
using System.Text.Json;
using System.Windows;

namespace MindWeave;

public sealed class UserSettings
{
    public string Language { get; set; } = "zh-CN";
    public string WindowMode { get; set; } = "borderless";
    public bool Motion { get; set; } = true;
    public bool Sound { get; set; } = true;
    public string Provider { get; set; } = "openai";
    public string Protocol { get; set; } = "auto";
    public string Model { get; set; } = "gpt-4.1-mini";
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    private static string FilePath => Path.Combine(ProjectStore.DirectoryPath, "settings.json");
    public static UserSettings Load()
    {
        try
        {
            var text = File.ReadAllText(FilePath);
            var settings = JsonSerializer.Deserialize<UserSettings>(text) ?? new();
            using var json = JsonDocument.Parse(text);
            if (!json.RootElement.TryGetProperty(nameof(Protocol), out _) && settings.Provider.Equals("anthropic", StringComparison.OrdinalIgnoreCase)) settings.Protocol = "anthropic";
            return settings;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return new(); }
    }
    public void Save()
    {
        Directory.CreateDirectory(ProjectStore.DirectoryPath);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this));
        File.Move(FilePath + ".tmp", FilePath, true);
    }
}

public static class I18n
{
    public static string Language { get; private set; } = "zh-CN";
    private static readonly Dictionary<string, string> English = new()
    {
        ["API 协议"] = "API protocol", ["自动识别"] = "Automatic", ["还原"] = "Restore",
        ["自动缓存失败，仍要关闭？未手动保存的修改将丢失。"] = "Autosave failed. Close anyway? Changes not saved manually will be lost.",
        ["打开"] = "Open", ["保存"] = "Save", ["另存为"] = "Save as", ["已保存"] = "Saved",
        ["连接设置"] = "API connection", ["任务"] = "Task", ["添加文档"] = "Attach documents", ["工作目录"] = "Working folder", ["运行"] = "Run",
        ["等待确认命令"] = "Waiting for command approval", ["命令确认说明"] = "Review each command before running. Its output is sent to the model.",
        ["采纳为新导图"] = "Accept as new map", ["运行此命令"] = "Run this command", ["最多添加 8 份文档。"] = "Attach up to eight documents.",
        ["文件"] = "File", ["编辑"] = "Edit", ["视图"] = "View", ["智能体"] = "Agent", ["设置"] = "Settings",
        ["项目"] = "Projects", ["节点"] = "Node", ["大纲"] = "Outline", ["主题"] = "Topic", ["说明"] = "Notes",
        ["所在路径"] = "Path", ["横向关系"] = "Connections", ["选择一个主题"] = "Select a topic", ["删除主题"] = "Delete topic",
        ["服务商"] = "Provider", ["模型"] = "Model", ["API 地址"] = "API endpoint", ["API 密钥"] = "API key",
        ["仅保留在内存"] = "Kept in memory only", ["兼容接口"] = "Compatible API", ["允许发送当前导图"] = "Allow sending map, documents and tool results",
        ["审阅关系"] = "Review connections", ["取消"] = "Cancel", ["语言"] = "Language", ["显示模式"] = "Display mode",
        ["无边框"] = "Borderless", ["窗口"] = "Windowed", ["全屏"] = "Fullscreen", ["背景动态"] = "Animated background", ["交互音效"] = "Interface sounds",
        ["最小化"] = "Minimize", ["最大化"] = "Maximize", ["关闭"] = "Close", ["展开工具栏"] = "Open tools",
        ["新建项目"] = "New project", ["导入"] = "Import", ["导出"] = "Export", ["撤销"] = "Undo", ["重做"] = "Redo",
        ["新建主题"] = "New topic", ["新建子主题"] = "Add child topic", ["新建同级主题"] = "Add sibling topic", ["建立关联"] = "Connect topics",
        ["取消关联"] = "Cancel connection", ["放大"] = "Zoom in", ["缩小"] = "Zoom out", ["适配画布"] = "Fit map", ["整理布局"] = "Arrange topics",
        ["项目名称"] = "Project name", ["未命名项目"] = "Untitled project", ["新主题"] = "New topic", ["未命名主题"] = "Untitled topic",
        ["确认"] = "Confirm", ["知道了"] = "OK", ["定位"] = "Locate", ["采纳"] = "Accept", ["忽略"] = "Dismiss",
        ["保持分开"] = "Keep separate", ["合并建议"] = "Merge", ["已删除主题"] = "Deleted topic", ["已采纳"] = "Accepted", ["已忽略"] = "Dismissed",
        ["删除此主题，并将它的子主题提升到上一级？"] = "Delete this topic and move its children up one level?",
        ["当前导图为空。"] = "This map is empty.", ["这两个主题已经有关联。"] = "These topics are already connected.",
        ["选择另一个主题以建立关联 · Esc 取消"] = "Select another topic to connect · Esc to cancel",
        ["请先确认允许发送当前导图。"] = "Allow sending this map before starting.", ["请先填写 API 密钥。"] = "Enter an API key first.",
        ["至少需要两个主题才能分析。"] = "Add at least two topics to analyze.", ["正在审阅现有关系…"] = "Reviewing connections…",
        ["没有发现需要提交的建议。"] = "No suggestions to review.", ["已取消。"] = "Cancelled.",
        ["导图已变更，请重新审阅。"] = "The map has changed. Run a new review.",
        ["主题数量已达到 1600 上限。"] = "The map has reached the 1,600 topic limit.", ["项目列表已达到 100 个上限。"] = "The 100 project limit has been reached.",
        ["无法导入文件："] = "Import failed: ", ["无法导出文件："] = "Export failed: ", ["无法保存："] = "Save failed: ",
        ["保存失败。关闭前请先导出项目。"] = "Saving failed. Export your project before closing."
    };
    public static string T(string text) => Language == "en" ? English.GetValueOrDefault(text, text) : text;
    public static void Set(string language)
    {
        Language = language == "en" ? "en" : "zh-CN";
        foreach (var key in English.Keys) Application.Current.Resources[key] = key == "允许发送当前导图" && Language != "en" ? "允许发送导图、文档和工具结果" : T(key);
    }
}
