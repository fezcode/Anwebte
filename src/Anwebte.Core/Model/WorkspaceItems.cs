namespace Anwebte.Core.Model;

/// <summary>A node of a collection tree: a request, folder or collection.</summary>
public abstract class WorkspaceItem
{
    public string Slug { get; set; } = "";
    public abstract string Name { get; set; }
    public FolderItem? Parent { get; set; }

    /// <summary>Path from the workspace root without extension, with '/' separators, e.g. "collections/users-api/admin/delete-user".</summary>
    public virtual string RelativePath => Parent is null ? Slug : Parent.RelativePath + "/" + Slug;

    public IEnumerable<FolderItem> Ancestors()
    {
        for (var p = Parent; p is not null; p = p.Parent) yield return p;
    }

    public CollectionItem? Collection => this as CollectionItem ?? Ancestors().OfType<CollectionItem>().FirstOrDefault();
}

public sealed class RequestItem : WorkspaceItem
{
    public RequestSpec Spec { get; set; } = new();
    public override string Name { get => Spec.Name; set => Spec.Name = value; }
}

public class FolderItem : WorkspaceItem
{
    public override string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<WorkspaceItem> Children { get; set; } = new();
    public AuthSpec Auth { get; set; } = new();
    public List<VariableDef> Variables { get; set; } = new();
    public ScriptSet Scripts { get; set; } = new();

    public IEnumerable<WorkspaceItem> Descendants()
    {
        foreach (var c in Children)
        {
            yield return c;
            if (c is FolderItem f) foreach (var d in f.Descendants()) yield return d;
        }
    }
}

public sealed class CollectionItem : FolderItem
{
    public override string RelativePath => "collections/" + Slug;
    /// <summary>The OpenAPI file this collection was generated from (workspace-relative, or absolute): sync and contract checks.</summary>
    public string OpenApi { get; set; } = "";
}
