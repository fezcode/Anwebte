using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Auth;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Protocols;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record MessageRow(ProtocolMessage Message)
{
    public string Time => Message.At.LocalDateTime.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);
    public string Direction => Message.Direction;
    public string Type => Message.Type;
    public string Data => Message.Data;
    public string Arrow => Message.Direction switch { "in" => "↓", "out" => "↑", _ => "•" };
    public string BrushKey => Message.Direction switch { "in" => "StatusOk", "out" => "SignalInk", _ => Message.Type == "close" ? "StatusClientError" : "MutedInk" };
    public string Detail => (Message.Event is { } e ? e + " · " : "") + Message.Type + " · " + Size(Message.Size) + (Message.Truncated ? " · truncated" : "");
    static string Size(long b) => b < 1024 ? $"{b} B" : $"{b / 1024.0:0.#} KB";
}

/// <summary>
/// The live side of a streaming request: connect, the message timeline (refreshed in batches so a flood cannot swamp
/// the UI), a composer with saved messages, and the on-message script run for every received message.
/// </summary>
public sealed partial class SocketPaneViewModel(WorkspaceSession session, RequestTabViewModel tab) : ObservableObject, IDisposable
{
    IStreamSession? _stream;
    SseSession? _lastSse;
    string? _lastEventId;
    readonly ConcurrentQueue<ProtocolMessage> _incoming = new();
    int _refreshPending;
    System.Threading.Channels.Channel<ProtocolMessage>? _scriptQueue;

    public ObservableCollection<MessageRow> Messages { get; } = new();
    public ObservableCollection<SavedMessage> SavedMessages { get; } = new();
    public ObservableCollection<TestRow> Tests { get; } = new();

    [ObservableProperty] bool _isConnected;
    [ObservableProperty] bool _isConnecting;
    [ObservableProperty] string _status = "Not connected";
    [ObservableProperty] string _composer = "";
    [ObservableProperty] string _composerEvent = "";
    [ObservableProperty] string _filter = "";
    [ObservableProperty] long _dropped;

    public event Action? SavedMessagesChanged;

    public void Load(SocketSpec spec)
    {
        SavedMessages.Clear();
        foreach (var m in spec.Messages) SavedMessages.Add(m);
    }

    public async Task ConnectAsync()
    {
        if (IsConnected || IsConnecting) return;
        IsConnecting = true;
        Status = "Connecting…";
        Messages.Clear();
        Tests.Clear();
        lock (_seen) _seen.Clear();
        Dropped = 0;
        var spec = tab.ToSpec();
        var item = tab.Item;
        var scopes = session.ScopesFor(item);
        try
        {
            _stream = await Task.Run(() => OpenAsync(spec, item, scopes));
            // Scripts first, then listen, then replay what arrived meanwhile (each message handled once).
            StartScripts(spec, item, scopes);
            _stream.Log.Added += OnAdded;
            foreach (var m in _stream.Log.Snapshot()) OnAdded(m);
            IsConnected = true;
            Status = "Connected";
            _ = _stream.Completion.ContinueWith(_ => session.Post(() =>
            {
                _lastEventId = _lastSse?.LastEventId ?? _lastEventId;
                IsConnected = false;
                Status = _stream?.Log.Snapshot().LastOrDefault(m => m.Type == "close")?.Data ?? "Closed";
                _scriptQueue?.Writer.TryComplete();
            }), TaskScheduler.Default);
        }
        catch (Exception e) when (e is ProtocolException or RequestPreparationException or UriFormatException or ArgumentException)
        {
            Status = e.Message;
            IsConnected = false;
        }
        finally { IsConnecting = false; }
    }

