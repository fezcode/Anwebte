using System.Net;

namespace Anwebte.Core.Network;

/// <summary>Turns <see cref="ProxySettings"/> into the handler's proxy. Filled in by the proxy task; no proxy until then.</summary>
internal static class ProxyConfig
{
    public static void Apply(SocketsHttpHandler handler, ProxySettings settings, bool useProxy)
    {
        handler.UseProxy = false;
    }
}
