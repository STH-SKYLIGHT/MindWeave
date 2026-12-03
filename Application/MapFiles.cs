using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Xml.Linq;

namespace MindWeave;

public static class MapFiles
{
    public const string OpenFilter = "导图与文本|*.mindweave.json;*.json;*.mm;*.xmind;*.md;*.markdown;*.txt;*.doc;*.docx;*.rtf|所有文件|*.*";
    public const string ExportFilter = "FreeMind / Freeplane|*.mm|MindWeave JSON|*.mindweave.json|Markdown 大纲|*.md";
    public static MindProject Open(string path)
    {
        if (new FileInfo(path).Length > DocumentReader.MaxBytes) throw new InvalidDataException("文件超过 32 MiB。");
        var extension = Path.GetExtension(path).ToLowerInvariant();
        MindProject project;
        if (extension == ".json") project = MindMapService.ImportJson(File.ReadAllText(path));
        else if (extension == ".mm") project = ImportFreeMind(path);
        else if (extension == ".xmind") { using var stream = File.OpenRead(path); project = MindMapService.ImportXmind(stream); }
        else project = DocumentReader.ToProject(DocumentReader.Read(path));
        if (!MindMapService.IsValid(project)) throw new InvalidDataException("文档转换后的导图无效。");
        if (extension is ".json" or ".mm") project.DocumentPath = Path.GetFullPath(path);
        return project;
    }
    public static void Save(MindProject project, string path)
    {
        if (!MindMapService.IsValid(project)) throw new InvalidDataException("导图结构无效，未写入文件。");
        var content = Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mm" => ExportFreeMind(project),
            ".md" or ".markdown" => MindMapService.ExportMarkdown(project),
            _ => JsonSerializer.Serialize(new { format = "mindweave", version = 1, project }, new JsonSerializerOptions { WriteIndented = true })
        };
        var destination = Path.GetFullPath(path);
        var temp = destination + ".mindweave-writing";
        try { File.WriteAllText(temp, content); File.Move(temp, destination, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public static string ExportFreeMind(MindProject project)
    {
        var map = new XElement("map", new XAttribute("version", "1.0.1"));
        XElement Write(MindNode node)
        {
            var element = new XElement("node", new XAttribute("ID", "ID_" + node.Id), new XAttribute("TEXT", node.Title));
            element.Add(new XElement("attribute", new XAttribute("NAME", "mindweave.x"), new XAttribute("VALUE", node.X.ToString(CultureInfo.InvariantCulture))),
                new XElement("attribute", new XAttribute("NAME", "mindweave.y"), new XAttribute("VALUE", node.Y.ToString(CultureInfo.InvariantCulture))));
            if (node.Body.Length > 0) element.Add(new XElement("richcontent", new XAttribute("TYPE", "NOTE"), new XElement("html", new XElement("body", node.Body.Split('\n').Select(line => new XElement("p", line))))));
            foreach (var link in project.Relations.Where(r => r.From == node.Id)) element.Add(new XElement("arrowlink", new XAttribute("DESTINATION", "ID_" + link.To), new XAttribute("ENDARROW", "Default"), new XAttribute("MIDDLE_LABEL", link.Label)));
            foreach (var child in project.Nodes.Where(n => n.ParentId == node.Id)) element.Add(Write(child));
            return element;
        }
        if (project.Nodes.FirstOrDefault(n => n.ParentId is null) is { } root) map.Add(Write(root));
        else map.Add(new XElement("node", new XAttribute("TEXT", project.Title)));
        return new XDocument(new XDeclaration("1.0", "utf-8", null), map).ToString();
    }
    private static MindProject ImportFreeMind(string path)
    {
        using var stream = File.OpenRead(path); var xml = DocumentReader.ReadXml(stream);
        var root = xml.Root?.Element("node") ?? throw new InvalidDataException("MM 文件没有根主题。");
        var project = ProjectStore.Create((string?)root.Attribute("TEXT") ?? Path.GetFileNameWithoutExtension(path));
        var ids = new Dictionary<string, string>(StringComparer.Ordinal); var links = new List<(MindNode Node, XElement Element)>(); var positioned = true;
        void Read(XElement element, string? parent, int depth)
        {
            if (depth > 128 || project.Nodes.Count >= 1600) throw new InvalidDataException("导图层级或节点过多。");
            var node = new MindNode { ParentId = parent, Title = (string?)element.Attribute("TEXT") ?? "未命名主题" };
            var id = (string?)element.Attribute("ID"); if (id is not null) { if (!ids.TryAdd(id, node.Id)) throw new InvalidDataException("MM 包含重复主题 ID。"); }
            var note = element.Elements("richcontent").FirstOrDefault(e => (string?)e.Attribute("TYPE") == "NOTE");
            if (note is not null) node.Body = string.Join("\n", note.Descendants().Where(e => e.Name.LocalName == "p").Select(e => e.Value));
            var x = element.Elements("attribute").FirstOrDefault(e => (string?)e.Attribute("NAME") == "mindweave.x");
            var y = element.Elements("attribute").FirstOrDefault(e => (string?)e.Attribute("NAME") == "mindweave.y");
            if (double.TryParse((string?)x?.Attribute("VALUE"), CultureInfo.InvariantCulture, out var px) && double.TryParse((string?)y?.Attribute("VALUE"), CultureInfo.InvariantCulture, out var py)) { node.X = px; node.Y = py; } else positioned = false;
            project.Nodes.Add(node); links.Add((node, element));
            foreach (var child in element.Elements("node")) Read(child, node.Id, depth + 1);
        }
        Read(root, null, 0);
        foreach (var (node, element) in links)
            foreach (var link in element.Elements("arrowlink"))
                if (ids.TryGetValue((string?)link.Attribute("DESTINATION") ?? "", out var to) && to != node.Id) project.Relations.Add(new MindRelation { From = node.Id, To = to, Label = (string?)link.Attribute("MIDDLE_LABEL") ?? "" });
        if (!positioned) LayoutService.Apply(project, true); return project;
    }
}
