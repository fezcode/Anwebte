using Anwebte.Core.Storage;

namespace Anwebte.Core.Model;

public sealed class Workspace
{
    public string Root { get; set; } = "";
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<CollectionItem> Collections { get; set; } = new();
    public List<EnvironmentDef> Environments { get; set; } = new();
    public List<VariableDef> Globals { get; set; } = new();
    public List<LoadError> Errors { get; set; } = new();

    public IEnumerable<WorkspaceItem> AllItems() =>
        Collections.SelectMany(c => new WorkspaceItem[] { c }.Concat(c.Descendants()));

    public IEnumerable<RequestItem> AllRequests() => AllItems().OfType<RequestItem>();

    public WorkspaceItem? Find(string relativePath) =>
        AllItems().FirstOrDefault(i => i.RelativePath == relativePath);
}
