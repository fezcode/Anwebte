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
public sealed class StreamStepRunner(HttpEngine engine, IScriptEngine scripts, SecretVault vault, CookieJar cookies, string workspaceRoot) : IStreamStepRunner
{
    public const int DefaultTimeoutMs = 10_000;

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

        StreamTarget target;
        IStreamSession stream;
        try
        {
            target = StreamTarget.Prepare(engine, item, spec, scopes, vault, workspaceRoot);
            stream = await target.OpenAsync(spec, null, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is ProtocolException or RequestPreparationException or UriFormatException or ArgumentException)
        {
            return Outcome(new ResponseResult { ErrorKind = ErrorKind.Other, ErrorMessage = e.Message, Method = tag, ResolvedUrl = spec.Url });
        }

        var received = 0;
        var closeRequested = false;
        await using (stream)
        {
            var queue = Channel.CreateUnbounded<ProtocolMessage>();
            var seen = new HashSet<ProtocolMessage>(ReferenceEqualityComparer.Instance);
            void OnAdded(ProtocolMessage m) { lock (seen) if (seen.Add(m)) queue.Writer.TryWrite(m); }
            stream.Log.Added += OnAdded;
            foreach (var m in stream.Log.Snapshot()) OnAdded(m);
            _ = stream.Completion.ContinueWith(_ => queue.Writer.TryComplete(), TaskScheduler.Default);

            var timeout = spec.Socket.TimeoutMs > 0 ? spec.Socket.TimeoutMs : DefaultTimeoutMs;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(timeout);

            foreach (var saved in spec.Socket.Messages)
            {
                var data = VariableResolver.Resolve(saved.Data, scopes).Text;
                try { await stream.SendAsync(data, saved.Event).ConfigureAwait(false); }
                catch (ProtocolException e) { Log("error", $"Could not send \"{saved.Name}\": {e.Message}"); break; }
            }

            try
            {
                while (!closeRequested && (spec.Socket.StopAfterMessages <= 0 || received < spec.Socket.StopAfterMessages))
                {
                    if (!await queue.Reader.WaitToReadAsync(deadline.Token).ConfigureAwait(false)) break;
                    if (!queue.Reader.TryRead(out var m)) continue;
                    if (m.Type == "close") { Log("info", m.Data); continue; }
                    if (m.Direction != "in") continue;
                    received++;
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
                    var o = await scripts.RunAsync(new ScriptRun($"{item.Name} / on message", spec.Scripts.Test), ctx, ct).ConfigureAwait(false);
                    tests.AddRange(ctx.Tests);
                    changes.AddRange(ctx.Changes);
                    console.AddRange(o.Console);
                    if (!o.Ok && o.Error is not null) tests.Add(new TestResult("Script error: on message", false, o.Error, item.Name));
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Log("info", $"Stopped after {timeout} ms.");
            }
            if (stream.IsOpen) await stream.CloseAsync().ConfigureAwait(false);
            // The close reason, if the server closed first and it was not read yet.
            while (queue.Reader.TryRead(out var rest)) if (rest.Type == "close") Log("info", rest.Data);
        }

        return Outcome(new ResponseResult
        {
            Status = 101, Reason = $"{received} message{(received == 1 ? "" : "s")} received", Method = tag, ResolvedUrl = target.Url.ToString(),
            Timings = new Timings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, sw.Elapsed),
        });
    }
}
