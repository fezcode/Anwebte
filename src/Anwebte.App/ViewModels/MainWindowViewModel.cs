using System.Collections.ObjectModel;
using Anwebte.App.Theming;
using Anwebte.Core.Model;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>One window = one workspace.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public MainWindowViewModel(WorkspaceSession session, ThemeManager themes)
    {
        Session = session;
        Themes = themes;
        SidebarVm = new SidebarViewModel(session);
        Sidebar = SidebarVm;
        SidebarVm.OpenRequest += r => Open(r);
        SidebarVm.Renamed += (oldPath, newPath) =>
        {
            foreach (var t in Tabs)
            {
                if (t.RelativePath == oldPath) t.Renamed(newPath);
                else if (t.RelativePath.StartsWith(oldPath + "/", StringComparison.Ordinal)) t.Renamed(newPath + t.RelativePath[oldPath.Length..]);
            }
            PersistTabs();
        };
        SidebarVm.Deleted += item =>
        {
            foreach (var t in Tabs.Where(t => t.RelativePath == item.RelativePath || t.RelativePath.StartsWith(item.RelativePath + "/", StringComparison.Ordinal)))
                t.OnExternalChange(Core.Storage.WorkspaceChangeKind.Removed);
        };
        SidebarVm.OpenEnvironment += env => OpenEnvironment(env);
        SidebarVm.OpenGlobals += () => OpenEnvironment(null);
        SidebarVm.NewEnvironmentRequested += () => NewEnvironment();
        SidebarVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SidebarViewModel.SentToday)) OnPropertyChanged(nameof(SentTodayText));
            if (e.PropertyName == nameof(SidebarViewModel.HasProblems)) OnPropertyChanged(nameof(ProblemCount));
        };
        session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(WorkspaceSession.ActiveEnvironment) or nameof(WorkspaceSession.Workspace))
            {
                OnPropertyChanged(nameof(ActiveEnvironmentName));
                OnPropertyChanged(nameof(HasActiveEnvironment));
                OnPropertyChanged(nameof(EnvironmentChoices));
            }
        };
        foreach (var path in session.State.Tabs)
            if (session.Workspace.Find(path) is RequestItem r) AddTab(r);
        ActiveTab = Tabs.FirstOrDefault(t => t.RelativePath == session.State.ActiveTab) ?? Tabs.FirstOrDefault();
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.Workspace)) OnPropertyChanged(nameof(Title));
        };
    }

    public WorkspaceSession Session { get; }
    public SidebarViewModel SidebarVm { get; }
    public ThemeManager Themes { get; }

    public string WorkspaceName => Session.Workspace.Name;
    public string Title => $"{WorkspaceName} · ANWEBTE";
    public string WorkspacePath => Session.Workspace.Root;

    [ObservableProperty] object? _sidebar;
    [ObservableProperty] object? _editor;
    [ObservableProperty] RequestTabViewModel? _activeTab;

    public ObservableCollection<RequestTabViewModel> Tabs { get; } = new();

    partial void OnActiveTabChanged(RequestTabViewModel? value)
    {
        if (value is not null || Editor is RequestTabViewModel) Editor = value;
        if (value is not null && SidebarVm.Find(value.RelativePath) is { } node) SidebarVm.Selected = node;
        PersistTabs();
    }

    // ---- status bar ----

    public sealed record EnvironmentChoice(EnvironmentDef? Environment, string Name);

    public string ActiveEnvironmentName => Session.ActiveEnvironment?.Name ?? "No environment";
    public bool HasActiveEnvironment => Session.ActiveEnvironment is not null;
    public IReadOnlyList<EnvironmentChoice> EnvironmentChoices =>
        [new(null, "No environment"), .. Session.Workspace.Environments.Select(e => new EnvironmentChoice(e, e.Name))];
    public string SentTodayText => SidebarVm.SentToday == 1 ? "1 sent today" : $"{SidebarVm.SentToday} sent today";
    public int ProblemCount => Session.Workspace.Errors.Count;

    public void SelectEnvironment(EnvironmentChoice choice)
    {
        Session.ActiveEnvironment = choice.Environment is null ? null : Session.Workspace.Environments.FirstOrDefault(e => e.Slug == choice.Environment.Slug);
    }

    // ---- pages ----

    public EnvironmentEditorViewModel OpenEnvironment(EnvironmentDef? env)
    {
        var page = new EnvironmentEditorViewModel(Session, env);
        page.Deleted += () =>
        {
            if (Editor == page) Editor = ActiveTab;
            SidebarVm.Rebuild();
            OnPropertyChanged(nameof(EnvironmentChoices));
        };
        page.Saved += () =>
        {
            SidebarVm.Rebuild();
            OnPropertyChanged(nameof(EnvironmentChoices));
            OnPropertyChanged(nameof(ActiveEnvironmentName));
        };
        ActiveTab = null;
        Editor = page;
        return page;
    }

    public EnvironmentEditorViewModel NewEnvironment()
    {
        var env = Session.Store.CreateEnvironment("New environment");
        SidebarVm.Rebuild();
        OnPropertyChanged(nameof(EnvironmentChoices));
        return OpenEnvironment(env);
    }

    public RequestTabViewModel Open(RequestItem item)
    {
        var tab = Tabs.FirstOrDefault(t => t.RelativePath == item.RelativePath) ?? AddTab(item);
        ActiveTab = tab;
        PersistTabs();
        return tab;
    }

    RequestTabViewModel AddTab(RequestItem item)
    {
        var tab = new RequestTabViewModel(Session, item);
        Session.Track(tab);
        Tabs.Add(tab);
        return tab;
    }

    public void Close(RequestTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        Session.Untrack(tab);
        Tabs.RemoveAt(index);
        tab.Dispose();
        if (ActiveTab == tab) ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        PersistTabs();
    }

    void PersistTabs()
    {
        Session.State.Tabs = Tabs.Where(t => !t.IsDraft).Select(t => t.RelativePath).ToList();
        Session.State.ActiveTab = ActiveTab?.RelativePath;
        Session.SaveState();
    }

    public void Dispose()
    {
        foreach (var t in Tabs) t.Dispose();
        Session.Dispose();
    }
}
