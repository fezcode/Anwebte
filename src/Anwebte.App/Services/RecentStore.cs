using System.Globalization;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Piml;

namespace Anwebte.App.ViewModels;

public sealed record RecentWorkspace(string Path, string Name, DateTimeOffset LastOpened)
{
    public string WhenText => LastOpened.LocalDateTime.ToString("MMM d, HH:mm", CultureInfo.CurrentCulture);
}

/// <summary>Recently opened workspaces and the windows open at last exit, in recent.piml.</summary>
public sealed class RecentStore
{
    const int Max = 20;
    readonly AppPaths _paths;

    public RecentStore(AppPaths paths)
    {
        _paths = paths;
        Load();
    }

    public List<RecentWorkspace> Items { get; private set; } = new();
    public List<string> Open { get; private set; } = new();

    void Load()
    {
        if (!File.Exists(_paths.Recent)) return;
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(_paths.Recent));
            Items = PimlMap.Items(root, "recent").Select(o => new RecentWorkspace(
                PimlMap.Str(o, "path") ?? "",
                PimlMap.Str(o, "name") ?? "",
                DateTimeOffset.TryParse(PimlMap.Str(o, "opened"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : DateTimeOffset.MinValue))
                .Where(r => r.Path.Length > 0).OrderByDescending(r => r.LastOpened).Take(Max).ToList();
            Open = PimlMap.Strings(root, "open").ToList();
        }
        catch (PimlException) { }
    }

    void Save()
    {
        var recent = new PimlArray();
        foreach (var r in Items)
            recent.Add(new PimlObject
            {
                { "path", new PimlString(r.Path) }, { "name", new PimlString(r.Name) },
                { "opened", new PimlString(r.LastOpened.ToString("O", CultureInfo.InvariantCulture)) },
            });
        var open = new PimlArray();
        foreach (var p in Open) open.Add(new PimlString(p));
        var root = new PimlObject();
        if (recent.Count > 0) root.Add("recent", recent);
        if (open.Count > 0) root.Add("open", open);
        AtomicFile.WriteAllText(_paths.Recent, Piml.Piml.Write(root));
    }

    public void Touch(string path, string name, DateTimeOffset? when = null)
    {
        Items.RemoveAll(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        Items.Insert(0, new RecentWorkspace(path, name, when ?? DateTimeOffset.Now));
        Items = Items.OrderByDescending(r => r.LastOpened).Take(Max).ToList();
        Save();
    }

    public void Forget(string path)
    {
        Items.RemoveAll(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase));
        Save();
    }

    public void SetOpen(string path, bool open)
    {
        Open.RemoveAll(p => p.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (open) Open.Add(path);
        Save();
    }
}
