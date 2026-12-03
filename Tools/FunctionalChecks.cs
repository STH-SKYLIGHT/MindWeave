using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MindWeave;

internal static class FunctionalChecks
{
    public static void Run(string sampleDoc)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "Data", "Checks"); Directory.CreateDirectory(folder);
        try
        {
            var txt = Path.Combine(folder, "文档.txt"); File.WriteAllText(txt, "项目计划\n\n界面与元球背景\n\n智能体与文档转换");
            var source = MapFiles.Open(txt);
            Assert(source.Nodes.Count == 4, "TXT paragraphs become topics");
            source.Nodes[1].Body = "第一行\n第二行 & XML";
            source.Relations.Add(new MindRelation { From = source.Nodes[1].Id, To = source.Nodes[2].Id, Label = "关联" });
            var mm = Path.Combine(folder, "导图.mm"); MapFiles.Save(source, mm); var restored = MapFiles.Open(mm);
            Assert(restored.Nodes.Count == source.Nodes.Count && restored.Relations.Count == 1 && restored.Nodes[1].Body == source.Nodes[1].Body, "FreeMind preserves tree, notes and connections");
            var native = Path.Combine(folder, "导图.mindweave.json"); MapFiles.Save(source, native);
            Assert(MapFiles.Open(native).Nodes.Count == source.Nodes.Count, "Native save reopens");
            var markdown = Path.Combine(folder, "导图.md"); MapFiles.Save(source, markdown);
            Assert(MapFiles.Open(markdown).Nodes.Count == source.Nodes.Count, "Markdown round trip preserves hierarchy");
            var docx = Path.Combine(folder, "文档.docx");
            using (var archive = ZipFile.Open(docx, ZipArchiveMode.Create))
            {
                using var writer = new StreamWriter(archive.CreateEntry("word/document.xml").Open());
                writer.Write("<w:document xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"><w:body><w:p><w:pPr><w:outlineLvl w:val=\"0\"/></w:pPr><w:r><w:t>主标题</w:t></w:r></w:p><w:p><w:r><w:t>正文内容</w:t></w:r></w:p></w:body></w:document>");
            }
            Assert(DocumentReader.Read(docx).Text.Contains("# 主标题") && MapFiles.Open(docx).Nodes.Count >= 2, "DOCX headings and content import");
            if (File.Exists(sampleDoc))
            {
                var doc = DocumentReader.Read(sampleDoc);
                Assert(doc.Text.Contains("This is a simple file"), "Real Word 97 DOC extracts readable text");
                Console.WriteLine("DOC sample: " + doc.Text.Trim());
            }
            Assert(ProjectStore.DirectoryPath.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase), "Autosave stays in application Data folder");
            if (!File.Exists(ProjectStore.FilePath))
            {
                try
                {
                    source.DocumentPath = native; ProjectStore.Save([source]);
                    var recovered = ProjectStore.Load();
                    Assert(recovered.Count == 1 && recovered[0].DocumentPath == native && recovered[0].Relations.Count == 1 && recovered[0].Nodes[1].Body == source.Nodes[1].Body, "Autosave recovers content and explicit save location");
                }
                finally { if (File.Exists(ProjectStore.FilePath)) File.Delete(ProjectStore.FilePath); }
            }
            Task.Run(async () =>
            {
                var shell = await PowerShellRunner.RunAsync("Write-Output 'MindWeave-ok'", folder, CancellationToken.None);
                Assert(shell.Contains("exitCode=0") && shell.Contains("MindWeave-ok"), "PowerShell executes and captures output");
                using var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
                try { await PowerShellRunner.RunAsync("Start-Sleep -Seconds 20", folder, cancelled.Token); throw new InvalidOperationException("Cancellation was ignored"); }
                catch (OperationCanceledException) { Console.WriteLine("PASS PowerShell cancellation terminates task"); }
                await TestAgent(folder, txt);
            }).GetAwaiter().GetResult();
        }
        finally
        {
            var resolved = Path.GetFullPath(folder);
            if (!resolved.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Unexpected test directory");
            Directory.Delete(resolved, true);
        }
    }
    private static async Task TestAgent(string folder, string textFile)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        var endpoint = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1";
        var requests = new List<string>();
        var responses = new object[]
        {
            new { action = "read_attachment", index = 0 },
            new { action = "powershell", script = "throw 'MUST_NOT_RUN'", reason = "Approval test" },
            new { action = "finish", message = "完成", project = new MindProject { Title = "结果", Nodes = [new MindNode { Id = "root", Title = "结果" }, new MindNode { ParentId = "root", Title = "文档分支" }] } }
        };
        var server = Task.Run(async () =>
        {
            foreach (var response in responses)
            {
                using var client = await listener.AcceptTcpClientAsync(); using var stream = client.GetStream();
                var header = new List<byte>();
                while (header.Count < 16384)
                {
                    var b = stream.ReadByte(); if (b < 0) throw new IOException("HTTP ended early"); header.Add((byte)b);
                    if (header.Count >= 4 && header.TakeLast(4).SequenceEqual(new byte[] { 13, 10, 13, 10 })) break;
                }
                var lines = Encoding.ASCII.GetString(header.ToArray()).Split("\r\n");
                var length = int.Parse(lines.First(l => l.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase)).Split(':')[1]);
                var body = new byte[length]; await stream.ReadExactlyAsync(body); requests.Add(Encoding.UTF8.GetString(body));
                var payload = JsonSerializer.SerializeToUtf8Bytes(new { choices = new[] { new { message = new { content = JsonSerializer.Serialize(response) } } } });
                var responseHeader = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(responseHeader); await stream.WriteAsync(payload);
            }
        });
        var approvals = 0;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var result = await AgentService.RunAsync("根据文档生成导图", ProjectStore.Create("空白"), [DocumentReader.Read(textFile)], folder, true,
            new ProviderSettings { ApiKey = "local-test-key", Model = "test", Endpoint = endpoint, Provider = "compatible" },
            (_, _) => { approvals++; return Task.FromResult(false); }, _ => { }, timeout.Token);
        await server;
        Assert(approvals == 1 && result.Draft?.Nodes.Count == 2 && requests.Count == 3, "Agent reads attachment, requests command approval and returns a valid draft");
        Assert(result.Draft is not null && MindMapService.IsValid(result.Draft), "Agent draft is validated before adoption");
    }
    private static void Assert(bool value, string label) { if (!value) throw new InvalidOperationException(label); Console.WriteLine("PASS " + label); }
}
