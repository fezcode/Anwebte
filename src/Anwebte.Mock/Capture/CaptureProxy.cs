using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;

namespace Anwebte.Mock.Capture;

/// <summary>One request through the proxy. A tunnel (HTTPS without the capture root) records the host only.</summary>
public sealed record CapturedExchange(DateTimeOffset At, string Method, string Url, IReadOnlyList<KeyValuePair<string, string>> RequestHeaders, string RequestBody,
    int Status, IReadOnlyList<KeyValuePair<string, string>> ResponseHeaders, string ResponseBody, double Ms, bool Tunnel, string? Error);

/// <param name="Root">When set (and trusted by the client), HTTPS is opened and recorded; otherwise it is only tunnelled.</param>
public sealed record CaptureOptions(int Port, CaptureRoot? Root = null, TimeSpan? ReadTimeout = null, int MaxRecordedBody = 1024 * 1024,
    long MaxForwardedBody = 32L * 1024 * 1024);

/// <summary>The last <see cref="Capacity"/> exchanges.</summary>
public sealed class CaptureLog
{
    public const int Capacity = 2000;
    readonly LinkedList<CapturedExchange> _items = new();
    readonly object _gate = new();
    public event Action<CapturedExchange>? Added;

    public void Add(CapturedExchange e)
    {
        lock (_gate)
        {
            _items.AddLast(e);
            while (_items.Count > Capacity) _items.RemoveFirst();
        }
        Added?.Invoke(e);
    }

    public IReadOnlyList<CapturedExchange> Snapshot() { lock (_gate) return _items.ToList(); }
    public void Clear() { lock (_gate) _items.Clear(); }
}

/// <summary>
/// A recording HTTP proxy on 127.0.0.1. Clients point at it themselves (the system proxy is never changed). Plain HTTP
/// is forwarded and recorded; CONNECT is tunnelled and recorded by host, unless a capture root is given, in which case
/// TLS is opened with a certificate for the host signed by that root, and the requests inside are forwarded and recorded.
/// Requests are read with limits: header size, body size, and a read timeout, so a bad client cannot hang it.
/// </summary>
public sealed class CaptureProxy(CaptureOptions options, HttpMessageHandler? upstream = null) : IAsyncDisposable
{
    const int MaxHead = 64 * 1024;
    static readonly HashSet<string> HopByHop = new(StringComparer.OrdinalIgnoreCase)
    {
        "Connection", "Keep-Alive", "Proxy-Connection", "Proxy-Authorization", "Proxy-Authenticate", "TE", "Trailer", "Transfer-Encoding", "Upgrade", "Host", "Content-Length",
    };

    TcpListener? _listener;
    CancellationTokenSource? _cts;
    Task? _accept;
    readonly HttpMessageInvoker _client = new(upstream ?? new SocketsHttpHandler { UseProxy = false, UseCookies = false, AllowAutoRedirect = false }, disposeHandler: true);

    public CaptureLog Log { get; } = new();
    public bool IsRunning => _listener is not null;
    public string Url => $"http://127.0.0.1:{options.Port}";
    TimeSpan ReadTimeout => options.ReadTimeout ?? TimeSpan.FromSeconds(30);

