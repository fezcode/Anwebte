using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using Anwebte.Core.Model;
using Anwebte.Core.State;

namespace Anwebte.Core.Http;

/// <summary>Sends prepared requests. Never throws for network failures: they come back as <see cref="ErrorKind"/>.</summary>
public sealed class HttpEngine : IDisposable
{
    readonly CookieJar _cookies;
    readonly string _tempDir;
    public const int MaxRedirects = 10;
    readonly Dictionary<(bool Verify, string? Credential, bool Proxy, global::Anwebte.Core.Network.ClientCertificate? Cert), HttpMessageInvoker> _invokers = new();
    global::Anwebte.Core.Network.NetworkProfile _network = global::Anwebte.Core.Network.NetworkProfile.Empty;
    System.Security.Cryptography.X509Certificates.X509Certificate2Collection? _caBundle;

    /// <summary>Certificates and proxy for every request. Setting it drops pooled connections.</summary>
    public global::Anwebte.Core.Network.NetworkProfile Network
    {
        get => _network;
        set
        {
            lock (_gate)
            {
                _network = value;
                _caBundle = null;
                foreach (var inv in _invokers.Values) inv.Dispose();
                _invokers.Clear();
            }
        }
    }
    readonly object _gate = new();

    static HttpEngine() => _ = TlsEventListener.Instance;

    public HttpEngine(CookieJar cookies, string tempDir)
    {
        _cookies = cookies;
        _tempDir = tempDir;
    }

    /// <summary>Name resolution; replaceable for tests and for a hosts-file style override later.</summary>
    public Func<string, CancellationToken, Task<IPAddress[]>> Resolve { get; set; } = (host, ct) => Dns.GetHostAddressesAsync(host, ct);

    /// <summary>Used when a request has no timeout of its own. 0 means none.</summary>
    public int DefaultTimeoutMs { get; set; } = 30000;

    public void SetDefaultTimeout(int ms) => DefaultTimeoutMs = Math.Max(0, ms);

