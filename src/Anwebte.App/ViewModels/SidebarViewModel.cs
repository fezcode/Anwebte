using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.Storage;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>A collection, folder or request in the sidebar tree.</summary>
public sealed partial class TreeNodeViewModel : ObservableObject
{
    public TreeNodeViewModel(WorkspaceItem item, TreeNodeViewModel? parent)
    {
        Item = item;
        Parent = parent;
        if (item is FolderItem f)
            foreach (var c in f.Children) Children.Add(new TreeNodeViewModel(c, this));
    }

    public WorkspaceItem Item { get; }
    public TreeNodeViewModel? Parent { get; }
    public ObservableCollection<TreeNodeViewModel> Children { get; } = new();
    public string Name => Item.Name;
    public string? Method => Item is RequestItem r ? RequestKinds.Tag(r.Spec.Kind, r.Spec.Method) : null;
    public bool IsRequest => Item is RequestItem;
    public bool IsFolder => Item is FolderItem;
    public bool IsCollection => Item is CollectionItem;
    /// <summary>A collection generated from an OpenAPI file: it can be synced with it.</summary>
    public bool IsOpenApiLinked => Item is CollectionItem { OpenApi.Length: > 0 };
    public int Count => Item is FolderItem f ? f.Descendants().OfType<RequestItem>().Count() : 0;
    public bool ShowCount => Item is FolderItem;
    public string RelativePath => Item.RelativePath;

    [ObservableProperty] bool _isExpanded;
    [ObservableProperty] bool _isRenaming;
    [ObservableProperty] string _editName = "";

    public IEnumerable<TreeNodeViewModel> SelfAndDescendants()
    {
        yield return this;
        foreach (var c in Children)
            foreach (var d in c.SelfAndDescendants()) yield return d;
    }
}

public sealed class EnvironmentRowViewModel(EnvironmentDef env, bool isActive)
{
    public EnvironmentDef Environment { get; } = env;
    public string Name => Environment.Name;
    public bool IsActive { get; } = isActive;
    public int Count => Environment.Variables.Count;
}

public sealed class HistoryDayViewModel(DateOnly day, string label, int count)
{
    public DateOnly Day { get; } = day;
    public string Label { get; } = label;
    public int Count { get; } = count;
}

/// <summary>The sidebar: collections tree, environments, history and load problems.</summary>
public sealed partial class SidebarViewModel : ObservableObject
{
    readonly WorkspaceSession _session;

