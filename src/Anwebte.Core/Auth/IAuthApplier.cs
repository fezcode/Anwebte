namespace Anwebte.Core.Auth;

/// <summary>One auth scheme. Fields arrive with variables resolved and vault values filled in.</summary>
public interface IAuthApplier
{
    string Type { get; }
    void Apply(HttpRequestMessage message, IReadOnlyDictionary<string, string> fields);
}
