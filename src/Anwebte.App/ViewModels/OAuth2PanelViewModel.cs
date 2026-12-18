using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Auth;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record OAuth2TokenRow(string Name, OAuth2Token Token)
{
    public string ExpiresText => Token.ExpiresAt is { } e
        ? (e > DateTimeOffset.UtcNow ? "expires " + e.LocalDateTime.ToString("MMM d, HH:mm", CultureInfo.CurrentCulture) : "expired")
        : "no expiry";
    public bool HasRefresh => Token.RefreshToken is { Length: > 0 };
}

/// <summary>Get, list and delete OAuth 2 tokens for one auth owner. Tokens live in the vault only.</summary>
public sealed partial class OAuth2PanelViewModel : ObservableObject
{
    readonly WorkspaceSession _session;
    readonly Func<string> _owner;
    readonly Func<IReadOnlyDictionary<string, string>> _fields;

    public OAuth2PanelViewModel(WorkspaceSession session, Func<string> owner, Func<IReadOnlyDictionary<string, string>> fields)
    {
        _session = session;
        _owner = owner;
        _fields = fields;
        Refresh();
    }

    public ObservableCollection<OAuth2TokenRow> Tokens { get; } = new();

    [ObservableProperty] string _status = "";
    [ObservableProperty] bool _busy;

    OAuth2TokenStore Store => new(_session.Vault);

    public void Refresh()
    {
        Tokens.Clear();
        foreach (var (name, token) in Store.All(_owner())) Tokens.Add(new OAuth2TokenRow(name, token));
    }

    /// <summary>Runs the configured grant; browser grants call <paramref name="openBrowser"/> with the authorization URL.</summary>
    public async Task GetNewTokenAsync(Func<Uri, Task> openBrowser)
    {
        if (Busy) return;
        var f = _fields();
        Busy = true;
        Core.Auth.OAuth2Flows.Sender send = (req, ct) => _session.Engine.SendRawAsync(req, ct);
        Status = f.GetValueOrDefault("grant") is "authorization_code" or "implicit" ? "Waiting for the browser sign-in…" : "Requesting a token…";
        try
        {
            var token = f.GetValueOrDefault("grant") switch
            {
                "client_credentials" => await OAuth2Flows.ClientCredentialsAsync(f, default, send),
                "password" => await OAuth2Flows.PasswordAsync(f, default, send),
                "implicit" => await OAuth2Flows.ImplicitAsync(f, openBrowser, TimeSpan.FromMinutes(5), default),
                _ => await OAuth2Flows.AuthorizationCodeAsync(f, openBrowser, TimeSpan.FromMinutes(5), default, send),
            };
            var name = f.GetValueOrDefault("token_name") is { Length: > 0 } n ? n : "default";
            Store.Save(_owner(), name, token);
            Status = $"Got a token \"{name}\"; requests use it from now on.";
        }
        catch (Exception e)
        {
            // Busy port, no browser, a timeout, an unreadable answer: shown here, never thrown into the UI.
            Status = e is AuthException ? e.Message : $"Could not get a token: {e.Message}";
        }
        finally
        {
            Busy = false;
            Refresh();
        }
    }

    public void Delete(OAuth2TokenRow row)
    {
        Store.Delete(_owner(), row.Name);
        Refresh();
    }
}
