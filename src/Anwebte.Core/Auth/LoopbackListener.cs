using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Anwebte.Core.Auth;

/// <summary>
/// A one-shot HTTP listener on 127.0.0.1 for OAuth redirects (no URL ACL or admin rights needed).
/// Serves a small page on the callback path; for the implicit grant that page forwards the URL fragment to /token.
/// </summary>
public sealed class LoopbackListener : IDisposable
{
    readonly TcpListener _listener;

    public LoopbackListener(int port = 0, string callbackPath = "/callback")
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        CallbackPath = callbackPath;
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public string CallbackPath { get; }
    public string RedirectUri => $"http://127.0.0.1:{Port}{CallbackPath}";

    /// <summary>Waits for a request to <paramref name="path"/> carrying a query, answering every request with a closing page.</summary>
    public async Task<Dictionary<string, string>> WaitForQueryAsync(string path, bool forwardFragment, TimeSpan timeout, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            while (true)
            {
                using var client = await _listener.AcceptTcpClientAsync(cts.Token).ConfigureAwait(false);
                await using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false) ?? "";
                while (!string.IsNullOrEmpty(await reader.ReadLineAsync(cts.Token).ConfigureAwait(false))) { }
                var target = line.Split(' ') is { Length: >= 2 } parts ? parts[1] : "/";
                var q = target.IndexOf('?');
                var reqPath = q >= 0 ? target[..q] : target;
                var query = q >= 0 ? Parse(target[(q + 1)..]) : new Dictionary<string, string>();
                var done = reqPath == path && query.Count > 0;
                var body = done || !forwardFragment
                    ? "<html><body style=\"font-family:Segoe UI;background:#23271F;color:#E9EBE1;padding:40px\"><h3>ANWEBTE</h3><p>Signed in. You can close this tab.</p></body></html>"
                    : "<html><body><script>location.replace('/token?' + location.hash.substring(1));</script></body></html>";
                var bytes = Encoding.UTF8.GetBytes(body);
                var head = $"HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cts.Token).ConfigureAwait(false);
                await stream.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
                if (done) return query;
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new AuthException("Sign-in did not finish in time; the browser never came back to ANWEBTE.");
        }
    }

    static Dictionary<string, string> Parse(string q) =>
        q.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .ToDictionary(p => Uri.UnescapeDataString(p[0].Replace('+', ' ')), p => p.Length > 1 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "");

    public void Dispose() => _listener.Stop();
}
