using System.Text.Json;
using System.IO;

namespace MindWeave;

public static class ProjectStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    public static string DirectoryPath { get; } = Path.Combine(AppContext.BaseDirectory, "Data");
    public static string FilePath { get; } = Path.Combine(DirectoryPath, "projects.json");

    public static List<MindProject> Load()
    {
        try
        {
            var legacy = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MindWeave", "projects.json");
            var source = File.Exists(FilePath) ? FilePath : legacy;
            var data = JsonSerializer.Deserialize<ProjectCollection>(File.ReadAllText(source));
            if (data?.Projects is { Count: > 0 } projects)
            {
                var valid = projects.Where(MindMapService.IsValid).Take(100).ToList();
                foreach (var project in valid) project.DocumentPath = data.DocumentPaths.GetValueOrDefault(project.Id);
                if (valid.Count > 0) return valid;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { }
        return [Create("未命名项目")];
    }

    public static void Save(IEnumerable<MindProject> projects)
    {
        Directory.CreateDirectory(DirectoryPath);
        var items = projects.Take(100).ToList();
        var data = new ProjectCollection { Projects = items, DocumentPaths = items.Where(p => p.DocumentPath is not null).ToDictionary(p => p.Id, p => p.DocumentPath!) };
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(data, JsonOptions));
        File.Move(temp, FilePath, true);
    }

    public static MindProject Create(string title)
    {
        return new MindProject { Title = string.IsNullOrWhiteSpace(title) ? "新项目" : title.Trim() };
    }
}

public static class LayoutService
{
    public static void Apply(MindProject project, bool force)
    {
        var root = project.Nodes.FirstOrDefault(node => node.ParentId is null);
        if (root is null) return;
        if (!force && project.Nodes.Where(node => node.Id != root.Id).All(node => node.X == 0 && node.Y == 0)) force = true;
        if (!force) return;

        var children = project.Nodes.Where(node => node.ParentId is not null)
            .GroupBy(node => node.ParentId!)
            .ToDictionary(group => group.Key, group => group.ToList());
        var leafCount = new Dictionary<string, int>();
        int Count(string id, HashSet<string> path)
        {
            if (!path.Add(id)) return 1;
            if (!children.TryGetValue(id, out var items) || items.Count == 0) { leafCount[id] = 1; path.Remove(id); return 1; }
            var total = items.Sum(child => Count(child.Id, path));
            leafCount[id] = total;
            path.Remove(id);
            return total;
        }
        Count(root.Id, []);
        var positions = new Dictionary<string, (double X, double Y)> { [root.Id] = (0, 0) };
        void Place(MindNode parent, double start, double end, int depth)
        {
            if (!children.TryGetValue(parent.Id, out var items) || items.Count == 0) return;
            var total = items.Sum(child => leafCount.GetValueOrDefault(child.Id, 1));
            var cursor = start;
            foreach (var child in items)
            {
                var span = (end - start) * leafCount.GetValueOrDefault(child.Id, 1) / Math.Max(1, total);
                var angle = cursor + span / 2;
                positions[child.Id] = (Math.Cos(angle) * depth * 260, Math.Sin(angle) * depth * 210);
                Place(child, cursor, cursor + span, depth + 1);
                cursor += span;
            }
        }
        Place(root, -Math.PI, Math.PI, 1);
        foreach (var node in project.Nodes)
            if (positions.TryGetValue(node.Id, out var point)) { node.X = point.X; node.Y = point.Y; }
    }
}
