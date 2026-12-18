using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Anwebte.Core.Run;
using Anwebte.Core.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Anwebte.Mock;

public sealed class MockException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record MockCall(DateTimeOffset At, string Method, string Path, int Status, string? Matched, double Ms,
    IReadOnlyList<KeyValuePair<string, string>> RequestHeaders, string RequestBody, string ResponseBody);

/// <summary>The last <see cref="Capacity"/> calls, bodies cut at <see cref="MaxBody"/> characters.</summary>
public sealed class MockLog
{
    public const int Capacity = 1000;
    public const int MaxBody = 64 * 1024;
    readonly LinkedList<MockCall> _calls = new();
    readonly object _gate = new();

    public event Action<MockCall>? Added;

    public void Add(MockCall call)
    {
        lock (_gate)
        {
            _calls.AddLast(call);
            while (_calls.Count > Capacity) _calls.RemoveFirst();
        }
        Added?.Invoke(call);
    }

    public IReadOnlyList<MockCall> Snapshot() { lock (_gate) return _calls.ToList(); }
    public void Clear() { lock (_gate) _calls.Clear(); }

    internal static string Cut(string s) => s.Length > MaxBody ? s[..MaxBody] + "…" : s;
}

/// <summary>
/// A local HTTP server answering with a collection's saved examples (see <see cref="MockMatcher"/>). It listens on
/// 127.0.0.1 unless the definition is public; it never reads anything but the examples it is given.
/// </summary>
/// <param name="mask">The secrets to hide in the call log, asked for on every call (so secrets added meanwhile are hidden too).</param>
public sealed class MockServer(MockDef def, Func<IReadOnlyList<MockCandidate>> candidates, Func<SecretMask?>? mask = null) : IAsyncDisposable
{
    WebApplication? _app;
    public MockDef Definition { get; } = def;
    public MockLog Log { get; } = new();
    public bool IsRunning => _app is not null;
    public string Url => $"http://{(Definition.Public ? "localhost" : "127.0.0.1")}:{Definition.Port}";

    public async Task StartAsync()
    {
        if (_app is not null) return;
        var b = WebApplication.CreateSlimBuilder();
        b.Logging.ClearProviders();
        b.WebHost.ConfigureKestrel(k =>
        {
            k.Limits.MaxRequestBodySize = 32 * 1024 * 1024;
            k.Listen(Definition.Public ? IPAddress.Any : IPAddress.Loopback, Definition.Port);
        });
        var app = b.Build();
        app.Run(Handle);
        try { await app.StartAsync().ConfigureAwait(false); }
        catch (Exception e) when (e is IOException or SocketException || e.InnerException is SocketException)
        {
            await app.DisposeAsync().ConfigureAwait(false);
            throw new MockException($"Port {Definition.Port} is in use by another program: choose another port.", e);
        }
        _app = app;
    }

    async Task Handle(HttpContext ctx)
    {
        var sw = Stopwatch.StartNew();
        string body;
        using (var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8))
        {
            var buffer = new char[MockLog.MaxBody + 1];
            var n = await reader.ReadBlockAsync(buffer, ctx.RequestAborted).ConfigureAwait(false);
            body = new string(buffer, 0, n);
        }
        var call = new MockRequest(ctx.Request.Method, ctx.Request.Path.Value ?? "/",
            ctx.Request.Query.SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string>(q.Key, v ?? ""))).ToList(),
            ctx.Request.Headers.ToDictionary(h => h.Key, h => h.Value.ToString(), StringComparer.OrdinalIgnoreCase), body);
        IReadOnlyList<MockCandidate> pool;
        try { pool = candidates(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { pool = []; }
        var match = MockMatcher.Match(call, pool);
        if (Definition.DelayMs > 0) await Task.Delay(Definition.DelayMs, ctx.RequestAborted).ConfigureAwait(false);
        string responseBody;
        int status;
        if (match is null)
        {
            status = 404;
            responseBody = JsonSerializer.Serialize(new
            {
                error = $"No saved example matches {call.Method} {call.Path}.",
                hint = "Save an example on a request of this collection with this method and path, or send x-mock-response-name.",
            });
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = "application/json";
        }
        else
        {
            var e = match.Candidate.Example;
            status = e.Status is >= 100 and <= 999 ? e.Status : 200;
            responseBody = e.Body;
            ctx.Response.StatusCode = status;
            foreach (var h in e.Headers)
            {
                if (h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
                    || h.Key.Equals("Connection", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Content-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                ctx.Response.Headers.Append(h.Key, h.Value);
            }
            if (!e.Headers.Any(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
                ctx.Response.ContentType = e.Language switch { "json" => "application/json", "xml" => "application/xml", "html" => "text/html", _ => "text/plain" };
            ctx.Response.Headers["X-Anwebte-Mock"] = match.Candidate.Name;
        }
        await ctx.Response.WriteAsync(responseBody, ctx.RequestAborted).ConfigureAwait(false);
        var masker = mask?.Invoke();
        string M(string s) => masker?.Mask(s) ?? s;
        Log.Add(new MockCall(DateTimeOffset.Now, call.Method, M(ctx.Request.Path.Value + ctx.Request.QueryString.Value), status, match?.Candidate.Name,
            sw.Elapsed.TotalMilliseconds, call.Headers.Select(h => new KeyValuePair<string, string>(h.Key, M(h.Value))).ToList(),
            M(MockLog.Cut(body)), M(MockLog.Cut(responseBody))));
    }

    public async Task StopAsync()
    {
        if (_app is not { } app) return;
        _app = null;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try { await app.StopAsync(cts.Token).ConfigureAwait(false); }
        finally { await app.DisposeAsync().ConfigureAwait(false); }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
