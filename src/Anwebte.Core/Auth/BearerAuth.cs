namespace Anwebte.Core.Auth;

public sealed class BearerAuth : IAuthApplier
{
    public string Type => "bearer";

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        var token = f.GetValueOrDefault("token", "").Trim();
        if (token.Length > 0) message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
    }
}