    /// <summary>Sends a side request (OAuth token endpoint) with the network settings, no redirects, no cookies.</summary>
    public async Task<HttpResponseMessage> SendRawAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        return await Invoker(new RequestSettings(), request.RequestUri!).SendAsync(request, timeout.Token).ConfigureAwait(false);
    }

    public async Task<ResponseResult> SendAsync(PreparedRequest prepared, RequestSettings settings, CancellationToken ct)
    {
        var msg = prepared.Message;
        msg.Version = settings.HttpVersion switch { "2" => HttpVersion.Version20, "3" => HttpVersion.Version30, _ => HttpVersion.Version11 };
        msg.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
        var userCookie = msg.Headers.TryGetValues("Cookie", out var uc) ? string.Join("; ", uc) : null;
        ApplyCookies(msg, settings, userCookie);
        var requestHeaders = SnapshotHeaders(msg);

        var recorder = new TimingRecorder();
        msg.Options.Set(TimingRecorder.Key, recorder);
        var timeout = settings.TimeoutMs ?? DefaultTimeoutMs;
        using var timeoutCts = timeout > 0 ? new CancellationTokenSource(timeout) : new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
        var start = Stopwatch.GetTimestamp();
        IReadOnlySet<string> authQueryKeys = new HashSet<string>();
        var hopList = new List<Hop>();
        var current = msg;
        var hopStart = start;

        Hop MakeHop(HttpRequestMessage req, HttpResponseMessage? resp, long headersAt, TimeSpan download)
        {
            var toHeaders = Stopwatch.GetElapsedTime(hopStart, headersAt);
            var wait = toHeaders - recorder.Dns - recorder.Connect - recorder.Tls;
            var headers = resp is null ? [] : resp.Headers.Concat(resp.Content.Headers)
                .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
            return new Hop(req.Method.Method, Redact(req.RequestUri!, authQueryKeys), resp is null ? null : (int)resp.StatusCode, resp?.ReasonPhrase ?? "",
                headers, new Timings(recorder.Dns, recorder.Connect, recorder.Tls, wait < TimeSpan.Zero ? TimeSpan.Zero : wait, download, toHeaders + download),
                recorder.Certificate);
        }

        ResponseResult Fail(ErrorKind kind, string message)
        {
            hopList.Add(MakeHop(current, null, Stopwatch.GetTimestamp(), default));
            return new()
            {
                ErrorKind = kind, ErrorMessage = message, ResolvedUrl = prepared.ResolvedUrl, Method = msg.Method.Method,
                RequestHeaders = requestHeaders, Hops = hopList,
                Timings = new Timings(recorder.Dns, recorder.Connect, recorder.Tls, default, default, Stopwatch.GetElapsedTime(start)),
            };
        }

        try
        {
            if (prepared.AuthApplier is Auth.IAuthPreflight preflight && prepared.AuthContext is { } authContext)
            {
                var sendSettings = settings;
                await preflight.PrepareAsync(msg, prepared.AuthFields,
                    authContext with { Send = (req, ct2) => Invoker(sendSettings, req.RequestUri!).SendAsync(req, ct2) }, linked.Token).ConfigureAwait(false);
            }
            authQueryKeys = QueryKeys(msg.RequestUri!).Except(QueryKeys(new Uri(prepared.ResolvedUrl)), StringComparer.Ordinal).ToHashSet(StringComparer.Ordinal);
            if (msg.Content is not null && (settings.FollowRedirects || prepared.AuthApplier is Auth.IAuthHandshake))
                await msg.Content.LoadIntoBufferAsync(linked.Token).ConfigureAwait(false);
            var credential = prepared.AuthApplier is Auth.ICredentialAuth ca ? ca.Credentials(prepared.AuthFields) : ((System.Net.ICredentials, string)?)null;
            var hops = 0;
            HttpResponseMessage response;
            while (true)
            {
                hopStart = Stopwatch.GetTimestamp();
                // Handler credentials (NTLM) go only to the origin the user addressed, as curl does without --location-trusted.
                var onOrigin = SameOrigin(msg.RequestUri!, current.RequestUri!);
                response = await Invoker(settings, current.RequestUri!, onOrigin ? credential : null).SendAsync(current, linked.Token).ConfigureAwait(false);
                if (settings.UseCookies && response.Headers.TryGetValues("Set-Cookie", out var setCookies))
                    _cookies.Store(current.RequestUri!, setCookies);
                if (!settings.FollowRedirects || !IsRedirect(response.StatusCode) || response.Headers.Location is not { } location) break;
                if (++hops > MaxRedirects)
                {
                    response.Dispose();
                    return Fail(ErrorKind.Protocol, $"Stopped after {MaxRedirects} redirects; the server may be redirecting in a loop.");
                }
                var next = Redirected(current, response.StatusCode, new Uri(current.RequestUri!, location), prepared.SensitiveHeaders, settings, userCookie);
                hopList.Add(MakeHop(current, response, Stopwatch.GetTimestamp(), default));
                response.Dispose();
                recorder = new TimingRecorder();
                next.Options.Set(TimingRecorder.Key, recorder);
                current = next;
            }
            // One answer to a challenge (Digest, NTLM): the scheme builds the retry from the 401 it got.
            if (response.StatusCode == HttpStatusCode.Unauthorized && prepared.AuthApplier is Auth.IAuthHandshake handshake
                && SameOrigin(msg.RequestUri!, current.RequestUri!)
                && await handshake.OnResponseAsync(current, response, prepared.AuthFields, linked.Token).ConfigureAwait(false) is { } retry)
            {
                retry.Version = current.Version;
                retry.VersionPolicy = current.VersionPolicy;
                if (retry.Content is null && current.Content is not null && retry.Method == current.Method) retry.Content = current.Content;
                foreach (var h in current.Headers)
                    if (!retry.Headers.Contains(h.Key) && !h.Key.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                        retry.Headers.TryAddWithoutValidation(h.Key, h.Value);
                hopList.Add(MakeHop(current, response, Stopwatch.GetTimestamp(), default));
                response.Dispose();
                recorder = new TimingRecorder();
                retry.Options.Set(TimingRecorder.Key, recorder);
                hopStart = Stopwatch.GetTimestamp();
                response = await Invoker(settings, retry.RequestUri!, credential).SendAsync(retry, linked.Token).ConfigureAwait(false);
                if (settings.UseCookies && response.Headers.TryGetValues("Set-Cookie", out var retryCookies)) _cookies.Store(retry.RequestUri!, retryCookies);
                current = retry;
            }
            using var _ = response;
            var headersAt = Stopwatch.GetTimestamp();
            var body = await ReadBodyAsync(response, settings.MaxResponseBytes, linked.Token).ConfigureAwait(false);
            var end = Stopwatch.GetTimestamp();
            var toHeaders = Stopwatch.GetElapsedTime(hopStart, headersAt);
            var wait = toHeaders - recorder.Dns - recorder.Connect - recorder.Tls;
            hopList.Add(MakeHop(current, response, headersAt, Stopwatch.GetElapsedTime(headersAt, end)));
            return new ResponseResult
            {
                Status = (int)response.StatusCode,
                Reason = response.ReasonPhrase ?? "",
                HttpVersion = response.Version,
                Headers = response.Headers.Concat(response.Content.Headers)
                    .SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList(),
                Body = body,
                ResolvedUrl = Redact(current.RequestUri!, authQueryKeys),
                Redirects = hops,
                Hops = hopList,
                Method = msg.Method.Method,
                RequestHeaders = requestHeaders,
                Timings = new Timings(recorder.Dns, recorder.Connect, recorder.Tls, wait < TimeSpan.Zero ? TimeSpan.Zero : wait,
                    Stopwatch.GetElapsedTime(headersAt, end), Stopwatch.GetElapsedTime(start, end)),
            };
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            return Fail(ErrorKind.Timeout, $"No response within {timeout} ms");
        }
        catch (OperationCanceledException)
        {
            return Fail(ErrorKind.Cancelled, "Cancelled");
        }
        catch (global::Anwebte.Core.Network.NetworkConfigException e)
        {
            return Fail(ErrorKind.Other, e.Message);
        }
        catch (Auth.AuthException e)
        {
            return Fail(ErrorKind.Other, e.Message);
        }
        catch (HttpRequestException e)
        {
            var (kind, message) = Classify(e);
            return Fail(kind, message);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or NotSupportedException or InvalidDataException)
        {
            return Fail(ErrorKind.Protocol, e.Message);
        }
    }

    static CertificateInfo Describe(System.Security.Cryptography.X509Certificates.X509Certificate certificate,
        System.Security.Cryptography.X509Certificates.X509Chain? chain, SslPolicyErrors errors)
    {
        using var c = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(certificate.GetRawCertData());
        var sans = new List<string>();
        foreach (var ext in c.Extensions.OfType<System.Security.Cryptography.X509Certificates.X509SubjectAlternativeNameExtension>())
        {
            sans.AddRange(ext.EnumerateDnsNames());
            sans.AddRange(ext.EnumerateIPAddresses().Select(ip => ip.ToString()));
        }
        var path = chain?.ChainElements.Select(e => e.Certificate.Subject).ToList() ?? [c.Subject];
        return new CertificateInfo(c.Subject, c.Issuer, new DateTimeOffset(c.NotBefore.ToUniversalTime()), new DateTimeOffset(c.NotAfter.ToUniversalTime()),
            sans, c.Thumbprint, path, errors == SslPolicyErrors.None ? "None" : errors.ToString());
    }

    static bool SameOrigin(Uri a, Uri b) =>
        Uri.Compare(a, b, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;

    static IEnumerable<string> QueryKeys(Uri u) =>
        u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2)[0]);

    /// <summary>The URL with values of auth-added query parameters (access_token, oauth_*, jwt...) blanked, for history and display.</summary>
    static string Redact(Uri u, IReadOnlySet<string> keys)
    {
        if (keys.Count == 0 || u.Query.Length == 0) return u.OriginalString;
        var parts = u.Query.TrimStart('?').Split('&').Select(p =>
        {
            var kv = p.Split('=', 2);
            return keys.Contains(kv[0]) ? kv[0] + "=REDACTED" : p;
        });
        return u.GetLeftPart(UriPartial.Path) + "?" + string.Join("&", parts);
    }

    static bool IsRedirect(HttpStatusCode code) => (int)code is 301 or 302 or 303 or 307 or 308;

    /// <summary>The handler a request to <paramref name="target"/> would use (proxy, CA trust, client certificate, TLS checks): for WebSocket upgrades.</summary>
    public HttpMessageInvoker InvokerFor(RequestSettings settings, Uri target) => Invoker(settings, target);

    /// <summary>The jar's Cookie header for <paramref name="target"/>, or null.</summary>
    public string? CookieHeaderFor(Uri target) => _cookies.HeaderFor(target);

    void ApplyCookies(HttpRequestMessage msg, RequestSettings settings, string? userCookie)
    {
        msg.Headers.Remove("Cookie");
        var jar = settings.UseCookies && msg.RequestUri is { } uri ? _cookies.HeaderFor(uri) : null;
        var value = string.Join("; ", new[] { userCookie, jar }.Where(v => !string.IsNullOrEmpty(v)));
        if (value.Length > 0) msg.Headers.TryAddWithoutValidation("Cookie", value);
    }

    /// <summary>
    /// The next request of a redirect chain: 303 (and 301/302 after POST) become GET without a body, 307/308 keep
    /// method and body. Leaving the origin drops credential headers and the user's own cookies; the jar adds the new host's.
    /// </summary>
    HttpRequestMessage Redirected(HttpRequestMessage from, HttpStatusCode code, Uri to, IReadOnlySet<string> sensitive, RequestSettings settings, string? userCookie)
    {
        var keepMethod = (int)code is 307 or 308 || ((int)code is 301 or 302 && from.Method != HttpMethod.Post);
        var method = (int)code == 303 && from.Method != HttpMethod.Head ? HttpMethod.Get : keepMethod ? from.Method : HttpMethod.Get;
        var next = new HttpRequestMessage(method, to) { Version = from.Version, VersionPolicy = from.VersionPolicy };
        var sameOrigin = Uri.Compare(from.RequestUri, to, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
        foreach (var h in from.Headers)
        {
            if (h.Key.Equals("Cookie", StringComparison.OrdinalIgnoreCase) || h.Key.Equals("Host", StringComparison.OrdinalIgnoreCase)) continue;
            if (!sameOrigin && sensitive.Contains(h.Key)) continue;
            next.Headers.TryAddWithoutValidation(h.Key, h.Value);
        }
        if (method == from.Method && from.Content is not null) next.Content = from.Content;
        ApplyCookies(next, settings, sameOrigin ? userCookie : null);
        return next;
    }

    static IReadOnlyList<KeyValuePair<string, string>> SnapshotHeaders(HttpRequestMessage msg)
    {
        IEnumerable<KeyValuePair<string, IEnumerable<string>>> all = msg.Headers;
        if (msg.Content is not null) all = all.Concat(msg.Content.Headers);
        return all.SelectMany(h => h.Value.Select(v => new KeyValuePair<string, string>(h.Key, v))).ToList();
    }

    static (ErrorKind, string) Classify(HttpRequestException e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
        {
            if (x is AuthenticationException) return (ErrorKind.Tls, x.Message);
            if (x is SocketException se)
            {
                return se.SocketErrorCode switch
                {
                    SocketError.HostNotFound or SocketError.NoData or SocketError.TryAgain => (ErrorKind.Dns, se.Message),
                    SocketError.ConnectionRefused => (ErrorKind.Refused, se.Message),
                    SocketError.TimedOut => (ErrorKind.Timeout, se.Message),
                    _ => (ErrorKind.Other, se.Message),
                };
            }
        }
        return e.HttpRequestError switch
        {
            HttpRequestError.NameResolutionError => (ErrorKind.Dns, e.Message),
            HttpRequestError.SecureConnectionError => (ErrorKind.Tls, e.Message),
            HttpRequestError.ConnectionError => (ErrorKind.Refused, e.Message),
            HttpRequestError.InvalidResponse or HttpRequestError.ResponseEnded or HttpRequestError.HttpProtocolError
                or HttpRequestError.VersionNegotiationError => (ErrorKind.Protocol, e.Message),
            _ => (ErrorKind.Other, e.Message),
        };
    }

    /// <summary>
    /// How a server certificate is judged, for HTTP and for other protocols (MQTT over TLS): the system's trust, plus the
    /// workspace's CA bundle when set; anything goes when TLS checks are off.
    /// </summary>
    public RemoteCertificateValidationCallback CertificatePolicy(bool verifyTls)
    {
        if (!verifyTls) return (_, _, _, _) => true;
        if (string.IsNullOrEmpty(_network.CaBundlePath)) return (_, _, _, errors) => errors == SslPolicyErrors.None;
        System.Security.Cryptography.X509Certificates.X509Certificate2Collection bundle;
        lock (_gate) bundle = _caBundle ??= _network.LoadCaBundle();
        return (_, certificate, serverChain, errors) =>
        {
            if (errors == SslPolicyErrors.None) return true;
            if ((errors & ~SslPolicyErrors.RemoteCertificateChainErrors) != 0 || certificate is null) return false;
            using var chain = new System.Security.Cryptography.X509Certificates.X509Chain();
            chain.ChainPolicy.TrustMode = System.Security.Cryptography.X509Certificates.X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.AddRange(bundle);
            chain.ChainPolicy.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;
            // Intermediates the server sent, so a bundle holding only the root works offline.
            if (serverChain is not null)
                foreach (var element in serverChain.ChainElements) chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            return chain.Build(System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(certificate.GetRawCertData()));
        };
    }

    /// <summary>The client certificate configured for <paramref name="target"/>, loaded, or null.</summary>
    public System.Security.Cryptography.X509Certificates.X509Certificate2? ClientCertificateFor(Uri target) => _network.CertificateFor(target)?.Load();

    HttpMessageInvoker Invoker(RequestSettings s, Uri target, (System.Net.ICredentials Credentials, string Key)? credential = null)
    {
        lock (_gate)
        {
            var cert = _network.CertificateFor(target);
            var key = (s.VerifyTls, credential?.Key, s.UseProxy, cert);
            if (_invokers.TryGetValue(key, out var inv)) return inv;
            var handler = new SocketsHttpHandler
            {
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.None,
                // Redirects are followed by SendAsync so each hop stores its cookies and credentials stay on their origin.
                AllowAutoRedirect = false,
                Credentials = credential?.Credentials,
                PreAuthenticate = false,
                PooledConnectionIdleTimeout = TimeSpan.FromSeconds(30),

                ConnectCallback = (ctx, token) =>
                {
                    ctx.InitialRequestMessage.Options.TryGetValue(TimingRecorder.Key, out var rec);
                    return ConnectAsync(ctx, rec, Resolve, token);
                },
            };
            handler.SslOptions = new SslClientAuthenticationOptions();
            if (cert is not null) handler.SslOptions.ClientCertificates = [cert.Load()];
            var decide = CertificatePolicy(s.VerifyTls);
            var policy = decide;
            // Every handshake records the server's certificate for the waterfall, whatever the decision.
            handler.SslOptions.RemoteCertificateValidationCallback = (sender, certificate, serverChain, errors) =>
            {
                if (TimingRecorder.Current.Value is { } rec && certificate is not null) rec.Certificate = Describe(certificate, serverChain, errors);
                return policy(sender, certificate, serverChain, errors);
            };
            global::Anwebte.Core.Network.ProxyConfig.Apply(handler, _network.Proxy, s.UseProxy);
            inv = new HttpMessageInvoker(handler, disposeHandler: true);
            _invokers[key] = inv;
            return inv;
        }
    }

    static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext ctx, TimingRecorder? rec,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken ct)
    {
        var t0 = Stopwatch.GetTimestamp();
        var addresses = IPAddress.TryParse(ctx.DnsEndPoint.Host, out var ip)
            ? [ip]
            : await resolve(ctx.DnsEndPoint.Host, ct).ConfigureAwait(false);
        var t1 = Stopwatch.GetTimestamp();
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, ctx.DnsEndPoint.Port, ct).ConfigureAwait(false);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
        if (rec is not null)
        {
            rec.Dns = Stopwatch.GetElapsedTime(t0, t1);
            rec.Connect = Stopwatch.GetElapsedTime(t1);
            if (ctx.InitialRequestMessage.RequestUri?.Scheme == Uri.UriSchemeHttps) TlsEventListener.Expect(ctx.DnsEndPoint.Host, rec);
        }
        return new NetworkStream(socket, ownsSocket: true);
    }

    async Task<ResponseBody> ReadBodyAsync(HttpResponseMessage response, long max, CancellationToken ct)
    {
        var contentType = response.Content.Headers.ContentType?.ToString();
        await using var raw = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var stream = ContentDecoding.Decode(raw, response.Content.Headers.ContentEncoding);
        var mem = new MemoryStream();
        FileStream? file = null;
        string? filePath = null;
        long total = 0;
        var truncated = false;
        var buffer = new byte[81920];
        try
        {
            while (true)
            {
                var n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
                if (n == 0) break;
                if (max > 0 && total + n > max)
                {
                    n = (int)(max - total);
                    truncated = true;
                }
                if (file is null && mem.Length + n > ResponseBody.SpoolThreshold)
                {
                    Directory.CreateDirectory(_tempDir);
                    filePath = Path.Combine(_tempDir, Guid.NewGuid().ToString("N") + ".body");
                    file = new FileStream(filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 81920, useAsync: true);
                    mem.Position = 0;
                    await mem.CopyToAsync(file, ct).ConfigureAwait(false);
                    mem = new MemoryStream();
                }
                if (file is not null) await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
                else mem.Write(buffer, 0, n);
                total += n;
                if (truncated) break;
            }
        }
        catch
        {
            if (file is not null)
            {
                await file.DisposeAsync().ConfigureAwait(false);
                File.Delete(filePath!);
            }
            throw;
        }
        if (file is not null) await file.DisposeAsync().ConfigureAwait(false);
        return new ResponseBody(file is null ? mem.ToArray() : null, filePath, total, contentType, truncated);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var inv in _invokers.Values) inv.Dispose();
            _invokers.Clear();
        }
    }
}
