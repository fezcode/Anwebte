using System.Text;

namespace Anwebte.Core.Auth;

public sealed class BasicAuth : IAuthApplier
{
    public string Type => "basic";
    public string Label => "Basic auth";
    public IReadOnlyList<AuthField> Fields { get; } = [new("username", "Username", AuthFieldKind.Text), new("password", "Password", AuthFieldKind.Secret)];

    public void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> f)
    {
        var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{f.GetValueOrDefault("username", "")}:{f.GetValueOrDefault("password", "")}"));
        message.Headers.TryAddWithoutValidation("Authorization", "Basic " + token);
    }
}
