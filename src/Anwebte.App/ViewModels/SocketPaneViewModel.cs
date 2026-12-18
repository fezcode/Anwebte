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

/// <summary>An observable list that adds and removes in ranges: one change notification per batch, not per item.</summary>
public sealed class BatchCollection<T> : ObservableCollection<T>
{
    public void AddRange(IReadOnlyList<T> items)
    {
        if (items.Count == 0) return;
        var start = Count;
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
            System.Collections.Specialized.NotifyCollectionChangedAction.Add, items as System.Collections.IList ?? items.ToList(), start));
    }

    public void RemoveFirst(int n)
    {
        n = Math.Min(n, Count);
        if (n <= 0) return;
        var removed = new List<T>(n);
        for (var i = 0; i < n; i++) removed.Add(Items[i]);
        if (Items is List<T> list) list.RemoveRange(0, n); else for (var i = 0; i < n; i++) Items.RemoveAt(0);
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
            System.Collections.Specialized.NotifyCollectionChangedAction.Remove, removed, 0));
    }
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
    int _incomingCount;
    readonly ConcurrentQueue<TestRow> _testRows = new();
    int _refreshPending;
    CancellationTokenSource? _connectCts;
    bool _disposed;
    /// <summary>How long a connect may take when the request sets no timeout.</summary>
    public const int ConnectTimeoutMs = 30_000;
    System.Threading.Channels.Channel<ProtocolMessage>? _scriptQueue;

    public BatchCollection<MessageRow> Messages { get; } = new();
    public ObservableCollection<SavedMessage> SavedMessages { get; } = new();
    public BatchCollection<TestRow> Tests { get; } = new();
    /// <summary>On-message test rows kept; older ones are let go.</summary>
    public const int MaxTestRows = 1000;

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
        if (IsConnected || IsConnecting || _disposed) return;
        IsConnecting = true;
        Status = "Connecting…";
        Release(_stream);
        _stream = null;
        lock (_refreshGate) { Messages.Clear(); Tests.Clear(); }
        _incoming.Clear();
        _testRows.Clear();
        Interlocked.Exchange(ref _incomingCount, 0);
        lock (_seen) _seen.Clear();
        Dropped = 0;
        var spec = tab.ToSpec();
        var item = tab.Item;
        var scopes = session.ScopesFor(item);
        var timeout = spec.Settings.TimeoutMs is > 0 and var t ? t : ConnectTimeoutMs;
        using var cts = _connectCts = new CancellationTokenSource(timeout);
        try
        {
            var stream = await Task.Run(() => OpenAsync(spec, item, scopes, cts.Token));
            if (_disposed) { _ = stream.DisposeAsync().AsTask(); return; }
            _stream = stream;
            // Scripts first, then listen, then replay what arrived meanwhile (each message handled once).
            StartScripts(spec, item, scopes);
            stream.Log.Added += OnAdded;
            foreach (var m in stream.Log.Snapshot()) OnAdded(m);
            IsConnected = true;
            Status = "Connected";
            _ = stream.Completion.ContinueWith(_ => session.Post(() =>
            {
                // A connection that was since replaced says nothing about the current one.
                if (!ReferenceEquals(_stream, stream)) return;
                _lastEventId = _lastSse?.LastEventId ?? _lastEventId;
                IsConnected = false;
                Status = stream.Log.Snapshot().LastOrDefault(m => m.Type == "close")?.Data ?? "Closed";
                _scriptQueue?.Writer.TryComplete();
            }), TaskScheduler.Default);
        }
        catch (OperationCanceledException)
        {
            Status = cts.IsCancellationRequested && !_cancelledByUser ? $"Could not connect within {timeout} ms." : "Connect cancelled.";
            IsConnected = false;
        }
        catch (Exception e) when (e is ProtocolException or RequestPreparationException or UriFormatException or ArgumentException)
        {
            Status = e.Message;
            IsConnected = false;
        }
        finally
        {
            _connectCts = null;
            _cancelledByUser = false;
            IsConnecting = false;
        }
    }

    bool _cancelledByUser;

    /// <summary>Stops listening to a connection and lets it go (its late messages no longer reach the timeline).</summary>
    void Release(IStreamSession? stream)
    {
        if (stream is null) return;
        stream.Log.Added -= OnAdded;
        _ = stream.DisposeAsync().AsTask();
    }

    async Task<IStreamSession> OpenAsync(RequestSpec spec, RequestItem item, Core.Variables.VariableScopes scopes, CancellationToken ct)
    {
        // Prepared as an HTTP GET to the same place (variables, auth, cookies, proxy and TLS), shared with runs.
        var target = StreamTarget.Prepare(session.Engine, item, spec, scopes, session.Vault, session.Workspace.Root);
        // Reconnecting an SSE tab resumes after the last event seen.
        var stream = await target.OpenAsync(spec, spec.Kind == RequestKinds.Sse ? _lastEventId : null, ct, session.Grpc).ConfigureAwait(false);
        if (stream is SseSession sse) _lastSse = sse;
        return stream;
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
        // While the UI is behind, only the newest messages wait for it.
        if (Interlocked.Increment(ref _incomingCount) > 2 * Cap && _incoming.TryDequeue(out _)) Interlocked.Decrement(ref _incomingCount);
        if (m.Direction == "in") _scriptQueue?.Writer.TryWrite(m);
        ScheduleRefresh();
    }

    int Cap => _stream?.Log.Capacity ?? 10_000;

    /// <summary>One refresh per ~80 ms however fast messages and test results arrive.</summary>
    void ScheduleRefresh()
    {
        if (Interlocked.Exchange(ref _refreshPending, 1) == 0)
            _ = Task.Delay(80).ContinueWith(_ => session.Post(Refresh), TaskScheduler.Default);
    }

    readonly object _refreshGate = new();

    void Refresh()
    {
        // On the UI thread in the app; the lock keeps two refreshes from interleaving where posts run inline.
        lock (_refreshGate) RefreshLocked();
    }

    void RefreshLocked()
    {
        Interlocked.Exchange(ref _refreshPending, 0);
        var cap = Cap;
        // Messages replayed at connect and those arriving meanwhile can come out of order: each batch goes in by time.
        var batch = new List<ProtocolMessage>();
        while (_incoming.TryDequeue(out var m)) { Interlocked.Decrement(ref _incomingCount); batch.Add(m); }
        var rows = batch.OrderBy(x => x.At).Skip(Math.Max(0, batch.Count - cap)).Select(m => new MessageRow(m)).ToList();
        Messages.RemoveFirst(Messages.Count + rows.Count - cap);
        Messages.AddRange(rows);
        var tests = new List<TestRow>();
        while (_testRows.TryDequeue(out var r)) tests.Add(r);
        if (tests.Count > MaxTestRows) tests = tests[^MaxTestRows..];
        Tests.RemoveFirst(Tests.Count + tests.Count - MaxTestRows);
        Tests.AddRange(tests);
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
                foreach (var r in rows) _testRows.Enqueue(r);
                while (_testRows.Count > MaxTestRows && _testRows.TryDequeue(out _)) { }
                if (rows.Count > 0) ScheduleRefresh();
                if (changes.Count > 0)
                    session.Post(() =>
                    {
                        VariablePersistence.Apply(changes, session.Workspace, item, env, session.State, session.Vault);
                        session.SaveState();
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
        if (IsConnecting && _connectCts is { } connecting)
        {
            _cancelledByUser = true;
            try { connecting.Cancel(); } catch (ObjectDisposedException) { }
            return;
        }
        if (_stream is not { } s) return;
        await s.CloseAsync();
        _lastEventId = _lastSse?.LastEventId ?? _lastEventId;
        Refresh();
        IsConnected = false;
        _scriptQueue?.Writer.TryComplete();
        if (ReferenceEquals(_stream, s)) { Release(s); }
    }

    public void Dispose()
    {
        _disposed = true;
        _cancelledByUser = true;
        try { _connectCts?.Cancel(); } catch (ObjectDisposedException) { }
        _scriptQueue?.Writer.TryComplete();
        Release(_stream);
        _stream = null;
    }
}
