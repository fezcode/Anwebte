using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Anwebte.Core.Variables;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>Something that shows a workspace file and needs to hear when it changes on disk (an open request tab).</summary>
public interface IConflictTarget
{
    string RelativePath { get; }
    bool IsDirty { get; }
    void OnExternalChange(WorkspaceChangeKind kind);
}

/// <summary>A secret the workspace files refer to that this machine's vault lacks.</summary>
public sealed record MissingSecret(string VaultKey, string Label);

/// <summary>One open workspace: its files, local state, vault, history, cookies and engine.</summary>
public sealed partial class WorkspaceSession : ObservableObject, IDisposable
{
    readonly Action<Action> _dispatch;
    readonly List<IConflictTarget> _targets = new();
    readonly WorkspaceWatcher _watcher;
    EnvironmentDef? _activeEnvironment;

    WorkspaceSession(Workspace ws, AppPaths paths, ISecretProtector protector, Action<Action> dispatch)
    {
        _dispatch = dispatch;
        Paths = paths;
        Protector = protector;
        StateDir = paths.WorkspaceState(ws.Id);
        Vault = SecretVault.Load(Path.Combine(StateDir, "vault.bin"), protector);
        Workspace = ws;
        Store = new WorkspaceStore(ws, Vault);
        State = LocalState.Load(StateDir);
        History = new HistoryStore(Path.Combine(StateDir, "history"));
        Cookies = CookieJar.Load(CookiesFile);
        Engine = new HttpEngine(Cookies, paths.Temp);
        _activeEnvironment = ws.Environments.FirstOrDefault(e => e.Slug == State.Environment);
        _watcher = StartWatcher();
    }

    public static WorkspaceSession Open(string root, AppPaths paths, ISecretProtector protector, Action<Action>? dispatch = null) =>
        new(WorkspaceStore.Open(root), paths, protector, dispatch ?? (a => Dispatcher.UIThread.Post(a)));

    public AppPaths Paths { get; }
    public ISecretProtector Protector { get; }
    public string StateDir { get; }
    public Workspace Workspace { get; private set; }
    public WorkspaceStore Store { get; private set; }
    public SecretVault Vault { get; }
    public LocalState State { get; }
    public HistoryStore History { get; }

    /// <summary>History was deleted or cleared (not raised for each send: see <see cref="Sent"/>).</summary>
    public event Action? HistoryChanged;

    /// <summary>Where the runner keeps recent runs of this workspace.</summary>
    public string RunsDir => Path.Combine(StateDir, "runs");

    public void DeleteHistoryEntry(DateOnly day, HistoryEntry entry)
    {
        if (History.Delete(day, entry)) HistoryChanged?.Invoke();
    }

    public void DeleteHistoryDay(DateOnly day)
    {
        History.DeleteDay(day);
        HistoryChanged?.Invoke();
    }

    public void ClearHistory()
    {
        History.Clear();
        HistoryChanged?.Invoke();
    }

    /// <summary>Applies the history retention setting (0 keeps everything).</summary>
    public void PruneHistory(int keepDays)
    {
        if (History.Prune(keepDays, DateOnly.FromDateTime(DateTime.Now)) > 0) HistoryChanged?.Invoke();
    }

    public void ClearRuns() => new Core.Run.RunStore(RunsDir).Clear();

    public void ClearCookies()
    {
        Cookies.Clear();
        SaveCookies();
    }
    public CookieJar Cookies { get; }
    public HttpEngine Engine { get; }

    Protocols.Grpc.GrpcResolver? _grpc;
    /// <summary>gRPC methods by .proto files or reflection, cached for the session.</summary>
    public Protocols.Grpc.GrpcResolver Grpc => _grpc ??= new Protocols.Grpc.GrpcResolver(Workspace.Root);
    Core.Run.ContractCheck? _contracts;
    /// <summary>Contract checks for collections linked to an OpenAPI file (documents cached by file time).</summary>
    public Core.Run.ContractCheck Contracts => _contracts ??= new Core.Run.ContractCheck(Workspace.Root);
    public Core.Run.IGrpcSender GrpcSender => new Protocols.Grpc.GrpcSender(Engine, Vault, Workspace.Root, Grpc);
    string CookiesFile => Path.Combine(StateDir, "cookies.piml");

