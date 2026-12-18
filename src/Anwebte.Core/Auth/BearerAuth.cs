namespace Anwebte.Core.Auth;

public sealed class BearerAuth : IAuthApplier
{
    public string Type => "bearer";
    public string Label => "Bearer token";
    public IReadOnlyList<AuthField> Fields { get; } = [new("token", "Token", AuthFieldKind.Secret)];

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        var token = f.GetValueOrDefault("token", "").Trim();
        if (token.Length > 0) message.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
    }
}