    public SidebarViewModel(WorkspaceSession session)
    {
        _session = session;
        session.ExternalChange += _ => Rebuild();
        session.Sent += _ => RebuildHistory();
        session.HistoryChanged += RebuildHistory;
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.ActiveEnvironment)) RebuildEnvironments();
        };
        Rebuild();
    }

    /// <summary>
    /// The tree's top rows. A rebuild hands the tree a new list: clearing and refilling the one it shows left a stale
    /// row on screen after a reload (the collection appeared twice).
    /// </summary>
    public ObservableCollection<TreeNodeViewModel> Collections { get => _collections; private set => SetProperty(ref _collections, value); }
    ObservableCollection<TreeNodeViewModel> _collections = new();
    public ObservableCollection<EnvironmentRowViewModel> Environments { get; } = new();
    public ObservableCollection<HistoryDayViewModel> History { get; } = new();
    public ObservableCollection<LoadError> Problems { get; } = new();

    [ObservableProperty] TreeNodeViewModel? _selected;
    [ObservableProperty] bool _hasProblems;
    [ObservableProperty] int _sentToday;

    public event Action<RequestItem>? OpenRequest;
    public event Action<EnvironmentDef>? OpenEnvironment;
    public event Action<FolderItem>? OpenFolder;

    /// <summary>Raised to open the runner for a collection or folder.</summary>
    public event Action<FolderItem>? OpenRunner;
    public void ActivateRunner(FolderItem folder) => OpenRunner?.Invoke(folder);
    public event Action<FolderItem>? OpenPerformance;
    public void ActivatePerformance(FolderItem folder) => OpenPerformance?.Invoke(folder);
    public event Action<DateOnly>? OpenHistoryDay;
    public event Action<WorkspaceItem>? Deleted;

    WorkspaceStore Store => _session.Store;

    public void Rebuild()
    {
        var expanded = Collections.SelectMany(c => c.SelfAndDescendants()).Where(n => n.IsExpanded).Select(n => n.RelativePath).ToHashSet();
        var selected = Selected?.RelativePath;
        var rows = new ObservableCollection<TreeNodeViewModel>(_session.Workspace.Collections.Select(c => new TreeNodeViewModel(c, null)));
        foreach (var n in rows.SelectMany(c => c.SelfAndDescendants()))
            if (expanded.Contains(n.RelativePath)) n.IsExpanded = true;
        Collections = rows;
        Selected = selected is null ? null : Find(selected);
        RebuildEnvironments();
        RebuildHistory();
        Problems.Clear();
        foreach (var e in _session.Workspace.Errors) Problems.Add(e);
        HasProblems = Problems.Count > 0;
    }

    void RebuildEnvironments()
    {
        Environments.Clear();
        foreach (var e in _session.Workspace.Environments)
            Environments.Add(new EnvironmentRowViewModel(e, _session.ActiveEnvironment?.Slug == e.Slug));
    }

    void RebuildHistory()
    {
        History.Clear();
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var day in _session.History.Days().Take(30))
        {
            var label = day == today ? "Today"
                : day == today.AddDays(-1) ? "Yesterday"
                : day.ToString(day.Year == today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.CurrentCulture);
            History.Add(new HistoryDayViewModel(day, label, _session.History.CountFor(day)));
        }
        SentToday = History.FirstOrDefault(h => h.Day == today)?.Count ?? 0;
    }

    public TreeNodeViewModel? Find(string relativePath) =>
        Collections.SelectMany(c => c.SelfAndDescendants()).FirstOrDefault(n => n.RelativePath == relativePath);

    /// <summary>Opens a request, or toggles a folder.</summary>
    public void Activate(TreeNodeViewModel node)
    {
        Selected = node;
        if (node.Item is RequestItem r) OpenRequest?.Invoke(r);
        else node.IsExpanded = !node.IsExpanded;
    }

    public void ActivateEnvironment(EnvironmentRowViewModel row) => OpenEnvironment?.Invoke(row.Environment);

    public event Action? OpenGlobals;
    public event Action? NewEnvironmentRequested;

    public void ActivateGlobals() => OpenGlobals?.Invoke();

    public event Action? OpenCookies;

    public void ActivateCookies() => OpenCookies?.Invoke();

    public event Action? OpenCompareEnvironments;

    public void ActivateCompareEnvironments() => OpenCompareEnvironments?.Invoke();

    public void RequestNewEnvironment() => NewEnvironmentRequested?.Invoke();

    public void ActivateHistory(HistoryDayViewModel day) => OpenHistoryDay?.Invoke(day.Day);

    public void DeleteHistoryDay(HistoryDayViewModel day) => _session.DeleteHistoryDay(day.Day);

    public void ClearHistory() => _session.ClearHistory();

    public void UseEnvironment(EnvironmentRowViewModel row) =>
        _session.ActiveEnvironment = _session.Workspace.Environments.FirstOrDefault(e => e.Slug == row.Environment.Slug);

    public void ShowFolderSettings(TreeNodeViewModel node)
    {
        if (node.Item is FolderItem f) OpenFolder?.Invoke(f);
    }

    FolderItem TargetFolder()
    {
        var item = Selected?.Item;
        if (item is FolderItem f) return f;
        if (item?.Parent is { } p) return p;
        return _session.Workspace.Collections.FirstOrDefault() ?? Store.CreateCollection("My collection");
    }

    public RequestItem? NewRequest()
    {
        RequestItem? r = null;
        if (!_session.Try(() => r = Store.CreateRequest(TargetFolder(), "New request"), "Could not create the request") || r is null) return null;
        Rebuild();
        Reveal(r.RelativePath);
        OpenRequest?.Invoke(r);
        return r;
    }

    public FolderItem? NewFolder()
    {
        FolderItem? f = null;
        if (!_session.Try(() => f = Store.CreateFolder(TargetFolder(), "New folder"), "Could not create the folder") || f is null) return null;
        Rebuild();
        var node = Reveal(f.RelativePath);
        if (node is not null) StartRename(node);
        return f;
    }

    public CollectionItem? NewCollection()
    {
        CollectionItem? c = null;
        if (!_session.Try(() => c = Store.CreateCollection("New collection"), "Could not create the collection") || c is null) return null;
        Rebuild();
        var node = Reveal(c.RelativePath);
        if (node is not null) StartRename(node);
        return c;
    }

    TreeNodeViewModel? Reveal(string relativePath)
    {
        var node = Find(relativePath);
        for (var p = node?.Parent; p is not null; p = p.Parent) p.IsExpanded = true;
        Selected = node;
        return node;
    }

    public void StartRename(TreeNodeViewModel node)
    {
        node.EditName = node.Name;
        node.IsRenaming = true;
    }

    public void CommitRename(TreeNodeViewModel node)
    {
        if (!node.IsRenaming) return;
        node.IsRenaming = false;
        var name = node.EditName.Trim();
        if (name.Length > 0 && name != node.Name) Rename(node, name);
    }

    public void Rename(TreeNodeViewModel node, string newName)
    {
        var oldPath = node.RelativePath;
        var ok = _session.Try(() => Store.Rename(node.Item, newName), $"Could not rename \"{node.Name}\"");
        Rebuild();
        if (!ok) return;
        Renamed?.Invoke(oldPath, node.Item.RelativePath);
        Reveal(node.Item.RelativePath);
    }

    /// <summary>Raised with (old path, new path) when an item's path changed by rename or move.</summary>
    public event Action<string, string>? Renamed;

    public void Duplicate(TreeNodeViewModel node)
    {
        if (node.Item is not RequestItem r) return;
        RequestItem? copy = null;
        _session.Try(() => copy = Store.Duplicate(r), $"Could not duplicate \"{node.Name}\"");
        Rebuild();
        if (copy is not null) Reveal(copy.RelativePath);
    }

    public void Delete(TreeNodeViewModel node)
    {
        var ok = _session.Try(() => Store.Delete(node.Item), $"Could not delete \"{node.Name}\"");
        Rebuild();
        if (ok) Deleted?.Invoke(node.Item);
    }

    public void MoveNode(TreeNodeViewModel node, TreeNodeViewModel newParent, int index)
    {
        if (newParent.Item is not FolderItem folder || node.Item is CollectionItem) return;
        if (node.Item is FolderItem f && (folder == f || folder.Ancestors().Contains(f))) return;
        var oldPath = node.RelativePath;
        var ok = _session.Try(() => Store.Move(node.Item, folder, index), $"Could not move \"{node.Name}\"");
        Rebuild();
        if (!ok) return;
        Renamed?.Invoke(oldPath, node.Item.RelativePath);
        Reveal(node.Item.RelativePath);
    }

    /// <summary>Drag-and-drop: onto a folder appends to it; onto a request inserts before it in its folder.</summary>
    public void DropOn(TreeNodeViewModel target, TreeNodeViewModel dragged)
    {
        if (target == dragged) return;
        if (target.IsFolder) MoveNode(dragged, target, target.Children.Count);
        else if (target.Parent is { } parent)
        {
            var index = parent.Children.IndexOf(target);
            if (dragged.Parent == parent && parent.Children.IndexOf(dragged) < index) index--;
            MoveNode(dragged, parent, index);
        }
    }
}
