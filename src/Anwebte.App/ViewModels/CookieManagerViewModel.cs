using System.Collections.ObjectModel;
using System.Globalization;
using System.Net;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed record CookieDomainRow(string Domain, int Count);

public sealed partial class CookieRowViewModel : ObservableObject
{
    readonly Action<CookieRowViewModel, string> _changed;

    public CookieRowViewModel(Cookie cookie, Action<CookieRowViewModel, string> changed)
    {
        Cookie = cookie;
        _value = cookie.Value;
        _changed = changed;
    }

    public Cookie Cookie { get; }
    public string Name => Cookie.Name;
    public string Path => Cookie.Path;
    public string Expires => Cookie.Expires == DateTime.MinValue ? "session" : Cookie.Expires.ToString("MMM d, yyyy HH:mm", CultureInfo.CurrentCulture);
    public bool Secure => Cookie.Secure;
    public bool HttpOnly => Cookie.HttpOnly;

    [ObservableProperty] string _value;

    partial void OnValueChanged(string? oldValue, string newValue)
    {
        if (oldValue is not null && oldValue != newValue) _changed(this, newValue);
    }
}

/// <summary>The workspace's cookie jar by domain: view, edit, add, delete, clear.</summary>
public sealed partial class CookieManagerViewModel : ObservableObject
{
    readonly WorkspaceSession _session;

    public CookieManagerViewModel(WorkspaceSession session)
    {
        _session = session;
        Reload();
    }

    public ObservableCollection<CookieDomainRow> Domains { get; } = new();
    public ObservableCollection<CookieRowViewModel> Cookies { get; } = new();

    [ObservableProperty] CookieDomainRow? _selectedDomain;

    partial void OnSelectedDomainChanged(CookieDomainRow? value) => LoadCookies();

    static string Bare(string domain) => domain.TrimStart('.');

    void Reload()
    {
        var selected = SelectedDomain?.Domain;
        Domains.Clear();
        foreach (var g in _session.Cookies.All().GroupBy(c => Bare(c.Domain)).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            Domains.Add(new CookieDomainRow(g.Key, g.Count()));
        SelectedDomain = Domains.FirstOrDefault(d => d.Domain == selected) ?? (selected is null ? null : Domains.FirstOrDefault());
        LoadCookies();
    }

    void LoadCookies()
    {
        Cookies.Clear();
        if (SelectedDomain is null) return;
        foreach (var c in _session.Cookies.All().Where(c => Bare(c.Domain) == SelectedDomain.Domain).OrderBy(c => c.Name))
            Cookies.Add(new CookieRowViewModel(c, Update));
    }

    Uri UriFor(string domain, string path = "/") => new($"https://{domain}{(path.StartsWith('/') ? path : "/" + path)}");

    void Update(CookieRowViewModel row, string value)
    {
        var c = row.Cookie;
        var attrs = $"; Path={c.Path}" + (c.Expires != DateTime.MinValue ? $"; Expires={c.Expires.ToUniversalTime():R}" : "") + (c.Secure ? "; Secure" : "") + (c.HttpOnly ? "; HttpOnly" : "");
        _session.Cookies.Store(UriFor(Bare(c.Domain), c.Path), [$"{c.Name}={value}{attrs}"]);
        _session.SaveCookies();
    }

    public void Add(string name, string value)
    {
        if (SelectedDomain is null || name.Trim().Length == 0) return;
        _session.Cookies.Store(UriFor(SelectedDomain.Domain), [$"{name.Trim()}={value}; Path=/"]);
        _session.SaveCookies();
        Reload();
    }

    public void Delete(CookieRowViewModel row)
    {
        _session.Cookies.Delete(Bare(row.Cookie.Domain), row.Name);
        _session.SaveCookies();
        Reload();
    }

    public void ClearDomain()
    {
        if (SelectedDomain is null) return;
        foreach (var c in _session.Cookies.All().Where(c => Bare(c.Domain) == SelectedDomain.Domain).ToList())
            _session.Cookies.Delete(Bare(c.Domain), c.Name);
        _session.SaveCookies();
        SelectedDomain = null;
        Reload();
    }

    public void ClearAll()
    {
        _session.Cookies.Clear();
        _session.SaveCookies();
        Reload();
    }
}
