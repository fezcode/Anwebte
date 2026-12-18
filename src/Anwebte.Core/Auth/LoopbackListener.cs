using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Anwebte.Core.Auth;

/// <summary>
/// A one-shot HTTP listener on the loopback interface for OAuth redirects (no URL ACL or admin rights needed).
/// Listens on IPv4 and, for "localhost", IPv6 too, so browsers that resolve localhost to ::1 arrive.
/// Serves a small page; for the implicit grant that page forwards the URL fragment to /token.
/// </summary>
public sealed class LoopbackListener : IDisposable
{
    readonly List<TcpListener> _listeners = new();

    /// <summary>A listener for the configured redirect URI (sent to the provider exactly as written), or a free port on 127.0.0.1.</summary>
    public LoopbackListener(string? redirectUri = null)
    {
        if (string.IsNullOrWhiteSpace(redirectUri))
        {
            _listeners.Add(Start(IPAddress.Loopback, 0));
            CallbackPath = "/callback";
            RedirectUri = $"http://127.0.0.1:{Port}{CallbackPath}";
            return;
        }
        if (!Uri.TryCreate(redirectUri, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttp || u.Host is not ("127.0.0.1" or "localhost" or "[::1]"))
            throw new AuthException($"ANWEBTE can only receive the sign-in on a loopback address (http://127.0.0.1:PORT/... or http://localhost:PORT/...), not {redirectUri}. Leave Redirect URI empty to use a free port.");
        if (u.IsDefaultPort && !redirectUri.Contains(":80", StringComparison.Ordinal))
            throw new AuthException("Put a port in the redirect URI, e.g. http://localhost:5555/callback.");
        try
        {
            if (u.Host != "[::1]") _listeners.Add(Start(IPAddress.Loopback, u.Port));
            if (u.Host is "localhost" or "[::1]" && Socket.OSSupportsIPv6)
            {
                try { _listeners.Add(Start(IPAddress.IPv6Loopback, u.Port)); }
                catch (SocketException) when (_listeners.Count > 0) { }
            }
        }
        catch (SocketException e)
        {
            Dispose();
            throw new AuthException($"Port {u.Port} for the redirect URI is in use; close what uses it or pick another port.", e);
        }
        CallbackPath = u.AbsolutePath;
        RedirectUri = redirectUri;
    }

    static TcpListener Start(IPAddress address, int port)
    {
        var l = new TcpListener(address, port);
        l.Start();
        return l;
    }

    public int Port => ((IPEndPoint)_listeners[0].LocalEndpoint).Port;
    public string CallbackPath { get; }
    public string RedirectUri { get; }

    /// <summary>Waits for a request to <paramref name="path"/> carrying a query, answering every request with a closing page.</summary>
    public async Task<Dictionary<string, string>> WaitForQueryAsync(string path, bool forwardFragment, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var accepts = _listeners.ToDictionary(l => l, l => l.AcceptTcpClientAsync(cts.Token).AsTask());
        try
        {
            while (true)
            {
                var done = await Task.WhenAny(accepts.Values).ConfigureAwait(false);
                var listener = accepts.First(a => a.Value == done).Key;
                using var client = await done.ConfigureAwait(false);
                accepts[listener] = listener.AcceptTcpClientAsync(cts.Token).AsTask();
                var query = await HandleAsync(client, path, forwardFragment, cts.Token).ConfigureAwait(false);
                if (query is not null) return query;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AuthException("Sign-in did not finish in time; the browser never came back to ANWEBTE.");
        }
    }

    static async Task<Dictionary<string, string>?> HandleAsync(TcpClient client, string path, bool forwardFragment, CancellationToken ct)
    {
        await using var stream = client.GetStream();
        using var readCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        readCts.CancelAfter(TimeSpan.FromSeconds(10));
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
        string line;
        try
        {
            line = await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false) ?? "";
            while (!string.IsNullOrEmpty(await reader.ReadLineAsync(readCts.Token).ConfigureAwait(false))) { }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (IOException) { return null; }
        var target = line.Split(' ') is { Length: >= 2 } parts ? parts[1] : "/";
        var q = target.IndexOf('?');
        var reqPath = q >= 0 ? target[..q] : target;
        var query = q >= 0 ? Parse(target[(q + 1)..]) : new Dictionary<string, string>();
        var done = reqPath == path && query.Count > 0;
        var body = done || !forwardFragment || reqPath == "/token"
            ? "<html><body style=\"font-family:Segoe UI;background:#23271F;color:#E9EBE1;padding:40px\"><h3>ANWEBTE</h3><p>" +
              (done ? "Signed in. You can close this tab." : "Nothing to do here.") + "</p></body></html>"
            : "<html><body><script>location.replace('/token?' + location.hash.substring(1));</script></body></html>";
        var bytes = Encoding.UTF8.GetBytes(body);
        var head = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct).ConfigureAwait(false);
            await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
        }
        catch (IOException) { }
        return done ? query : null;
    }

    static Dictionary<string, string> Parse(string q)
    {
        var result = new Dictionary<string, string>();
        foreach (var p in q.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)))
            result.TryAdd(Uri.UnescapeDataString(p[0].Replace('+', ' ')), p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");
        return result;
    }

    public void Dispose()
    {
        foreach (var l in _listeners) l.Stop();
    }
}