    async Task<IStreamSession> OpenAsync(RequestSpec spec, RequestItem item, Core.Variables.VariableScopes scopes)
    {
        // Prepare as an HTTP GET to the same place: variables, auth headers and query auth apply as for any request.
        var http = spec.Clone();
        http.Method = "GET";
        http.Body = new RequestBody();
        var raw = Core.Variables.VariableResolver.Resolve(http.Url, scopes).Text.Trim();
        var wsScheme = raw.StartsWith("wss://", StringComparison.OrdinalIgnoreCase) ? "wss" : raw.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) ? "ws" : null;
        if (wsScheme is not null) http.Url = (wsScheme == "wss" ? "https" : "http") + raw[wsScheme.Length..];
        var (auth, owner) = AuthResolver.Effective(item, spec.Auth);
        using var prepared = RequestPreparer.Prepare(new RequestContext(http, auth, owner, scopes, session.Vault, session.Workspace.Root)).Message;
        var target = prepared.RequestUri ?? throw new UriFormatException("The URL is not valid.");
        if (spec.Kind == RequestKinds.Sse)
        {
            // A long GET through the engine's handler; reconnecting in this tab resumes after the last event seen.
            var sseHeaders = prepared.Headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
            if (spec.Settings.UseCookies && session.Engine.CookieHeaderFor(target) is { Length: > 0 } jar) sseHeaders.Add(new("Cookie", jar));
            var sse = await SseSession.ConnectAsync(new SseOptions(target, sseHeaders, session.Engine.InvokerFor(spec.Settings, target), _lastEventId), CancellationToken.None).ConfigureAwait(false);
            _lastSse = sse;
            return sse;
        }
        var wsUri = new UriBuilder(target) { Scheme = target.Scheme == "https" ? "wss" : "ws", Port = target.IsDefaultPort ? -1 : target.Port }.Uri;
        var headers = prepared.Headers.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
        var subprotocols = spec.Socket.Subprotocols.Select(p => Core.Variables.VariableResolver.Resolve(p, scopes).Text).ToList();
        var options = SocketConnect.For(session.Engine, wsUri, headers, subprotocols, spec.Settings);
        if (spec.Kind == RequestKinds.SocketIo)
            return await SocketIoSession.ConnectAsync(new SocketIoOptions(wsUri, options.Headers, options.Invoker, spec.Socket.Events), CancellationToken.None).ConfigureAwait(false);
        return await WebSocketSession.ConnectAsync(options, CancellationToken.None).ConfigureAwait(false);
    }

    readonly HashSet<ProtocolMessage> _seen = new(ReferenceEqualityComparer.Instance);

    void OnAdded(ProtocolMessage m)
    {
        lock (_seen)
        {
            if (!_seen.Add(m)) return;
            if (_seen.Count > 20_000) _seen.Clear();
        }
        _incoming.Enqueue(m);
        if (m.Direction == "in") _scriptQueue?.Writer.TryWrite(m);
        // One refresh per ~80 ms however fast messages arrive.
        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
            _ = Task.Delay(80).ContinueWith(_ => session.Post(Refresh), TaskScheduler.Default);
    }

    void Refresh()
    {
        Interlocked.Exchange(ref _refreshPending, 0);
        var cap = _stream?.Log.Capacity ?? 10_000;
        // Messages replayed at connect and those arriving meanwhile can come out of order: each batch goes in by time.
        var batch = new List<ProtocolMessage>();
        while (_incoming.TryDequeue(out var m)) batch.Add(m);
        foreach (var m in batch.OrderBy(x => x.At)) Messages.Add(new MessageRow(m));
        var extra = Messages.Count - cap;
        if (extra > 0)
        {
            var keep = Messages.Skip(extra).ToList();
            Messages.Clear();
            foreach (var k in keep) Messages.Add(k);
        }
        Dropped = _stream?.Log.Dropped ?? 0;
    }

    void StartScripts(RequestSpec spec, RequestItem item, Core.Variables.VariableScopes scopes)
    {
        if (string.IsNullOrWhiteSpace(spec.Scripts.Test)) { _scriptQueue = null; return; }
        var queue = _scriptQueue = System.Threading.Channels.Channel.CreateBounded<ProtocolMessage>(
            new System.Threading.Channels.BoundedChannelOptions(1000) { FullMode = System.Threading.Channels.BoundedChannelFullMode.DropOldest });
        var stream = _stream!;
        var env = session.ActiveEnvironment;
        _ = Task.Run(async () =>
        {
            await foreach (var m in queue.Reader.ReadAllAsync())
            {
                var ctx = new ScriptContext
                {
                    EventName = "message", RequestName = item.Name, RequestId = item.RelativePath, EnvironmentName = env?.Name,
                    Request = spec, Scopes = scopes, Cookies = session.Cookies,
                    Message = new SocketMessage(m.Data, m.Type, m.Direction, m.Event),
                    SocketSend = data => stream.SendAsync(data),
                    SocketClose = () => _ = stream.CloseAsync(),
                };
                var o = await session.Scripts.RunAsync(new ScriptRun($"{item.Name} / on message", spec.Scripts.Test), ctx, CancellationToken.None);
                var rows = ctx.Tests.Select(t => new TestRow(t.Name, t.Passed, t.Skipped, t.Error, t.Source)).ToList();
                if (!o.Ok && o.Error is not null) rows.Add(new TestRow("Script error", false, false, o.Error, "on message"));
                var changes = ctx.Changes.ToList();
                session.Post(() =>
                {
                    foreach (var r in rows) Tests.Add(r);
                    if (changes.Count > 0)
                    {
                        VariablePersistence.Apply(changes, session.Workspace, item, env, session.State, session.Vault);
                        session.SaveState();
                    }
                });
            }
        });
    }

    public async Task SendAsync()
    {
        if (_stream is not { IsOpen: true } stream || Composer.Length == 0) return;
        var text = Core.Variables.VariableResolver.Resolve(Composer, session.ScopesFor(tab.Item)).Text;
        try { await stream.SendAsync(text, ComposerEvent.Trim().Length > 0 ? ComposerEvent.Trim() : null); }
        catch (ProtocolException e) { Status = e.Message; }
    }

    public void UseSaved(SavedMessage m)
    {
        Composer = m.Data;
        ComposerEvent = m.Event ?? "";
    }

    public void SaveComposer(string name)
    {
        if (Composer.Length == 0) return;
        SavedMessages.Add(new SavedMessage(name.Trim().Length == 0 ? "Message" : name.Trim(), Composer, "text", ComposerEvent.Trim().Length > 0 ? ComposerEvent.Trim() : null));
        SavedMessagesChanged?.Invoke();
    }

    public void RemoveSaved(SavedMessage m)
    {
        if (SavedMessages.Remove(m)) SavedMessagesChanged?.Invoke();
    }

    public async Task DisconnectAsync()
    {
        if (_stream is not { } s) return;
        await s.CloseAsync();
        _lastEventId = _lastSse?.LastEventId ?? _lastEventId;
        Refresh();
        IsConnected = false;
    }

    public void Dispose()
    {
        _scriptQueue?.Writer.TryComplete();
        if (_stream is { } s) _ = s.DisposeAsync().AsTask();
        _stream = null;
    }
}
