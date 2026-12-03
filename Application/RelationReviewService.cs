using System.IO;
using System.Text.Json;

namespace MindWeave;

public sealed class ProviderSettings
{
    public string Provider { get; set; } = "openai";
    public string Protocol { get; set; } = "auto";
    public string Model { get; set; } = "gpt-4.1-mini";
    public string Endpoint { get; set; } = "https://api.openai.com/v1";
    public string ApiKey { get; set; } = "";
    public string Language { get; set; } = "zh-CN";
}

public static class RelationReviewService
{
    public static async Task<List<RelationSuggestion>> AnalyzeAsync(MindProject project, ProviderSettings settings, CancellationToken cancellationToken = default)
    {
        if (!MindMapService.IsValid(project) || project.Nodes.Count < 2) throw new InvalidDataException("至少需要两个有效主题才能分析。");
        if (settings.ApiKey.Length < 8) throw new InvalidOperationException("请填写有效的 API 密钥。");
        if (string.IsNullOrWhiteSpace(settings.Model)) throw new InvalidOperationException("请填写模型名称。");
        var byId = project.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var candidates = MindMapService.FindCandidates(project);
        if (candidates.Count == 0) return [];
        var input = new
        {
            project = project.Title,
            nodes = project.Nodes.Select(node => new { id = node.Id, path = MindMapService.PathOf(node, project), title = node.Title, body = node.Body.Length > 500 ? node.Body[..500] : node.Body }),
            candidatePairs = candidates.Select(pair => new { id = pair.Id, nodes = new[] { pair.FirstId, pair.SecondId }, lexicalSimilarity = pair.Similarity })
        };
        var prompt = JsonSerializer.Serialize(input);
        var system = "你是项目结构关系审阅器，不是聊天机器人。只判断给定 candidatePairs，禁止提出其他节点或新配对，最多返回18条高价值建议。kind 只能是 merge（重复，可合并，必须指定 keepNodeId 且属于配对）、connect（有依据的跨分支横向联系）、keepSeparate（相似但职责不同，应保持分开）。证据不足可略过。每条都要写具体理由、confidence 0到1、evidenceNodeIds 恰好包含配对中的两个节点ID。不得臆造路径或内容。仅返回 JSON：{\"suggestions\":[{\"candidateId\":\"p1\",\"kind\":\"merge|connect|keepSeparate\",\"keepNodeId\":\"node-id\",\"confidence\":0.8,\"reason\":\"...\",\"evidenceNodeIds\":[\"id1\",\"id2\"]}]}\n导图：" + prompt;

        var raw = await CloudApi.CompleteAsync(settings, system, new { instruction = "请审阅给定的导图关系，并严格返回 JSON。" }, cancellationToken);
        return ValidateResponse(raw, candidates, byId).Take(18).ToList();
    }

    private static List<RelationSuggestion> ValidateResponse(string raw, List<CandidatePair> candidates, Dictionary<string, MindNode> byId)
    {
        var start = raw.IndexOf('{'); var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start) throw new InvalidDataException("模型没有返回约定的 JSON 建议。");
        using var document = JsonDocument.Parse(raw[start..(end + 1)]);
        if (!document.RootElement.TryGetProperty("suggestions", out var suggestions) || suggestions.ValueKind != JsonValueKind.Array) throw new InvalidDataException("模型结果中没有建议列表。");
        var pairById = candidates.ToDictionary(pair => pair.Id, StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal); var result = new List<RelationSuggestion>();
        foreach (var item in suggestions.EnumerateArray().Take(40))
        {
            if (!item.TryGetProperty("candidateId", out var candidateValue) || !pairById.TryGetValue(candidateValue.GetString() ?? "", out var pair)) continue;
            if (!used.Add(pair.Id)) continue;
            var kind = item.TryGetProperty("kind", out var kindValue) ? kindValue.GetString() : null;
            if (kind is not ("merge" or "connect" or "keepSeparate")) continue;
            var reason = item.TryGetProperty("reason", out var reasonValue) ? reasonValue.GetString() ?? "" : "";
            if (reason.Trim().Length < 12) continue;
            var ids = new[] { pair.FirstId, pair.SecondId };
            if (!item.TryGetProperty("evidenceNodeIds", out var evidence) || evidence.ValueKind != JsonValueKind.Array || ids.Any(id => !evidence.EnumerateArray().Any(value => value.GetString() == id))) continue;
            var keep = item.TryGetProperty("keepNodeId", out var keepValue) ? keepValue.GetString() : null;
            if (kind == "merge" && !ids.Contains(keep, StringComparer.Ordinal)) continue;
            if (kind == "connect" && byId[ids[0]].ParentId == byId[ids[1]].ParentId) continue;
            var confidence = item.TryGetProperty("confidence", out var confidenceValue) && confidenceValue.TryGetDouble(out var number) ? Math.Clamp(number, 0, 1) : 0;
            result.Add(new RelationSuggestion
            {
                CandidateId = pair.Id, Kind = kind!, KeepNodeId = kind == "merge" ? keep : null,
                Confidence = confidence, Reason = reason.Trim()[..Math.Min(reason.Trim().Length, 1400)],
                NodeIds = ids.ToList(), Paths = ids.Select(id => MindMapService.PathOf(byId[id], new MindProject { Nodes = byId.Values.ToList() })).ToList()
            });
        }
        return result;
    }
}
