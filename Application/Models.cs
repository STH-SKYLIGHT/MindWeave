using System.Text.Json.Serialization;

namespace MindWeave;

public sealed class MindProject
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "新项目";
    public List<MindNode> Nodes { get; set; } = [];
    public List<MindRelation> Relations { get; set; } = [];
    public List<string> Collapsed { get; set; } = [];
    [JsonIgnore] public string? DocumentPath { get; set; }
}

public sealed class MindNode
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string? ParentId { get; set; }
    public string Title { get; set; } = "新主题";
    public string Body { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public string? Color { get; set; }
}

public sealed class MindRelation
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Label { get; set; } = "";
}

public sealed class RelationSuggestion
{
    public string CandidateId { get; set; } = "";
    public string Kind { get; set; } = "keepSeparate";
    public string? KeepNodeId { get; set; }
    public double Confidence { get; set; }
    public string Reason { get; set; } = "";
    public List<string> NodeIds { get; set; } = [];
    public List<string> Paths { get; set; } = [];
    public string Status { get; set; } = "";
}

public sealed class CandidatePair
{
    public string Id { get; set; } = "";
    public string FirstId { get; set; } = "";
    public string SecondId { get; set; } = "";
    public double Similarity { get; set; }
}

public sealed class ProjectCollection
{
    public List<MindProject> Projects { get; set; } = [];
    public Dictionary<string, string> DocumentPaths { get; set; } = [];
}
