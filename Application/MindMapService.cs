using System.IO.Compression;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MindWeave;

public static class MindMapService
{
    public static bool IsValid(MindProject? project)
    {
        if (project is null || project.Nodes is null || project.Relations is null || string.IsNullOrWhiteSpace(project.Id) || string.IsNullOrWhiteSpace(project.Title) || project.Title.Length > 200 || project.Nodes.Count > 1600 || project.Relations.Count > 5000) return false;
        if (project.Nodes.Count == 0) return true;
        var byId = new Dictionary<string, MindNode>(StringComparer.Ordinal);
        foreach (var node in project.Nodes)
            if (node is null || string.IsNullOrWhiteSpace(node.Id) || node.Title is null || node.Body is null || !byId.TryAdd(node.Id, node)) return false;
        var roots = project.Nodes.Where(node => node.ParentId is null).ToArray();
        if (roots.Length != 1 || project.Nodes.Any(node => node.Title.Length > 500 || node.Body.Length > 4000 || !double.IsFinite(node.X) || !double.IsFinite(node.Y) || node.ParentId == node.Id || node.ParentId is not null && !byId.ContainsKey(node.ParentId))) return false;
        foreach (var node in project.Nodes)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = node;
            while (current.ParentId is not null)
            {
                if (!seen.Add(current.Id) || seen.Count > 128 || !byId.TryGetValue(current.ParentId, out var parent)) return false;
                current = parent;
            }
            if (current.Id != roots[0].Id) return false;
        }
        return project.Relations.All(relation => byId.ContainsKey(relation.From) && byId.ContainsKey(relation.To) && relation.From != relation.To);
    }

    public static List<CandidatePair> FindCandidates(MindProject project)
    {
        if (!IsValid(project)) throw new InvalidDataException("导图结构不完整或包含循环关系。");
        var byId = project.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var children = project.Nodes.Where(node => node.ParentId is not null).ToArray();
        var tokenSets = children.ToDictionary(node => node.Id, node => Terms(node.Title + " " + node.Body), StringComparer.Ordinal);
        var pairs = new List<CandidatePair>();
        for (var i = 0; i < children.Length; i++)
        for (var j = i + 1; j < children.Length; j++)
        {
            var a = children[i]; var b = children[j];
            if (Branch(a, byId) == Branch(b, byId) || IsAncestor(a.Id, b.Id, byId) || IsAncestor(b.Id, a.Id, byId)) continue;
            var left = tokenSets[a.Id]; var right = tokenSets[b.Id];
            var shared = left.Count(right.Contains);
            var union = left.Count + right.Count - shared;
            var score = union == 0 ? 0 : (double)shared / union;
            if (score < .09 && !string.Equals(a.Title.Trim(), b.Title.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            pairs.Add(new CandidatePair { Id = "p" + (pairs.Count + 1), FirstId = a.Id, SecondId = b.Id, Similarity = score });
        }
        return pairs.OrderByDescending(pair => pair.Similarity).Take(60).Select((pair, index) => { pair.Id = "p" + (index + 1); return pair; }).ToList();
    }

    public static string PathOf(MindNode node, MindProject project)
    {
        var byId = project.Nodes.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var path = new List<string>(); var seen = new HashSet<string>(StringComparer.Ordinal); var current = node;
        while (current is not null && seen.Add(current.Id))
        {
            path.Add(current.Title);
            current = current.ParentId is not null && byId.TryGetValue(current.ParentId, out var parent) ? parent : null!;
        }
        path.Reverse();
        return string.Join(" / ", path);
    }

    public static MindProject ImportJson(string text)
    {
        using var document = JsonDocument.Parse(text);
        var element = document.RootElement;
        if (element.TryGetProperty("project", out var wrapped)) element = wrapped;
        var project = element.Deserialize<MindProject>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        if (project is null || !IsValid(project)) throw new InvalidDataException("JSON 导图格式无效，或主题关系中存在循环。");
        project.Id = Guid.NewGuid().ToString("N"); project.Collapsed.Clear();
        if (project.Nodes.Count > 0 && project.Nodes.All(node => node.X == 0 && node.Y == 0)) LayoutService.Apply(project, true);
        return project;
    }

    public static MindProject ImportXmind(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry("content.json") ?? throw new InvalidDataException("当前只支持包含 content.json 的新版 XMind 文件。");
        if (entry.Length > 40 * 1024 * 1024) throw new InvalidDataException("XMind 文件内容超过 40 MiB。");
        using var input = entry.Open(); using var document = JsonDocument.Parse(input);
        var sheet = document.RootElement.ValueKind == JsonValueKind.Array ? document.RootElement.EnumerateArray().FirstOrDefault() : document.RootElement;
        if (sheet.ValueKind != JsonValueKind.Object || !sheet.TryGetProperty("rootTopic", out var root)) throw new InvalidDataException("XMind 文件中找不到主主题。");
        var project = new MindProject { Title = sheet.TryGetProperty("title", out var title) ? title.GetString() ?? "导入的 XMind" : "导入的 XMind" };
        var ids = new HashSet<string>(StringComparer.Ordinal);
        void ReadTopic(JsonElement topic, string? parentId)
        {
            if (project.Nodes.Count >= 1600) throw new InvalidDataException("XMind 主题数超过 1600 个的上限。");
            var id = topic.TryGetProperty("id", out var idElement) ? idElement.GetString() : null;
            if (string.IsNullOrWhiteSpace(id) || !ids.Add(id)) throw new InvalidDataException("XMind 文件含有无效或重复的主题 ID。");
            var node = new MindNode { Id = id, ParentId = parentId, Title = topic.TryGetProperty("title", out var topicTitle) ? (topicTitle.GetString() ?? "未命名主题")[..Math.Min(500, (topicTitle.GetString() ?? "未命名主题").Length)] : "未命名主题" };
            project.Nodes.Add(node);
            if (!topic.TryGetProperty("children", out var children)) return;
            foreach (var key in new[] { "attached", "detached" })
                if (children.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var child in list.EnumerateArray()) ReadTopic(child, node.Id);
        }
        ReadTopic(root, null);
        if (sheet.TryGetProperty("relationships", out var relations) && relations.ValueKind == JsonValueKind.Array)
            foreach (var relation in relations.EnumerateArray().Take(5000))
            {
                var from = relation.TryGetProperty("end1Id", out var first) ? first.GetString() : null;
                var to = relation.TryGetProperty("end2Id", out var second) ? second.GetString() : null;
                if (from is null || to is null || !ids.Contains(from) || !ids.Contains(to) || from == to) continue;
                project.Relations.Add(new MindRelation { From = from, To = to, Label = relation.TryGetProperty("title", out var label) ? label.GetString() ?? "" : "" });
            }
        project.Title = sheet.TryGetProperty("title", out var sheetTitle) ? sheetTitle.GetString() ?? project.Nodes[0].Title : project.Nodes[0].Title;
        project.Nodes[0].Title = string.IsNullOrWhiteSpace(project.Nodes[0].Title) ? project.Title : project.Nodes[0].Title;
        LayoutService.Apply(project, true);
        return project;
    }

    public static MindProject ImportMarkdown(string text, string fileName)
    {
        var projectTitle = Path.GetFileNameWithoutExtension(fileName);
        var meta = Regex.Match(text, "<!--\\s*mindweave-project:\\s*(.*?)\\s*-->", RegexOptions.IgnoreCase);
        var hasMeta = meta.Success;
        if (hasMeta) projectTitle = meta.Groups[1].Value.Trim();
        if (string.IsNullOrWhiteSpace(projectTitle)) projectTitle = "导入的导图";
        var project = new MindProject { Title = projectTitle };
        MindNode? root = null;
        var stack = new List<MindNode>();
        if (!hasMeta) { root = new MindNode { Title = projectTitle }; project.Nodes.Add(root); stack.Add(root); }
        foreach (var line in text.TrimStart('\uFEFF').Split('\n'))
        {
            var heading = Regex.Match(line, "^\\s*(#{1,6})\\s+(.+?)\\s*$");
            var bullet = Regex.Match(line, "^(\\s*)(?:[-*+] |\\d+[.)] )(.+)$");
            if (heading.Success)
            {
                var level = heading.Groups[1].Length;
                var node = new MindNode { Title = heading.Groups[2].Value.Trim() };
                if (hasMeta && root is null) { root = node; project.Nodes.Add(node); stack.Add(node); continue; }
                node.ParentId = hasMeta ? level == 1 ? null : stack.ElementAtOrDefault(level - 2)?.Id ?? root!.Id
                    : stack.ElementAtOrDefault(level - 1)?.Id ?? root!.Id;
                project.Nodes.Add(node);
                var depth = hasMeta ? level - 1 : level;
                while (stack.Count > depth) stack.RemoveAt(stack.Count - 1);
                while (stack.Count < depth) stack.Add(root!);
                stack.Add(node);
                continue;
            }
            if (bullet.Success)
            {
                if (hasMeta && root is null)
                {
                    root = new MindNode { Title = bullet.Groups[2].Value.Trim() }; project.Nodes.Add(root); stack.Add(root); continue;
                }
                root ??= new MindNode { Title = projectTitle };
                if (project.Nodes.Count == 0) project.Nodes.Add(root);
                var indent = bullet.Groups[1].Value.Replace("\t", "    ").Length;
                var depth = Math.Max(1, indent / 2 + (hasMeta ? 0 : 1));
                var parent = stack.ElementAtOrDefault(Math.Min(depth - 1, stack.Count - 1)) ?? root;
                var node = new MindNode { Title = bullet.Groups[2].Value.Trim(), ParentId = parent.Id };
                project.Nodes.Add(node);
                if (stack.Count > depth) stack.RemoveRange(depth, stack.Count - depth);
                stack.Add(node);
                continue;
            }
            if (root is not null && project.Nodes.Count > 0 && !line.TrimStart().StartsWith("<!--", StringComparison.Ordinal))
            {
                var current = project.Nodes[^1];
                if (!string.IsNullOrWhiteSpace(line)) current.Body = (current.Body.Length == 0 ? "" : current.Body + "\n") + (hasMeta ? Regex.Replace(line.TrimEnd('\r'), @"^\s*> ?", "") : line.TrimEnd('\r'));
            }
        }
        if (project.Nodes.Count == 0) project.Nodes.Add(new MindNode { Title = projectTitle });
        if (!IsValid(project)) throw new InvalidDataException("Markdown 大纲的标题层级无法转换为一棵思维导图。");
        LayoutService.Apply(project, true);
        return project;
    }

    public static string ExportMarkdown(MindProject project)
    {
        var builder = new StringBuilder();
        builder.Append("<!-- mindweave-project: ").Append(project.Title.Replace("--", "—", StringComparison.Ordinal)).AppendLine(" -->");
        if (project.Nodes.Count == 0) return builder.ToString();
        var children = project.Nodes.Where(node => node.ParentId is not null).GroupBy(node => node.ParentId!).ToDictionary(group => group.Key, group => group.ToList());
        void Write(MindNode node, int depth)
        {
            builder.Append(' ', depth * 2).Append("- ").AppendLine(node.Title);
            if (!string.IsNullOrWhiteSpace(node.Body)) foreach (var line in node.Body.Split('\n')) builder.Append(' ', depth * 2 + 2).Append("> ").AppendLine(line);
            if (children.TryGetValue(node.Id, out var nodes)) foreach (var child in nodes) Write(child, depth + 1);
        }
        var root = project.Nodes.FirstOrDefault(node => node.ParentId is null);
        if (root is not null) Write(root, 0);
        return builder.ToString();
    }

    private static HashSet<string> Terms(string text)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match match in Regex.Matches(text.ToLowerInvariant(), "[\\p{IsBasicLatin}\\p{N}][\\p{IsBasicLatin}\\p{N}_+.-]{1,}"))
            if (match.Value.Length > 1) terms.Add(match.Value);
        foreach (Match run in Regex.Matches(text, "[\\p{IsCJKUnifiedIdeographs}]{2,}"))
            for (var i = 0; i < run.Length - 1; i++) terms.Add(run.Value.Substring(i, 2));
        foreach (var stop in new[] { "关于", "进行", "这个", "一个", "以及", "需要", "项目", "相关", "系统", "功能", "的的" }) terms.Remove(stop);
        return terms;
    }

    private static string Branch(MindNode node, Dictionary<string, MindNode> byId)
    {
        var current = node;
        while (current.ParentId is not null && byId.TryGetValue(current.ParentId, out var parent))
        {
            if (parent.ParentId is null) return current.Id;
            current = parent;
        }
        return current.Id;
    }

    private static bool IsAncestor(string ancestor, string descendant, Dictionary<string, MindNode> byId)
    {
        var current = byId[descendant];
        while (current.ParentId is not null && byId.TryGetValue(current.ParentId, out var parent))
        {
            if (parent.Id == ancestor) return true;
            current = parent;
        }
        return false;
    }
}
