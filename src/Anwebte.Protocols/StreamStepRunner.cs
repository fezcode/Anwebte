using System.Threading.Channels;
using Anwebte.Core.Http;
using Anwebte.Core.Model;
using Anwebte.Core.Run;
using Anwebte.Core.Scripting;
using Anwebte.Core.State;
using Anwebte.Core.Variables;

namespace Anwebte.Protocols;

/// <summary>
/// A streaming request as a run step: connect, send its saved messages in order, run the on-message script for every
/// message received, and stop at the step's rule: a message count, its timeout (10 s by default), the server closing,
/// or a script calling pm.socket.close().
/// </summary>
public sealed class StreamStepRunner(HttpEngine engine, IScriptEngine scripts, SecretVault vault, CookieJar cookies, string workspaceRoot,
    Grpc.GrpcResolver? grpc = null) : IStreamStepRunner
{
    public const int DefaultTimeoutMs = 10_000;
    /// <summary>Messages logged one per console line; past this only a count is kept.</summary>
    public const int MaxLoggedMessages = 200;

    /// <summary>Streaming kinds, and gRPC requests whose method streams (found within the step's timeout; if not found, the pipeline reports why).</summary>
    public async Task<bool> TakesAsync(RequestItem item, RequestSpec spec, SendOptions options, CancellationToken ct)
    {
        if (RequestKinds.IsStreaming(spec.Kind)) return true;
        if (spec.Kind != RequestKinds.Grpc || grpc is null) return false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(spec.Socket.TimeoutMs > 0 ? spec.Socket.TimeoutMs : DefaultTimeoutMs);
        try
        {
            var target = StreamTarget.Prepare(engine, item, spec, options.Scopes, vault, workspaceRoot);
            var method = await grpc.MethodAsync(spec, target.Grpc, deadline.Token).ConfigureAwait(false);
            return method.ClientStreaming || method.ServerStreaming;
        }
        catch (Exception e) when (e is Grpc.ProtoException or ProtocolException or RequestPreparationException or UriFormatException or ArgumentException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return false;
        }
    }

    public async Task<SendOutcome> RunAsync(RequestItem item, RequestSpec spec, SendOptions options, CancellationToken ct)
    {
        var scopes = options.Scopes;
        var console = new List<ConsoleEntry>();
        var tests = new List<TestResult>();
        var changes = new List<VariableChange>();
        var tag = RequestKinds.Tag(spec.Kind, spec.Method);
        var started = DateTimeOffset.Now;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        void Log(string level, string text) => console.Add(new ConsoleEntry(DateTimeOffset.Now, level, text, item.Name));
        SendOutcome Outcome(ResponseResult r) => new(r, spec, tests, console, changes, [], false, null, false, scopes);

        // The step's timeout covers everything: connecting, sending, and waiting for messages.
        var timeout = spec.Socket.TimeoutMs > 0 ? spec.Socket.TimeoutMs : DefaultTimeoutMs;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(timeout);

        StreamTarget target;
        IStreamSession stream;
        try
        {
            target = StreamTarget.Prepare(engine, item, spec, scopes, vault, workspaceRoot);
            // gRPC: saved messages are the requests, sent as the call starts; a client-side stream then ends so the server can answer.
            var requests = spec.Kind == RequestKinds.Grpc ? spec.Socket.Messages.Select(m => VariableResolver.Resolve(m.Data, scopes).Text).ToList() : null;
            stream = await target.OpenAsync(spec, null, deadline.Token, grpc, requests).ConfigureAwait(false);
            if (stream is Grpc.GrpcStreamSession call) await call.CompleteRequestsAsync().WaitAsync(deadline.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ProtocolException or Grpc.ProtoException or RequestPreparationException or UriFormatException or ArgumentException
            || (e is OperationCanceledException && !ct.IsCancellationRequested))
        {
            var message = e is OperationCanceledException ? $"Could not connect within {timeout} ms." : e.Message;
            return Outcome(new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = message, Method = tag, ResolvedUrl = spec.Url });
        }

        var received = 0L;
        var stoppedByRule = false;
        var timedOut = false;
        (int? Code, string Name, string Detail) status = (null, "", "");
        var skipped = 0L;
        var closeRequested = false;
        await using (stream)
        {
            // Bounded: when scripts fall behind a flood, the oldest waiting messages are skipped (and counted).
            var queue = Channel.CreateBounded<ProtocolMessage>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest },
                _ => Interlocked.Increment(ref skipped));
            // A message can be in the log's snapshot and also raised as added while subscribing: show it once.
            // Both sets stay small: messages raised before the snapshot, and the snapshot itself.
            var gate = new object();
            HashSet<ProtocolMessage>? early = new(ReferenceEqualityComparer.Instance);
            HashSet<ProtocolMessage>? fromSnapshot = null;
            void OnAdded(ProtocolMessage m)
            {
                lock (gate)
                {
                    if (fromSnapshot?.Contains(m) == true) return;
                    early?.Add(m);
                    queue.Writer.TryWrite(m);
                }
            }
            stream.Log.Added += OnAdded;
            lock (gate)
            {
                var snap = stream.Log.Snapshot();
                foreach (var m in snap) if (!early!.Contains(m)) queue.Writer.TryWrite(m);
                fromSnapshot = new HashSet<ProtocolMessage>(snap, ReferenceEqualityComparer.Instance);
                early = null;
            }
            _ = stream.Completion.ContinueWith(_ => queue.Writer.TryComplete(), TaskScheduler.Default);

            try
            {
                foreach (var saved in spec.Kind == RequestKinds.Grpc ? [] : spec.Socket.Messages)
                {
                    deadline.Token.ThrowIfCancellationRequested();
                    var data = VariableResolver.Resolve(saved.Data, scopes).Text;
                    try { await stream.SendAsync(data, saved.Event).WaitAsync(deadline.Token).ConfigureAwait(false); }
                    catch (ProtocolException e) { Log("error", $"Could not send \"{saved.Name}\": {e.Message}"); break; }
                }

                while (!closeRequested && (spec.Socket.StopAfterMessages <= 0 || received < spec.Socket.StopAfterMessages))
                {
                    if (!await queue.Reader.WaitToReadAsync(deadline.Token).ConfigureAwait(false)) break;
                    if (!queue.Reader.TryRead(out var m)) continue;
                    if (m.Type == "close") { Log("info", m.Data); continue; }
                    if (m.Direction != "in") continue;
                    received++;
                    if (received <= MaxLoggedMessages)
                        Log("log", "↓ " + (m.Event is { } ev ? ev + " " : "") + (m.Data.Length > 500 ? m.Data[..500] + "…" : m.Data));
                    if (string.IsNullOrWhiteSpace(spec.Scripts.Test)) continue;
                    var ctx = new ScriptContext
                    {
                        EventName = "message", RequestName = item.Name, RequestId = item.RelativePath, EnvironmentName = options.Environment?.Name,
                        Iteration = options.Iteration, IterationCount = options.IterationCount, IterationData = options.IterationData ?? new Dictionary<string, string>(),
                        Request = spec, Scopes = scopes, Cookies = cookies, PackagesDir = Path.Combine(workspaceRoot, "packages"),
                        Message = new SocketMessage(m.Data, m.Type, m.Direction, m.Event),
                        SocketSend = d => stream.SendAsync(d),
                        SocketClose = () => closeRequested = true,
                    };
                    var o = await scripts.RunAsync(new ScriptRun($"{item.Name} / on message", spec.Scripts.Test), ctx, deadline.Token).ConfigureAwait(false);
                    tests.AddRange(ctx.Tests);
                    changes.AddRange(ctx.Changes);
                    if (console.Count < MaxLoggedMessages * 4) console.AddRange(o.Console);
                    if (!o.Ok && o.Error is not null) tests.Add(new TestResult("Script error: on message", false, o.Error, item.Name));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log("info", $"Stopped after {timeout} ms.");
                timedOut = true;
            }
            stoppedByRule = timedOut || closeRequested || (spec.Socket.StopAfterMessages > 0 && received >= spec.Socket.StopAfterMessages);
            stream.Log.Added -= OnAdded;
            if (stream.IsOpen) await stream.CloseAsync().ConfigureAwait(false);
            // The close reason, if the server closed first and it was not read yet.
            while (queue.Reader.TryRead(out var rest)) if (rest.Type == "close") Log("info", rest.Data);
            received += Interlocked.Read(ref skipped);
            if (stream is Grpc.GrpcStreamSession ended) status = (ended.StatusCode, ended.StatusName, ended.StatusDetail);
            if (received > MaxLoggedMessages) Log("info", $"… {received - MaxLoggedMessages} more messages not shown{(skipped > 0 ? $" ({skipped} arrived faster than the script could take them and were skipped)" : "")}.");
        }

        // A gRPC call this step ended itself (count, script, timeout) is cancelled by the client: that is the rule
        // working, not a failure; unless nothing came at all before the time ran out.
        string? failure = status.Code is > 0 ? $"{status.Name} {status.Code}" + (status.Detail.Length > 0 ? ": " + status.Detail : "") : null;
        if (status.Code == 1 && stoppedByRule) failure = timedOut && received == 0 ? $"Nothing received within {timeout} ms." : null;
        return Outcome(new ResponseResult
        {
            Status = status.Code ?? 101, Reason = $"{received} message{(received == 1 ? "" : "s")} received", Method = tag, ResolvedUrl = target.Url.ToString(),
            // A gRPC call that ended with an error status fails the step.
            ErrorKind = failure is not null ? ErrorKind.Other : ErrorKind.None,
            ErrorMessage = failure,
            Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, sw.Elapsed),
        });
    }
}
