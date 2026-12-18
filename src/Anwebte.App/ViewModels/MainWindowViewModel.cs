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
        // Scheduled runs run while this window is open; a failure shows in the status bar.
        session.Scheduler.Notice += message => ErrorText = message;
        session.Scheduler.Start();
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
        SidebarVm.OpenCookies += () =>
        {
            ActiveTab = null;
            Editor = new CookieManagerViewModel(Session);
        };
        SidebarVm.OpenCompareEnvironments += () =>
        {
            ActiveTab = null;
            Editor = new EnvironmentCompareViewModel(Session);
        };
        SidebarVm.OpenRunner += folder =>
        {
            ActiveTab = null;
            Editor = new RunnerPageViewModel(Session, folder);
        };
        SidebarVm.OpenPerformance += folder =>
        {
            ActiveTab = null;
            // One page per folder for the workspace's life: a run started there can be watched and stopped later.
            if (!Session.PerfPages.TryGetValue(folder.RelativePath, out var page))
                Session.PerfPages[folder.RelativePath] = page = new PerfPageViewModel(Session, folder);
            Editor = page;
        };
        SidebarVm.OpenFolder += folder =>
        {
            ActiveTab = null;
            Editor = new FolderEditorViewModel(Session, folder);
        };
        SidebarVm.OpenHistoryDay += day =>
        {
            ActiveTab = null;
            var page = new HistoryDayPageViewModel(Session, day, item =>
            {
                SidebarVm.Rebuild();
                return Open(item);
            });
            page.Emptied += () => { if (Editor == page) Editor = ActiveTab; };
            Editor = page;
        };
        session.Error += message => ErrorText = message;
        session.Completed += (item, outcome) => Console.Add(item.Name, outcome);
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
                // The list is rebuilt only when the environments themselves may have changed: replacing it under the
                // picker while it is choosing would undo the choice.
                if (e.PropertyName == nameof(WorkspaceSession.Workspace)) RefreshEnvironmentChoices();
                OnPropertyChanged(nameof(ActiveChoice));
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

    /// <summary>The bottom console: script output and the raw exchange of every send in this window.</summary>
    public ConsoleViewModel Console { get; } = new();

    [ObservableProperty] object? _sidebar;
    [ObservableProperty] object? _editor;

    // A page that is left lets go of what it follows (mock logs, scheduler events); perf pages live on the session.
    partial void OnEditorChanged(object? oldValue, object? newValue)
    {
        if (!ReferenceEquals(oldValue, newValue) && oldValue is not PerfPageViewModel && oldValue is IDisposable gone) gone.Dispose();
    }
    [ObservableProperty] RequestTabViewModel? _activeTab;
    /// <summary>A second request shown to the right of the active one.</summary>
    [ObservableProperty] RequestTabViewModel? _splitTab;
    [ObservableProperty] string? _errorText;
    [ObservableProperty] string? _infoText;

    public void DismissError()
    {
        ErrorText = null;
        InfoText = null;
    }

    public void ExportCollection(TreeNodeViewModel node, string path, bool includeSecrets)
    {
        if (node.Item is not CollectionItem c) return;
        if (Session.Try(() => File.WriteAllText(path, Core.Interop.PostmanExporter.ExportCollection(c, Session.Store, includeSecrets)), "Could not export"))
            InfoText = $"Exported \"{c.Name}\" as a Postman v2.1 collection{(includeSecrets ? " with its secrets" : "; secrets were left out")}.";
    }

    public void ExportEnvironment(EnvironmentDef env, string path, bool includeSecrets)
    {
        if (Session.Try(() => File.WriteAllText(path, Core.Interop.PostmanExporter.ExportEnvironment(env, Session.Store, includeSecrets)), "Could not export"))
            InfoText = $"Exported \"{env.Name}\" as a Postman environment.";
    }

    /// <summary>Imports Postman (and later other) exports into this workspace and reports what happened. File reading and writing run off the UI thread.</summary>
    public async Task ImportFilesAsync(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        // .proto files are read together (they import each other); everything else one by one.
        var protos = all.Where(p => p.EndsWith(".proto", StringComparison.OrdinalIgnoreCase)).ToList();
        var list = all.Except(protos).ToList();
        var store = Session.Store;
        var (report, errors) = await Task.Run(() =>
        {
            var report = new Core.Interop.ImportReport();
            var errors = new List<string>();
            if (protos.Count > 0)
            {
                try
                {
                    // Files the user picked here may be read later, even outside the workspace.
                    foreach (var f in protos) Session.Grpc.Allow(Path.GetDirectoryName(Path.GetFullPath(f))!);
                    var r = ImportProtos(protos, store);
                    report.Collections += r.Collections;
                    report.Requests += r.Requests;
                    report.Warnings.AddRange(r.Warnings);
                }
                catch (Exception e) when (e is Protocols.Grpc.ProtoException or IOException or UnauthorizedAccessException)
                {
                    errors.Add(e.Message);
                }
            }
            foreach (var path in list)
            {
                try
                {
                    var r = Core.Interop.Importers.ImportFile(path, store);
                    report.Collections += r.Collections;
                    report.Folders += r.Folders;
                    report.Requests += r.Requests;
                    report.Examples += r.Examples;
                    report.Environments += r.Environments;
                    report.SecretsMoved += r.SecretsMoved;
                    report.Warnings.AddRange(r.Warnings);
                }
                catch (Exception e) when (e is Core.Interop.ImportException or IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(path)}: {e.Message}");
                }
            }
            return (report, errors);
        });
        if (errors.Count > 0) ErrorText = string.Join(" ", errors);
        SidebarVm.Rebuild();
        RefreshEnvironmentChoices();
        if (report.Collections + report.Environments + report.Requests > 0 || report.Warnings.Count > 0)
            InfoText = report.Summary() + (report.Warnings.Count > 0 ? " " + string.Join(" ", report.Warnings.Distinct()) : "");
    }

    /// <summary>Imports a WSDL from a URL the user typed, following its imports on the same server (only on the user's request).</summary>
    public async Task ImportWsdlFromUrlAsync(string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var start) || start.Scheme is not ("http" or "https")) { ErrorText = "Give the WSDL's http(s) address."; return; }
        var engine = Session.Engine;
        var vault = Session.Vault;
        var root = Session.Workspace.Root;
        async Task<string> Fetch(Uri u)
        {
            var prepared = Core.Http.RequestPreparer.Prepare(new Core.Http.RequestContext(new RequestSpec { Url = u.ToString() },
                new AuthSpec { Type = "none" }, "", new Core.Variables.VariableScopes(), vault, root));
            Core.Http.ResponseResult r;
            try { r = await engine.SendAsync(prepared, new RequestSettings(), CancellationToken.None); }
            finally { prepared.Message.Dispose(); }
            using var body = r.Body;
            if (r.IsError || r.Status >= 400) throw new IOException($"{u} answered {(r.IsError ? r.ErrorMessage : $"{r.Status} {r.Reason}")}");
            return body?.ReadText() ?? "";
        }
        try
        {
            var report = await Task.Run(async () =>
            {
                var text = await Fetch(start);
                var result = Core.Soap.WsdlImporter.Read(text, location => Fetch(Core.Soap.WsdlLocations.Resolve(start, location)).GetAwaiter().GetResult());
                return Core.Soap.WsdlImporter.Import(result, Session.Store);
            });
            SidebarVm.Rebuild();
            InfoText = report.Summary() + (report.Warnings.Count > 0 ? " " + string.Join(" ", report.Warnings.Distinct()) : "");
        }
        catch (Exception e) when (e is FormatException or IOException or HttpRequestException)
        {
            ErrorText = "Could not import the WSDL: " + e.Message;
        }
    }

    /// <summary>
    /// .proto files with their import folder guessed: the files' common folder, or the nearest folder above it from
    /// which their imports resolve (a file at protos/shop/catalog.proto importing shop/shapes.proto needs protos).
    /// </summary>
    static Core.Interop.ImportReport ImportProtos(IReadOnlyList<string> files, Core.Storage.WorkspaceStore store)
    {
        var dirs = files.Select(f => Path.GetDirectoryName(Path.GetFullPath(f))!).ToList();
        var common = dirs.Aggregate((a, b) =>
        {
            while (!(b + Path.DirectorySeparatorChar).StartsWith(a + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) a = Path.GetDirectoryName(a) ?? a;
            return a;
        });
        Protocols.Grpc.ProtoException? first = null;
        for (var (dir, up) = (common, 0); dir is not null && up < 4; dir = Path.GetDirectoryName(dir), up++)
        {
            try { return Protocols.Grpc.ProtoImporter.Import(files, [dir], store); }
            catch (Protocols.Grpc.ProtoException e) { first ??= e; }
        }
        throw first!;
    }

    public void OpenCapture()
    {
        ActiveTab = null;
        Editor = new CapturePageViewModel(Session);
    }

    public void OpenSchedules()
    {
        ActiveTab = null;
        Editor = new SchedulesPageViewModel(Session);
    }

    public void OpenFlows()
    {
        ActiveTab = null;
        Editor = new FlowsPageViewModel(Session);
    }

    public void OpenMocks()
    {
        ActiveTab = null;
        Editor = new MocksPageViewModel(Session);
    }

    /// <summary>The node's collection as the store has it now (the file watcher may have reloaded the workspace since the tree was built).</summary>
    CollectionItem? Current(TreeNodeViewModel node) => node.Item is CollectionItem c
        ? Session.Store.Workspace.Collections.FirstOrDefault(x => x.Slug == c.Slug) ?? c : null;

    /// <summary>Re-reads the collection's OpenAPI file and updates its requests, keeping the user's edits.</summary>
    public async Task SyncOpenApiAsync(TreeNodeViewModel node)
    {
        if (Current(node) is not { } c || Core.Interop.OpenApi.OpenApiSync.SourcePath(Session.Store, c) is not { } path) return;
        try
        {
            var report = await Task.Run(() => Core.Interop.OpenApi.OpenApiSync.Sync(c, Session.Store, Core.Interop.OpenApi.OpenApiDocument.Load(path)));
            SidebarVm.Rebuild();
            InfoText = report.Summary();
        }
        catch (Exception e) when (e is Core.Interop.ImportException or IOException or UnauthorizedAccessException)
        {
            ErrorText = "Could not sync with OpenAPI: " + e.Message;
        }
    }

    /// <summary>Writes the collection's documentation as one HTML file (no secret values).</summary>
    public async Task GenerateDocsAsync(TreeNodeViewModel node, string path)
    {
        if (Current(node) is not { } c) return;
        try
        {
            var html = await Task.Run(() => Core.Docs.DocsGenerator.Generate(c, Session.Store));
            await File.WriteAllTextAsync(path, html);
            InfoText = $"Wrote the documentation of {c.Name}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorText = "Could not write the documentation: " + e.Message;
        }
    }

    /// <summary>Writes the collection as an OpenAPI 3.1 file (no auth values).</summary>
    public async Task ExportOpenApiAsync(TreeNodeViewModel node, string path)
    {
        if (Current(node) is not { } c) return;
        try
        {
            var text = await Task.Run(() => Core.Interop.OpenApi.OpenApiExporter.Export(c, Session.Store));
            await File.WriteAllTextAsync(path, text);
            InfoText = $"Exported {c.Name} as OpenAPI 3.1.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ErrorText = "Could not export: " + e.Message;
        }
    }

    /// <summary>Names of open tabs and the open page that have unsaved changes.</summary>
    public IReadOnlyList<string> UnsavedItems()
    {
        var items = Tabs.Where(t => t.IsDirty).Select(t => t.Title).ToList();
        switch (Editor)
        {
            case EnvironmentEditorViewModel { IsDirty: true } env: items.Add(env.Title); break;
            case FolderEditorViewModel { IsDirty: true } folder: items.Add(folder.Title); break;
            case FlowsPageViewModel { Editor: { IsDirty: true } flow }: items.Add(flow.Name); break;
        }
        return items;
    }

    /// <summary>Saves every dirty tab and the open page; true when all of them saved.</summary>
    public bool SaveAll()
    {
        var ok = true;
        foreach (var t in Tabs.Where(t => t.IsDirty).ToList()) ok &= t.Save();
        switch (Editor)
        {
            case EnvironmentEditorViewModel { IsDirty: true } env: ok &= env.Save(); break;
            case FolderEditorViewModel { IsDirty: true } folder: ok &= folder.Save(); break;
            case FlowsPageViewModel { Editor: { IsDirty: true } flow }: ok &= flow.Save(); break;
        }
        return ok;
    }

    public ObservableCollection<RequestTabViewModel> Tabs { get; } = new();

    partial void OnActiveTabChanged(RequestTabViewModel? value)
    {
        OnPropertyChanged(nameof(HasActiveTab));
        // A tab is never shown twice: picking the split tab brings it back to the main pane.
        if (value is not null && value == SplitTab) SplitTab = null;
        if (value is not null || Editor is RequestTabViewModel) Editor = value;
        if (value is not null && SidebarVm.Find(value.RelativePath) is { } node) SidebarVm.Selected = node;
        PersistTabs();
    }

    // ---- status bar ----

    public sealed record EnvironmentChoice(EnvironmentDef? Environment, string Name);

    public string ActiveEnvironmentName => Session.ActiveEnvironment?.Name ?? "No environment";
    public bool HasActiveEnvironment => Session.ActiveEnvironment is not null;
    IReadOnlyList<EnvironmentChoice>? _choices;
    public IReadOnlyList<EnvironmentChoice> EnvironmentChoices =>
        _choices ??= [new(null, "No environment"), .. Session.Workspace.Environments.Select(e => new EnvironmentChoice(e, e.Name))];

    /// <summary>Re-reads the environments (one was added, renamed, deleted or the workspace reloaded).</summary>
    public void RefreshEnvironmentChoices()
    {
        _choices = null;
        OnPropertyChanged(nameof(EnvironmentChoices));
        OnPropertyChanged(nameof(ActiveChoice));
    }
    public string SentTodayText => SidebarVm.SentToday == 1 ? "1 sent today" : $"{SidebarVm.SentToday} sent today";
    public int ProblemCount => Session.Workspace.Errors.Count;

    /// <summary>The title bar picker's choice: the active environment, or "No environment".</summary>
    public EnvironmentChoice? ActiveChoice
    {
        get => EnvironmentChoices.FirstOrDefault(c => c.Environment?.Slug == Session.ActiveEnvironment?.Slug);
        set { if (value is not null && value.Environment?.Slug != Session.ActiveEnvironment?.Slug) SelectEnvironment(value); }
    }

    public void SelectEnvironment(EnvironmentChoice choice)
    {
        Session.ActiveEnvironment = choice.Environment is null ? null : Session.Workspace.Environments.FirstOrDefault(e => e.Slug == choice.Environment.Slug);
    }

    // ---- title bar actions (WHDM's icon row) ----

    /// <summary>Opens a folder in the system file manager; tests swap it out so nothing opens on the desktop.</summary>
    public Action<string> OpenPath { get; set; } = path =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });

    public bool HasActiveTab => ActiveTab is not null;

    public async Task SendActiveAsync()
    {
        if (ActiveTab is { } tab) await tab.SendCommand.ExecuteAsync(null);
    }

    public void StopActive() => ActiveTab?.Cancel();

    /// <summary>Opens the runner on the collection of the request in front.</summary>
    public void RunActiveCollection()
    {
        if (ActiveTab is { } tab && Session.Workspace.Find(tab.RelativePath) is RequestItem { Collection: { } c }) SidebarVm.ActivateRunner(c);
    }

    public void OpenWorkspaceFolder() => OpenPath(Session.Workspace.Root);

    public void OpenDataFolder() => OpenPath(Session.Paths.Root);

    // ---- pages ----

    public EnvironmentEditorViewModel OpenEnvironment(EnvironmentDef? env)
    {
        var page = new EnvironmentEditorViewModel(Session, env);
        page.Deleted += () =>
        {
            if (Editor == page) Editor = ActiveTab;
            SidebarVm.Rebuild();
            RefreshEnvironmentChoices();
        };
        page.Saved += () =>
        {
            SidebarVm.Rebuild();
            RefreshEnvironmentChoices();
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
        RefreshEnvironmentChoices();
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
        tab.BenchmarkRequested += t =>
        {
            ActiveTab = null;
            Editor = new BenchmarkPageViewModel(Session, t.Item, t.ToSpec());
        };
        Session.Track(tab);
        Tabs.Add(tab);
        return tab;
    }

    public bool CanSplit => Tabs.Count > 1;

    /// <summary>Shows <paramref name="tab"/> beside the active request; if it was the active one, its neighbor takes the main pane.</summary>
    public void SplitRight(RequestTabViewModel tab)
    {
        if (!Tabs.Contains(tab) || Tabs.Count < 2) return;
        if (ActiveTab == tab || ActiveTab is null)
        {
            var index = Tabs.IndexOf(tab);
            ActiveTab = Tabs[index > 0 ? index - 1 : 1];
        }
        SplitTab = tab;
    }

    public void CloseSplit() => SplitTab = null;

    public void Close(RequestTabViewModel tab)
    {
        var index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (SplitTab == tab) SplitTab = null;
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
        // The open page goes first: a flow page keeps its unsaved edits as it closes.
        if (Editor is not PerfPageViewModel && Editor is IDisposable page) page.Dispose();
        Session.Dispose();
    }
}