    public Task StartAsync()
    {
        if (_listener is not null) return Task.CompletedTask;
        var listener = new TcpListener(IPAddress.Loopback, options.Port);
        try { listener.Start(); }
        catch (SocketException e)
        {
            throw new MockException(e.SocketErrorCode == SocketError.AddressAlreadyInUse
                ? $"Port {options.Port} is in use by another program: choose another port."
                : $"Port {options.Port} cannot be used: {e.Message}", e);
        }
        _listener = listener;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        _accept = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { return; }
                _ = Task.Run(() => Serve(client, ct), CancellationToken.None);
            }
        }, CancellationToken.None);
        return Task.CompletedTask;
    }

    async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        {
            Stream stream = client.GetStream();
            try
            {
                var head = await ReadHead(stream, stop).ConfigureAwait(false);
                if (head is null) return;
                if (head.Value.Error is { } error) { await Reply(stream, error.Status, error.Reason).ConfigureAwait(false); return; }
                var (method, target, headers) = head.Value.Request!.Value;
                if (method.Equals("CONNECT", StringComparison.OrdinalIgnoreCase))
                {
                    await Connect(stream, target, stop).ConfigureAwait(false);
                    return;
                }
                if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.Scheme != "http")
                {
                    await Reply(stream, 400, "This is a proxy: send the full URL (http://host/path), or CONNECT for HTTPS.").ConfigureAwait(false);
                    return;
                }
                await Forward(stream, method, uri, headers, stop).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException or AuthenticationException) { }
        }
    }

    readonly record struct HeadError(int Status, string Reason);

    /// <summary>The request line and headers, read up to <see cref="MaxHead"/> bytes within the read timeout.</summary>
    async Task<(HeadError? Error, (string Method, string Target, List<KeyValuePair<string, string>> Headers)? Request)?> ReadHead(Stream stream, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(ReadTimeout);
        var buffer = new List<byte>(1024);
        var one = new byte[1];
        while (true)
        {
            int n;
            try { n = await stream.ReadAsync(one, timeout.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return null; }
            if (n == 0) return null;
            buffer.Add(one[0]);
            if (buffer.Count > MaxHead) return (new HeadError(431, "Request headers too large."), null);
            var c = buffer.Count;
            if (c >= 4 && buffer[c - 4] == '\r' && buffer[c - 3] == '\n' && buffer[c - 2] == '\r' && buffer[c - 1] == '\n') break;
        }
        var lines = Encoding.Latin1.GetString(buffer.ToArray()).Split("\r\n");
        var parts = lines[0].Split(' ');
        if (parts.Length != 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal) || parts[0].Length == 0 || !parts[0].All(char.IsAsciiLetterUpper))
            return (new HeadError(400, "That is not an HTTP request."), null);
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var line in lines.Skip(1).Where(l => l.Length > 0))
        {
            var colon = line.IndexOf(':');
            if (colon <= 0) return (new HeadError(400, "A header line is malformed."), null);
            headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
        }
        return (null, (parts[0], parts[1], headers));
    }

    static async Task Reply(Stream stream, int status, string text)
    {
        var body = Encoding.UTF8.GetBytes(text);
        var head = $"HTTP/1.1 {status} {StatusText(status)}\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head)).ConfigureAwait(false);
        await stream.WriteAsync(body).ConfigureAwait(false);
    }

    static string StatusText(int status) => status switch
    {
        200 => "OK", 400 => "Bad Request", 413 => "Content Too Large", 431 => "Request Header Fields Too Large", 502 => "Bad Gateway", _ => "Status",
    };

    async Task Connect(Stream client, string target, CancellationToken stop)
    {
        var colon = target.LastIndexOf(':');
        var host = colon > 0 ? target[..colon].Trim('[', ']') : target;
        var port = colon > 0 && int.TryParse(target[(colon + 1)..], out var p) ? p : 443;
        if (options.Root is { } root)
        {
            await client.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), stop).ConfigureAwait(false);
            using var tls = new SslStream(client, leaveInnerStreamOpen: false);
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = root.LeafFor(host),
                ClientCertificateRequired = false,
                ApplicationProtocols = [SslApplicationProtocol.Http11],
            }, stop).ConfigureAwait(false);
            // One exchange per connection (the reply closes it): clients open a new one for the next request.
            var head = await ReadHead(tls, stop).ConfigureAwait(false);
            if (head is null) return;
            if (head.Value.Error is { } error) { await Reply(tls, error.Status, error.Reason).ConfigureAwait(false); return; }
            var (method, path, headers) = head.Value.Request!.Value;
            var authority = port == 443 ? host : $"{host}:{port}";
            if (!Uri.TryCreate(path.StartsWith('/') ? $"https://{authority}{path}" : path, UriKind.Absolute, out var uri))
            {
                await Reply(tls, 400, "The request target is not valid.").ConfigureAwait(false);
                return;
            }
            await Forward(tls, method, uri, headers, stop).ConfigureAwait(false);
            return;
        }
        // No root: a plain tunnel, recorded by host only (nothing inside is seen).
        var sw = Stopwatch.StartNew();
        using var upstreamSocket = new TcpClient();
        try { await upstreamSocket.ConnectAsync(host, port, stop).ConfigureAwait(false); }
        catch (SocketException e)
        {
            await Reply(client, 502, $"Could not reach {host}:{port}: {e.Message}").ConfigureAwait(false);
            Log.Add(new CapturedExchange(DateTimeOffset.Now, "CONNECT", $"https://{host}:{port}", [], "", 502, [], "", sw.Elapsed.TotalMilliseconds, true, e.Message));
            return;
        }
        await client.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), stop).ConfigureAwait(false);
        Log.Add(new CapturedExchange(DateTimeOffset.Now, "CONNECT", $"https://{host}:{port}", [], "", 200, [], "", 0, true, null));
        var upstream = upstreamSocket.GetStream();
        using var done = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var a = client.CopyToAsync(upstream, done.Token);
        var b = upstream.CopyToAsync(client, done.Token);
        try { await Task.WhenAny(a, b).ConfigureAwait(false); }
        finally { done.Cancel(); }
    }

    async Task Forward(Stream client, string method, Uri uri, List<KeyValuePair<string, string>> headers, CancellationToken stop)
    {
        var sw = Stopwatch.StartNew();
        byte[] body;
        try { body = await ReadBody(client, headers, stop).ConfigureAwait(false); }
        catch (BodyTooLarge) { await Reply(client, 413, "The request body is too large for the capture proxy.").ConfigureAwait(false); return; }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested) { return; }
        using var request = new HttpRequestMessage(new HttpMethod(method), uri) { Version = HttpVersion.Version11 };
        if (body.Length > 0 || method is "POST" or "PUT" or "PATCH") request.Content = new ByteArrayContent(body);
        foreach (var (k, v) in headers)
        {
            if (HopByHop.Contains(k)) continue;
            if (!request.Headers.TryAddWithoutValidation(k, v)) request.Content?.Headers.TryAddWithoutValidation(k, v);
        }
        HttpResponseMessage response;
        try { response = await _client.SendAsync(request, stop).ConfigureAwait(false); }
        catch (HttpRequestException e)
        {
            await Reply(client, 502, $"Could not reach {uri.Authority}: {e.Message}").ConfigureAwait(false);
            Log.Add(Exchange(method, uri, headers, body, 502, [], [], sw, e.Message));
            return;
        }
        using (response)
        {
            // Streamed through as it arrives (downloads and event streams are not held), its length passed on when known;
            // only the first part is kept for the record.
            var responseHeaders = response.Headers.Concat(response.Content.Headers)
                .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).Where(h => !HopByHop.Contains(h.Key)).ToList();
            var length = response.Content.Headers.ContentLength;
            var head = new StringBuilder($"HTTP/1.1 {(int)response.StatusCode} {response.ReasonPhrase}\r\n");
            foreach (var (k, v) in responseHeaders) head.Append(k).Append(": ").Append(v).Append("\r\n");
            head.Append(length is { } n ? $"Content-Length: {n}\r\n" : "Transfer-Encoding: chunked\r\n").Append("Connection: close\r\n\r\n");
            await client.WriteAsync(Encoding.Latin1.GetBytes(head.ToString()), stop).ConfigureAwait(false);
            await client.FlushAsync(stop).ConfigureAwait(false);
            var kept = new MemoryStream();
            string? error = null;
            try
            {
                await using var source = await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer, stop).ConfigureAwait(false)) > 0)
                {
                    if (kept.Length < options.MaxRecordedBody + 1) kept.Write(buffer, 0, (int)Math.Min(read, options.MaxRecordedBody + 1 - kept.Length));
                    if (length is null)
                    {
                        await client.WriteAsync(Encoding.ASCII.GetBytes($"{read:X}\r\n"), stop).ConfigureAwait(false);
                        await client.WriteAsync(buffer.AsMemory(0, read), stop).ConfigureAwait(false);
                        await client.WriteAsync("\r\n"u8.ToArray(), stop).ConfigureAwait(false);
                    }
                    else await client.WriteAsync(buffer.AsMemory(0, read), stop).ConfigureAwait(false);
                    await client.FlushAsync(stop).ConfigureAwait(false);
                }
                if (length is null) await client.WriteAsync("0\r\n\r\n"u8.ToArray(), stop).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or IOException)
            {
                error = "The response was cut off: " + e.Message;
            }
            Log.Add(Exchange(method, uri, headers, body, (int)response.StatusCode, responseHeaders, kept.ToArray(), sw, error));
        }
    }

    CapturedExchange Exchange(string method, Uri uri, List<KeyValuePair<string, string>> headers, byte[] body, int status,
        List<KeyValuePair<string, string>> responseHeaders, byte[] responseBody, Stopwatch sw, string? error) =>
        new(DateTimeOffset.Now, method, uri.ToString(), headers.Where(h => !h.Key.Equals("Proxy-Connection", StringComparison.OrdinalIgnoreCase)).ToList(),
            Text(body), status, responseHeaders, Text(responseBody), sw.Elapsed.TotalMilliseconds, false, error);

    string Text(byte[] bytes)
    {
        var cut = bytes.Length > options.MaxRecordedBody ? bytes[..options.MaxRecordedBody] : bytes;
        return Encoding.UTF8.GetString(cut) + (cut.Length < bytes.Length ? "…" : "");
    }

    sealed class BodyTooLarge : Exception;

    async Task<byte[]> ReadBody(Stream stream, List<KeyValuePair<string, string>> headers, CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(ReadTimeout);
        var length = headers.FirstOrDefault(h => h.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)).Value;
        var chunked = headers.Any(h => h.Key.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase) && h.Value.Contains("chunked", StringComparison.OrdinalIgnoreCase));
        if (chunked) return await ReadChunked(stream, timeout.Token).ConfigureAwait(false);
        if (length is null) return [];
        if (!long.TryParse(length, out var n) || n < 0) throw new BodyTooLarge();
        if (n > options.MaxForwardedBody) throw new BodyTooLarge();
        var body = new byte[n];
        var read = 0;
        while (read < n)
        {
            var got = await stream.ReadAsync(body.AsMemory(read), timeout.Token).ConfigureAwait(false);
            if (got == 0) throw new IOException("The client closed before sending the whole body.");
            read += got;
        }
        return body;
    }

    async Task<byte[]> ReadChunked(Stream stream, CancellationToken ct)
    {
        using var all = new MemoryStream();
        while (true)
        {
            var sizeLine = await ReadLine(stream, ct).ConfigureAwait(false);
            if (!long.TryParse(sizeLine.Split(';')[0].Trim(), System.Globalization.NumberStyles.HexNumber, null, out var size) || size < 0) throw new BodyTooLarge();
            if (all.Length + size > options.MaxForwardedBody) throw new BodyTooLarge();
            if (size == 0)
            {
                while ((await ReadLine(stream, ct).ConfigureAwait(false)).Length > 0) { }
                return all.ToArray();
            }
            var chunk = new byte[size];
            var read = 0;
            while (read < size)
            {
                var got = await stream.ReadAsync(chunk.AsMemory(read), ct).ConfigureAwait(false);
                if (got == 0) throw new IOException("The client closed mid-chunk.");
                read += got;
            }
            all.Write(chunk);
            await ReadLine(stream, ct).ConfigureAwait(false);
        }
    }

    static async Task<string> ReadLine(Stream stream, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var one = new byte[1];
        while (true)
        {
            if (await stream.ReadAsync(one, ct).ConfigureAwait(false) == 0) throw new IOException("The client closed.");
            if (one[0] == '\n') return sb.ToString().TrimEnd('\r');
            if (sb.Length > 8192) throw new BodyTooLarge();
            sb.Append((char)one[0]);
        }
    }

    public async Task StopAsync()
    {
        if (_listener is not { } listener) return;
        _listener = null;
        _cts?.Cancel();
        listener.Stop();
        if (_accept is not null) await _accept.ConfigureAwait(false);
        _cts?.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _client.Dispose();
    }
}
