using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Xml;
using System.Xml.Linq;

namespace MindWeave;

public sealed record TextDocument(string Name, string Text);

public static class DocumentReader
{
    public const int MaxBytes = 32 * 1024 * 1024;
    public const int MaxCharacters = 1_000_000;
    public const string Filter = "文本与文档|*.md;*.markdown;*.txt;*.doc;*.docx;*.rtf|所有文件|*.*";
    public static TextDocument Read(string path)
    {
        var info = new FileInfo(path);
        if (info.Length > MaxBytes) throw new InvalidDataException("文档超过 32 MiB。");
        var bytes = File.ReadAllBytes(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var text = extension switch
        {
            ".docx" => ReadDocx(bytes),
            ".doc" when bytes.Length >= 8 && bytes[0] == 0xD0 && bytes[1] == 0xCF => LegacyWordReader.Read(bytes),
            ".rtf" or ".doc" when Encoding.ASCII.GetString(bytes.Take(5).ToArray()) == "{\\rtf" => ReadRtf(bytes),
            ".txt" or ".md" or ".markdown" => Decode(bytes),
            _ => throw new InvalidDataException("支持 MD、TXT、DOC（Word 97–2003）、DOCX 和 RTF 文档。")
        };
        if (text.Length > MaxCharacters) throw new InvalidDataException("文档提取后的文本过长，请分拆文档。");
        return new(Path.GetFileName(path), text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
    }

    private static string Decode(byte[] bytes)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var stream = new MemoryStream(bytes);
        try { using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 1024, true); return reader.ReadToEnd(); }
        catch (DecoderFallbackException) { return Encoding.GetEncoding(936).GetString(bytes); }
    }
    private static string ReadRtf(byte[] bytes)
    {
        var document = new FlowDocument(); var range = new TextRange(document.ContentStart, document.ContentEnd);
        using var stream = new MemoryStream(bytes); range.Load(stream, DataFormats.Rtf); return range.Text;
    }
    internal static XDocument ReadXml(Stream stream) => XDocument.Load(XmlReader.Create(stream, new XmlReaderSettings
    { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes }));

    private static string ReadDocx(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes); using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
        var entry = archive.GetEntry("word/document.xml") ?? throw new InvalidDataException("DOCX 中没有正文。");
        if (entry.Length > MaxBytes) throw new InvalidDataException("DOCX 正文过大。");
        using var xml = entry.Open(); var document = ReadXml(xml);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var styles = new Dictionary<string, int>(StringComparer.Ordinal);
        if (archive.GetEntry("word/styles.xml") is { Length: < MaxBytes } styleEntry)
        {
            using var input = styleEntry.Open(); var styleXml = ReadXml(input);
            foreach (var style in styleXml.Descendants(w + "style"))
                if ((string?)style.Attribute(w + "styleId") is { } id && int.TryParse((string?)style.Element(w + "pPr")?.Element(w + "outlineLvl")?.Attribute(w + "val"), out var level)) styles[id] = level;
        }
        var result = new StringBuilder();
        foreach (var paragraph in document.Descendants(w + "p"))
        {
            var content = new StringBuilder();
            foreach (var element in paragraph.Descendants())
            {
                if (element.Name == w + "t") content.Append(element.Value);
                else if (element.Name == w + "tab") content.Append('\t');
                else if (element.Name == w + "br") content.Append('\n');
            }
            if (content.Length == 0) continue;
            var properties = paragraph.Element(w + "pPr");
            var style = (string?)properties?.Element(w + "pStyle")?.Attribute(w + "val");
            int? heading = int.TryParse((string?)properties?.Element(w + "outlineLvl")?.Attribute(w + "val"), out var outline) ? outline : style is not null && styles.TryGetValue(style, out var inherited) ? inherited : null;
            if (heading is >= 0 and < 6) result.Append('#', heading.Value + 1).Append(' ');
            else if (properties?.Element(w + "numPr") is not null) result.Append("- ");
            result.AppendLine(content.ToString()).AppendLine();
            if (result.Length > MaxCharacters) throw new InvalidDataException("DOCX 提取后的文本过长。");
        }
        return result.ToString();
    }

    public static MindProject ToProject(TextDocument document)
    {
        if (Regex.IsMatch(document.Text, @"(?m)^\s*#{1,6}\s+|^\s*[-*+] "))
            return MindMapService.ImportMarkdown(document.Text, document.Name);
        var project = ProjectStore.Create(Path.GetFileNameWithoutExtension(document.Name));
        var root = new MindNode { Title = project.Title }; project.Nodes.Add(root);
        var paragraphs = Regex.Split(document.Text.Trim(), @"\n\s*\n");
        if (paragraphs.Length == 1) paragraphs = document.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var paragraph in paragraphs.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            for (var offset = 0; offset < paragraph.Length; offset += 3800)
            {
                var text = paragraph.Substring(offset, Math.Min(3800, paragraph.Length - offset)).Trim();
                var first = text.Split(['\n', '。', '！', '？'], 2)[0].Trim();
                project.Nodes.Add(new MindNode { ParentId = root.Id, Title = first.Length <= 90 ? first : first[..90] + "…", Body = text });
                if (project.Nodes.Count > 1600) throw new InvalidDataException("文本段落超过主题数量限制，请分拆文档。");
            }
        }
        LayoutService.Apply(project, true); return project;
    }
}