    /// <summary>Raised on the UI thread after the model has been reloaded from disk.</summary>
    public event Action<IReadOnlyList<WorkspaceChange>>? ExternalChange;

    /// <summary>Raised on the UI thread with a message the user should see (a file could not be written, ...).</summary>
    public event Action<string>? Error;

    public void ReportError(string message) => _dispatch(() => Error?.Invoke(message));

    /// <summary>Runs <paramref name="action"/> on the UI thread (directly in tests).</summary>
    public void Post(Action action) => _dispatch(action);

    /// <summary>Runs a file operation; a failure is reported instead of thrown. Returns whether it succeeded.</summary>
    public bool Try(Action action, string what)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or Piml.PimlException or ArgumentException)
        {
            ReportError($"{what}: {e.Message}");
            return false;
        }
    }

    public void SaveCookies()
    {
        try { Cookies.Save(CookiesFile); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>Raised on the UI thread after each send, for counters and the history list.</summary>
    public event Action<HistoryEntry>? Sent;

    /// <summary>Raised on the UI thread after every send (skipped ones too), with its scripts' output.</summary>
    public event Action<RequestItem, Core.Run.SendOutcome>? Completed;

    /// <summary>Names of variables marked secret in the globals, the active environment and <paramref name="item"/>'s collection and folders.</summary>
    public IReadOnlySet<string> SecretNames(WorkspaceItem item)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var v in Workspace.Globals.Where(v => v.Secret)) names.Add(v.Key);
        foreach (var v in ActiveEnvironment?.Variables.Where(v => v.Secret) ?? []) names.Add(v.Key);
        foreach (var f in item.Ancestors()) foreach (var v in f.Variables.Where(v => v.Secret)) names.Add(v.Key);
        return names;
    }

    public EnvironmentDef? ActiveEnvironment
    {
        get => _activeEnvironment;
        set
        {
            if (!SetProperty(ref _activeEnvironment, value)) return;
            State.Environment = value?.Slug;
            SaveState();
        }
    }

    public void SaveState() => State.Save(StateDir);

    public VariableScopes ScopesFor(WorkspaceItem item) => VariableScopes.Build(Workspace, item, ActiveEnvironment, State, Vault);

    /// <summary>Sends a request as built (variables, auth, network settings), without scripts, history or tests: introspection and the like.</summary>
    public Task<ResponseResult> SendRawAsync(RequestItem item, RequestSpec spec, CancellationToken ct)
    {
        var scopes = ScopesFor(item);
        return Task.Run(async () =>
        {
            var (auth, owner) = AuthResolver.Effective(item, spec.Auth);
            PreparedRequest? prepared = null;
            try
            {
                prepared = RequestPreparer.Prepare(new RequestContext(spec, auth, owner, scopes, Vault, Workspace.Root));
                return await Engine.SendAsync(prepared, spec.Settings, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                return new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message, Method = spec.Method, ResolvedUrl = spec.Url };
            }
            finally { prepared?.Message.Dispose(); }
        }, ct);
    }

    public Core.GraphQL.SchemaCache GraphQLSchemas => new(StateDir);

    /// <summary>Scripts for every send; tests may swap in a fake.</summary>
    public Core.Scripting.IScriptEngine Scripts { get; set; } = new Anwebte.Scripting.JintScriptEngine();

    /// <summary>
    /// Sends <paramref name="item"/> as edited: pre-request scripts, the request, test scripts (Postman's order). Script
    /// variable changes become current values (secrets in the vault); history records the send and its test results.
    /// </summary>
    public async Task<Core.Run.SendOutcome> SendAsync(RequestItem item, RequestSpec editing, CancellationToken ct)
    {
        var env = ActiveEnvironment;
        var pipeline = new Core.Run.SendPipeline(Scripts, Engine, Vault, Cookies, Workspace.Root, Store.LoadSnapshot, GrpcSender, Contracts);
        var scopes = ScopesFor(item);
        // Scripts are synchronous JavaScript: run the whole pipeline on the thread pool so the window never waits on them.
        var outcome = await Task.Run(() => pipeline.RunAsync(item, editing, new Core.Run.SendOptions(scopes, env), ct), ct).ConfigureAwait(false);
        var result = outcome.Response;

        if (outcome.Changes.Count > 0)
        {
            // Local state is read by the UI: change it there.
            _dispatch(() =>
            {
                try
                {
                    foreach (var warning in Core.Run.VariablePersistence.Apply(outcome.Changes, Workspace, item, env, State, Vault)) Error?.Invoke(warning);
                    Vault.Save();
                    SaveState();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Error?.Invoke($"Could not keep the variables your scripts set: {e.Message}");
                }
            });
        }

        _dispatch(() => Completed?.Invoke(item, outcome));
        if (outcome.Skipped) return outcome;
        var entry = new HistoryEntry(DateTimeOffset.Now, result.Method, result.ResolvedUrl, result.Status,
            result.Timings.Total.TotalMilliseconds, result.Body?.Length ?? 0, result.ErrorMessage, editing.Clone(),
            result.Body is { IsBinary: false } b ? b.ReadText(HistoryStore.MaxBodyHead) : null,
            outcome.Tests.Count > 0 ? outcome.Tests.Select(t => new HistoryTest(t.Name, t.Passed)).ToList() : null);
        try
        {
            History.Add(entry);
            Cookies.Save(CookiesFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            ReportError($"Could not record history: {e.Message}");
        }
        _dispatch(() => Sent?.Invoke(entry));
        return outcome;
    }

    public IReadOnlyList<MissingSecret> MissingSecrets()
    {
        var missing = new List<MissingSecret>();
        void Check(string key, string label)
        {
            if (string.IsNullOrEmpty(Vault.Get(key))) missing.Add(new MissingSecret(key, label));
        }
        foreach (var v in Workspace.Globals.Where(v => v.Secret)) Check(SecretKeys.Global(v.Key), $"Global variable {v.Key}");
        foreach (var env in Workspace.Environments)
            foreach (var v in env.Variables.Where(v => v.Secret)) Check(SecretKeys.Env(env.Slug, v.Key), $"{env.Name}: {v.Key}");
        foreach (var item in Workspace.AllItems())
        {
            var auth = item switch { RequestItem r => r.Spec.Auth, FolderItem f => f.Auth, _ => null };
            if (auth is not null)
                foreach (var field in auth.VaultFields.Where(f => !auth.Fields.ContainsKey(f)))
                    Check(SecretKeys.Auth(item.RelativePath, field), $"{item.Name}: {auth.Type} {field}");
            if (item is FolderItem folder)
                foreach (var v in folder.Variables.Where(v => v.Secret)) Check(SecretKeys.Var(folder.RelativePath, v.Key), $"{folder.Name}: {v.Key}");
        }
        return missing;
    }

    public void Track(IConflictTarget target)
    {
        lock (_targets) _targets.Add(target);
    }

    public void Untrack(IConflictTarget target)
    {
        lock (_targets) _targets.Remove(target);
    }

    /// <summary>Re-reads the whole workspace from disk, keeping the active environment by slug.</summary>
    public void Reload()
    {
        var ws = WorkspaceStore.Open(Workspace.Root);
        Workspace = ws;
        Store = new WorkspaceStore(ws, Vault, Store.OwnWrites);
        _activeEnvironment = ws.Environments.FirstOrDefault(e => e.Slug == State.Environment);
        OnPropertyChanged(nameof(Workspace));
        OnPropertyChanged(nameof(Store));
        OnPropertyChanged(nameof(ActiveEnvironment));
    }

    WorkspaceWatcher StartWatcher()
    {
        var w = new WorkspaceWatcher(Workspace.Root, () => Store);
        w.Changed += batch => _dispatch(() => OnDiskChanges(batch));
        return w;
    }

    /// <summary>Raised on the UI thread when the workspace folder or its marker file disappears.</summary>
    public event Action? WorkspaceMissing;

    public bool IsMissing { get; private set; }

    void OnDiskChanges(IReadOnlyList<WorkspaceChange> batch)
    {
        if (!WorkspaceStore.IsWorkspace(Workspace.Root))
        {
            if (!IsMissing)
            {
                IsMissing = true;
                WorkspaceMissing?.Invoke();
            }
            return;
        }
        IsMissing = false;
        try { Reload(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or Piml.PimlException)
        {
            return;
        }
        List<IConflictTarget> targets;
        lock (_targets) targets = _targets.ToList();
        var structure = batch.Any(c => c.Kind == WorkspaceChangeKind.StructureChanged);
        foreach (var t in targets)
        {
            var exists = Workspace.Find(t.RelativePath) is not null;
            // For an open item only two things matter: it still exists (reload or conflict) or it is gone (draft).
            if (structure || batch.Any(c => ItemPathOf(c.RelativePath) == t.RelativePath))
                t.OnExternalChange(exists ? WorkspaceChangeKind.Changed : WorkspaceChangeKind.Removed);
        }
        ExternalChange?.Invoke(batch);
    }

    /// <summary>Maps a changed file to the item it belongs to: "collections/c/r.req.piml" and "collections/c/r.body.json" → "collections/c/r".</summary>
    public static string ItemPathOf(string fileRelPath)
    {
        if (fileRelPath.EndsWith(RequestFileCodec.Extension, StringComparison.OrdinalIgnoreCase))
            return fileRelPath[..^RequestFileCodec.Extension.Length];
        var slash = fileRelPath.LastIndexOf('/');
        var name = fileRelPath[(slash + 1)..];
        var dir = slash >= 0 ? fileRelPath[..slash] : "";
        if (name is FolderFileCodec.CollectionFile or FolderFileCodec.FolderFile || name.StartsWith('_')) return dir;
        var dot = name.IndexOf('.');
        return dot > 0 ? (dir.Length > 0 ? dir + "/" : "") + name[..dot] : fileRelPath;
    }

    /// <summary>Running mock servers by name: they keep running while other pages are open, and stop with the workspace.</summary>
    public Dictionary<string, Anwebte.Mock.MockServer> MockServers { get; } = new(StringComparer.Ordinal);

    /// <summary>Performance pages by folder: a running load test survives leaving its page and stops with the workspace.</summary>
    public Dictionary<string, PerfPageViewModel> PerfPages { get; } = new(StringComparer.Ordinal);

    /// <summary>The capture proxy while it runs (it survives leaving its page and stops with the workspace).</summary>
    public Anwebte.Mock.Capture.CaptureProxy? Capture { get; set; }

    SchedulerService? _scheduler;
    /// <summary>Scheduled runs of this workspace (its timer starts only when the main window asks).</summary>
    public SchedulerService Scheduler => _scheduler ??= new SchedulerService(this);

    public void Dispose()
    {
        foreach (var server in MockServers.Values)
            try { server.StopAsync().GetAwaiter().GetResult(); } catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        MockServers.Clear();
        foreach (var page in PerfPages.Values) page.Stop();
        if (Capture is { } capture)
            try { capture.DisposeAsync().AsTask().GetAwaiter().GetResult(); } catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        Capture = null;
        _scheduler?.Dispose();
        _watcher.Dispose();
        Engine.Dispose();
        try
        {
            SaveState();
            Vault.Save();
            Cookies.Save(CookiesFile);
        }
        catch (IOException) { }
    }
}
