using Anwebte.Core.Http;

namespace Anwebte.Core.Auth;

public sealed class ApiKeyAuth : IAuthApplier
{
    public string Type => "apikey";

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        var key = f.GetValueOrDefault("key", "").Trim();
        if (key.Length == 0) return;
        var value = f.GetValueOrDefault("value", "");
        if (f.GetValueOrDefault("in", "header") == "query")
        {
            var uri = message.RequestUri!.OriginalString;
            var pair = RequestPreparer.Escape(key) + "=" + RequestPreparer.Escape(value);
            message.RequestUri = new Uri(uri + (uri.Contains('?') ? "&" : "?") + pair);
        }
        else if (!message.Headers.Contains(key))
        {
            message.Headers.TryAddWithoutValidation(key, value);
        }
    }
}
