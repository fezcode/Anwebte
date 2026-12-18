using Anwebte.Core.Http;

namespace Anwebte.Core.Auth;

/// <summary>Applies a request's effective auth. Filled in by the auth task; a no-op until then.</summary>
public static class AuthResolver
{
    public static void Apply(HttpRequestMessage message, RequestContext ctx, Func<string, string> resolve)
    {
    }
}
