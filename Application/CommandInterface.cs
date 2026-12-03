using System.IO;
using System.Text.Json;

namespace MindWeave;

public sealed class CommandRequest
{
    public string Operation { get; set; } = "";
    public string? Input { get; set; }
    public string? Output { get; set; }
    public string? Task { get; set; }
    public string? Directory { get; set; }
    public List<string> Documents { get; set; } = [];
    public string? Provider { get; set; }
    public string? Protocol { get; set; }
    public string? Endpoint { get; set; }
    public string? Model { get; set; }
}

public static class CommandInterface
{
    public static async Task<int> ExecuteAsync(string requestPath)
    {
        var resultPath = Path.GetFullPath(requestPath) + ".result.json";
        try
        {
            if (new FileInfo(requestPath).Length > 64 * 1024) throw new InvalidDataException("请求文件过大。");
            var request = JsonSerializer.Deserialize<CommandRequest>(File.ReadAllText(requestPath), new JsonSerializerOptions { PropertyNameCaseInsensitive = true }) ?? throw new InvalidDataException("请求为空。");
            object result;
            switch (request.Operation.ToLowerInvariant())
            {
                case "read": result = DocumentReader.Read(Require(request.Input, "Input")); break;
                case "convert":
                    var converted = MapFiles.Open(Require(request.Input, "Input")); MapFiles.Save(converted, Require(request.Output, "Output"));
                    result = new { path = Path.GetFullPath(request.Output!), topics = converted.Nodes.Count }; break;
                case "validate": var validated = MapFiles.Open(Require(request.Input, "Input")); result = new { valid = true, topics = validated.Nodes.Count }; break;
                case "agent":
                case "review":
                    var saved = UserSettings.Load();
                    var provider = new ProviderSettings { Provider = request.Provider ?? saved.Provider, Protocol = request.Protocol ?? saved.Protocol, Endpoint = request.Endpoint ?? saved.Endpoint, Model = request.Model ?? saved.Model, Language = saved.Language, ApiKey = Environment.GetEnvironmentVariable("MINDWEAVE_API_KEY") ?? "" };
                    var project = request.Input is null ? ProjectStore.Create("项目") : MapFiles.Open(request.Input);
                    if (request.Operation.Equals("review", StringComparison.OrdinalIgnoreCase)) result = await RelationReviewService.AnalyzeAsync(project, provider);
                    else
                    {
                        if (request.Documents.Count > 8) throw new InvalidDataException("最多 8 份文档。");
                        var answer = await AgentService.RunAsync(Require(request.Task, "Task"), project, request.Documents.Select(DocumentReader.Read).ToArray(), request.Directory, false, provider,
                            (_, _) => System.Threading.Tasks.Task.FromResult(false), _ => { }, CancellationToken.None);
                        if (answer.Draft is not null && request.Output is not null) MapFiles.Save(answer.Draft, request.Output);
                        result = answer;
                    }
                    break;
                default: throw new InvalidOperationException("Operation: read / convert / validate / review / agent");
            }
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { ok = true, result }, new JsonSerializerOptions { WriteIndented = true })); return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(resultPath, JsonSerializer.Serialize(new { ok = false, error = ex.Message })); return 1;
        }
    }
    private static string Require(string? value, string name) => string.IsNullOrWhiteSpace(value) ? throw new InvalidDataException(name + " is required.") : value;
}
