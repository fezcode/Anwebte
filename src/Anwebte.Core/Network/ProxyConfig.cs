using System.Net;
using System.Net.Sockets;

namespace Anwebte.Core.Network;

/// <summary>Turns <see cref="ProxySettings"/> into the handler's proxy.</summary>
public static class ProxyConfig
{
    internal static void Apply(SocketsHttpHandler handler, ProxySettings settings, bool useProxy)
    {
        if (!useProxy || settings.Mode == ProxyMode.None)
        {
            handler.UseProxy = false;
            return;
        }
        handler.UseProxy = true;
        handler.Proxy = settings.Mode switch
        {
            ProxyMode.System => HttpClient.DefaultProxy,
            ProxyMode.Environment => Routing(FromEnvironment(Environment.GetEnvironmentVariable)),
            _ => Routing(settings),
        };
    }

    static RoutingProxy Routing(ProxySettings s)
    {
        var http = Parse(s.HttpProxy);
        var https = Parse(s.HttpsProxy) ?? http;
        var proxy = new RoutingProxy(StripUser(http), StripUser(https), s.Bypass);
        if (!string.IsNullOrEmpty(s.Username)) proxy.Credentials = new NetworkCredential(s.Username, s.Password ?? "");
        else if ((https ?? http) is { UserInfo.Length: > 0 } withUser)
        {
            // curl accepts http://user:pass@proxy:port; so does ANWEBTE.
            var parts = withUser.UserInfo.Split(':', 2);
            proxy.Credentials = new NetworkCredential(Uri.UnescapeDataString(parts[0]), parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "");
        }
        return proxy;
    }

    static Uri? StripUser(Uri? u) => u is null || u.UserInfo.Length == 0 ? u : new UriBuilder(u) { UserName = "", Password = "" }.Uri;

    static Uri? Parse(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var u = url.Contains("://") ? url : "http://" + url;
        return Uri.TryCreate(u, UriKind.Absolute, out var uri) ? uri : throw new NetworkConfigException($"Proxy address is not valid: {url}");
    }

    /// <summary>HTTP_PROXY / HTTPS_PROXY / NO_PROXY (either case), as curl reads them.</summary>
    public static ProxySettings FromEnvironment(Func<string, string?> get)
    {
        string? Var(string name) => get(name) ?? get(name.ToLowerInvariant());
        return new ProxySettings(ProxyMode.Custom, Var("HTTP_PROXY"), Var("HTTPS_PROXY"), Var("NO_PROXY") ?? "");
    }

    sealed class RoutingProxy(Uri? http, Uri? https, string bypass) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => destination.Scheme == Uri.UriSchemeHttps ? https : http;
        public bool IsBypassed(Uri host) => GetProxy(host) is null || ProxyBypass.Matches(host, bypass);
    }
}

/// <summary>NO_PROXY-style rules: "*", host (and its subdomains), ".suffix", host:port, IPs, CIDR ranges, "&lt;local&gt;" for single-label names.</summary>
public static class ProxyBypass
{
    public static bool Matches(Uri uri, string patterns)
    {
        var host = uri.Host.Trim('[', ']').ToLowerInvariant();
        foreach (var raw in patterns.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var p = raw.ToLowerInvariant();
            if (p == "*") return true;
            if (p == "<local>")
            {
                if (!host.Contains('.') && !IPAddress.TryParse(host, out _)) return true;
                continue;
            }
            if (p.Contains('/') && IPAddress.TryParse(host, out var ip) && InCidr(ip, p)) return true;
            var port = -1;
            var colon = p.LastIndexOf(':');
            if (colon > 0 && !p.Contains("::") && int.TryParse(p[(colon + 1)..], out var pp))
            {
                port = pp;
                p = p[..colon];
            }
            if (port >= 0 && port != uri.Port) continue;
            p = p.TrimStart('*').TrimStart('.');
            if (host == p || host.EndsWith("." + p, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    static bool InCidr(IPAddress ip, string cidr)
    {
        var parts = cidr.Split('/');
        if (!IPAddress.TryParse(parts[0], out var net) || !int.TryParse(parts[1], out var bits) || net.AddressFamily != ip.AddressFamily) return false;
        var a = ip.GetAddressBytes();
        var b = net.GetAddressBytes();
        for (var i = 0; i < a.Length && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (byte)(0xFF << (8 - bits));
            if ((a[i] & mask) != (b[i] & mask)) return false;
        }
        return true;
    }
}
