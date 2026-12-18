using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Anwebte.Mock;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>One mock server definition and, while it runs, its server and calls.</summary>
public sealed partial class MockRowViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    MockServer? _attached;
    bool _starting;
    public MockDef Def { get; private set; }
    public ObservableCollection<MockCall> Calls { get; } = new();

    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _status = "Stopped";

    public MockRowViewModel(WorkspaceSession session, MockDef def)
    {
        _session = session;
        Def = def;
        if (session.MockServers.TryGetValue(def.Name, out var running) && running.IsRunning) Attach(running);
    }

    public string Name => Def.Name;
    public string Url => $"http://{(Def.Public ? "localhost" : "127.0.0.1")}:{Def.Port}";
    public string CollectionName => _session.Store.Workspace.Collections.FirstOrDefault(c => c.Slug == Def.Collection)?.Name ?? "(missing collection)";
    public string Detail => $"{CollectionName} · port {Def.Port}" + (Def.DelayMs > 0 ? $" · {Def.DelayMs} ms delay" : "") + (Def.Public ? " · reachable from other machines" : "");

    void Attach(MockServer server)
    {
        Detach();
        foreach (var c in server.Log.Snapshot()) Calls.Add(c);
        server.Log.Added += OnCall;
        _attached = server;
        IsRunning = true;
        Status = "Running on " + Url;
    }

    void OnCall(MockCall c) => _session.Post(() =>
    {
        Calls.Add(c);
        while (Calls.Count > MockLog.Capacity) Calls.RemoveAt(0);
    });

    void Detach()
    {
        if (_attached is not null) _attached.Log.Added -= OnCall;
        _attached = null;
    }

    /// <summary>The page is left: stop following the server's log (the server keeps running).</summary>
    public void Dispose() => Detach();

    public async Task StartAsync()
    {
        // One start at a time: a second click while the first is binding does nothing.
        if (IsRunning || _starting) return;
        _starting = true;
        Status = "Starting…";
        var session = _session;
        var slug = Def.Collection;
        var server = new MockServer(Def, () =>
        {
            var c = session.Store.Workspace.Collections.FirstOrDefault(x => x.Slug == slug);
            return c is null ? [] : MockCandidate.FromCollection(c, session.Store);
        }, () => SecretMask.FromVault(session.Vault));
        try
        {
            await Task.Run(server.StartAsync);
            session.MockServers[Def.Name] = server;
            Calls.Clear();
            Attach(server);
        }
        catch (MockException e)
        {
            await server.DisposeAsync();
            IsRunning = false;
            Status = e.Message;
        }
        finally { _starting = false; }
    }

    public async Task StopAsync()
    {
        Detach();
        if (_session.MockServers.Remove(Def.Name, out var server)) await server.StopAsync();
        IsRunning = false;
        Status = "Stopped";
    }
}

/// <summary>Mock servers of this workspace: define (name, collection, port, delay), start, stop, and watch their calls.</summary>
public sealed partial class MocksPageViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    public ObservableCollection<MockRowViewModel> Mocks { get; } = new();
    public IReadOnlyList<CollectionItem> Collections => _session.Store.Workspace.Collections;

    [ObservableProperty] string _newName = "";
    [ObservableProperty] CollectionItem? _newCollection;
    [ObservableProperty] string _newPort = "";
    [ObservableProperty] string _newDelay = "";
    [ObservableProperty] bool _newPublic;
    [ObservableProperty] string _message = "";
    [ObservableProperty] MockRowViewModel? _selected;

    public MocksPageViewModel(WorkspaceSession session)
    {
        _session = session;
        foreach (var d in session.State.Mocks) Mocks.Add(new MockRowViewModel(session, d));
        Selected = Mocks.FirstOrDefault();
        NewCollection = Collections.FirstOrDefault();
        NewPort = (3000 + Mocks.Count).ToString(CultureInfo.InvariantCulture);
    }

    public void Add()
    {
        var name = NewName.Trim().Length > 0 ? NewName.Trim() : NewCollection?.Name ?? "Mock";
        if (NewCollection is null) { Message = "Choose a collection whose saved examples the mock answers with."; return; }
        if (!int.TryParse(NewPort, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535) { Message = "The port is a number from 1 to 65535."; return; }
        if (_session.State.Mocks.Any(m => m.Name == name)) { Message = $"There is already a mock named {name}."; return; }
        var delay = int.TryParse(NewDelay, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? Math.Clamp(d, 0, 600_000) : 0;
        var def = new MockDef(name, NewCollection.Slug, port, delay, NewPublic);
        _session.State.Mocks.Add(def);
        _session.SaveState();
        var row = new MockRowViewModel(_session, def);
        Mocks.Add(row);
        Selected = row;
        Message = NewPublic ? "This mock will be reachable from other machines on your network." : "";
        NewName = "";
        NewPort = (port + 1).ToString(CultureInfo.InvariantCulture);
    }

    public void Dispose()
    {
        foreach (var row in Mocks) row.Dispose();
    }

    public async Task RemoveAsync(MockRowViewModel row)
    {
        await row.StopAsync();
        _session.State.Mocks.RemoveAll(m => m.Name == row.Name);
        _session.SaveState();
        Mocks.Remove(row);
        Selected = Mocks.FirstOrDefault();
    }
}
