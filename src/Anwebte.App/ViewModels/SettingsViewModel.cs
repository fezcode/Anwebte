using System.Globalization;
using System.Collections.ObjectModel;
using Anwebte.App.Theming;
using Anwebte.Core.Network;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Piml;

namespace Anwebte.App.ViewModels;

public sealed record Swatch(string Name, Color Color)
{
    public IBrush Brush => new SolidColorBrush(Color);
}

/// <summary>App-wide preferences in %APPDATA%\fezcode\Anwebte\settings.piml.</summary>
public sealed class AppSettings
{
    public string ThemeId { get; set; } = "olive";
    public AppearanceMode Mode { get; set; } = AppearanceMode.System;
    public Color? Accent { get; set; }
    public double Glass { get; set; } = 1;
    public int DefaultTimeoutMs { get; set; } = 30000;
    public bool ResponseBeside { get; set; }
    /// <summary>History older than this many days (counting today) is removed; 0 keeps it all.</summary>
    public int HistoryKeepDays { get; set; }
    public ProxyMode ProxyMode { get; set; } = ProxyMode.System;
    public string HttpProxy { get; set; } = "";
    public string HttpsProxy { get; set; } = "";
    public string ProxyBypass { get; set; } = "";
    public string ProxyUser { get; set; } = "";
    public string CaBundle { get; set; } = "";
    public List<(string Host, string Pfx, string Crt, string Key)> Certificates { get; set; } = new();

    /// <summary>The engine's network profile, with secrets from the app vault.</summary>
    public NetworkProfile NetworkProfile(SecretVault appVault) => new(
        Certificates.Select(c => new ClientCertificate(c.Host, NullIfEmpty(c.Pfx), NullIfEmpty(c.Crt), NullIfEmpty(c.Key),
            appVault.Get(AppVault.CertificatePassphraseKey(c.Host)))).ToList(),
        NullIfEmpty(CaBundle),
        new ProxySettings(ProxyMode, NullIfEmpty(HttpProxy), NullIfEmpty(HttpsProxy), ProxyBypass, NullIfEmpty(ProxyUser),
            ProxyUser.Length > 0 ? appVault.Get(AppVault.ProxyPasswordKey) : null));

    static string? NullIfEmpty(string s) => s.Trim().Length == 0 ? null : s.Trim();

    public static AppSettings Load(AppPaths paths)
    {
        var s = new AppSettings();
        if (!File.Exists(paths.Settings)) return s;
        try
        {
            var root = Piml.Piml.Parse(File.ReadAllText(paths.Settings));
            s.ThemeId = PimlMap.Str(root, "theme") ?? s.ThemeId;
            if (Enum.TryParse<AppearanceMode>(PimlMap.Str(root, "appearance"), true, out var mode)) s.Mode = mode;
            if (PimlMap.Str(root, "accent") is { Length: > 0 } a && Color.TryParse(a.StartsWith('#') ? a : "#" + a, out var c)) s.Accent = c;
            if (root.TryGetValue("glass", out var g)) s.Glass = g switch { PimlFloat f => f.Value, PimlInteger i => i.Value, _ => 1 };
            s.DefaultTimeoutMs = (int)(PimlMap.Long(root, "default_timeout_ms") ?? 30000);
            s.ResponseBeside = PimlMap.Bool(root, "response_beside", false);
            s.HistoryKeepDays = (int)Math.Max(0, PimlMap.Long(root, "history_keep_days") ?? 0);
            if (PimlMap.Obj(root, "proxy") is { } proxy)
            {
                if (Enum.TryParse<ProxyMode>(PimlMap.Str(proxy, "mode"), true, out var pm)) s.ProxyMode = pm;
                s.HttpProxy = PimlMap.Str(proxy, "http") ?? "";
                s.HttpsProxy = PimlMap.Str(proxy, "https") ?? "";
                s.ProxyBypass = PimlMap.Str(proxy, "bypass") ?? "";
                s.ProxyUser = PimlMap.Str(proxy, "username") ?? "";
            }
            s.CaBundle = PimlMap.Str(root, "ca_bundle") ?? "";
            s.Certificates = PimlMap.Items(root, "certificates").Select(o => (PimlMap.Str(o, "host") ?? "", PimlMap.Str(o, "pfx") ?? "",
                PimlMap.Str(o, "crt") ?? "", PimlMap.Str(o, "key") ?? "")).ToList();
        }
        catch (PimlException) { }
        return s;
    }

    public void Save(AppPaths paths)
    {
        var root = new PimlObject
        {
            { "theme", new PimlString(ThemeId) },
            { "appearance", new PimlString(Mode.ToString().ToLowerInvariant()) },
            { "glass", Math.Round(Glass, 3) },
            { "default_timeout_ms", DefaultTimeoutMs },
            { "response_beside", ResponseBeside },
            { "history_keep_days", HistoryKeepDays },
        };
        if (Accent is { } a) root.Add("accent", new PimlString(a.ToString()));
        var proxy = new PimlObject { { "mode", new PimlString(ProxyMode.ToString().ToLowerInvariant()) } };
        foreach (var (k, v) in new[] { ("http", HttpProxy), ("https", HttpsProxy), ("bypass", ProxyBypass), ("username", ProxyUser) })
            if (v.Length > 0) proxy.Add(k, new PimlString(v));
        root.Add("proxy", proxy);
        if (CaBundle.Length > 0) root.Add("ca_bundle", new PimlString(CaBundle));
        if (Certificates.Count > 0)
        {
            var arr = new PimlArray();
            foreach (var (host, pfx, crt, key) in Certificates)
            {
                var o = new PimlObject { { "host", new PimlString(host) } };
                if (pfx.Length > 0) o.Add("pfx", new PimlString(pfx));
                if (crt.Length > 0) o.Add("crt", new PimlString(crt));
                if (key.Length > 0) o.Add("key", new PimlString(key));
                arr.Add(o);
            }
            root.Add("certificates", arr);
        }
        AtomicFile.WriteAllText(paths.Settings, Piml.Piml.Write(root));
    }

    public void ApplyTo(ThemeManager themes)
    {
        themes.ThemeId = ThemeId;
        themes.Mode = Mode;
        themes.AccentOverride = Accent;
        themes.Glass = Glass;
    }

    public static AppSettings From(ThemeManager themes, AppSettings? previous = null) => new()
    {
        ThemeId = themes.ThemeId, Mode = themes.Mode, Accent = themes.AccentOverride, Glass = themes.Glass,
        DefaultTimeoutMs = previous?.DefaultTimeoutMs ?? 30000, ResponseBeside = previous?.ResponseBeside ?? false,
        HistoryKeepDays = previous?.HistoryKeepDays ?? 0,
        ProxyMode = previous?.ProxyMode ?? ProxyMode.System, HttpProxy = previous?.HttpProxy ?? "", HttpsProxy = previous?.HttpsProxy ?? "",
        ProxyBypass = previous?.ProxyBypass ?? "", ProxyUser = previous?.ProxyUser ?? "", CaBundle = previous?.CaBundle ?? "",
        Certificates = previous?.Certificates.ToList() ?? [],
    };

    /// <summary>Raised after settings are saved, for open windows to pick up layout and timeout changes.</summary>
    public static event Action<AppSettings>? Changed;

    /// <summary>The settings in effect for this process.</summary>
    public static AppSettings Current { get; set; } = new();

    public static void RaiseChanged(AppSettings s)
    {
        Current = s;
        Changed?.Invoke(s);
    }
}

/// <summary>The settings overlay, WHDM style: theme, appearance, app color swatches, glass, request defaults.</summary>
public sealed partial class CertificateRowViewModel : ObservableObject
{
    [ObservableProperty] string _host = "";
    [ObservableProperty] string _pfx = "";
    [ObservableProperty] string _crt = "";
    [ObservableProperty] string _key = "";
    [ObservableProperty] string _passphrase = "";
}

public sealed partial class SettingsViewModel : ObservableObject
{
    readonly ThemeManager _themes;
    readonly AppPaths _paths;
    readonly AppSettings _settings;
    readonly SecretVault _appVault;
    bool _loading;

    public SettingsViewModel(ThemeManager themes, AppPaths paths) : this(themes, paths, OperatingSystem.IsWindows() ? new DpapiProtector() : throw new PlatformNotSupportedException()) { }

    public SettingsViewModel(ThemeManager themes, AppPaths paths, ISecretProtector protector)
    {
        _themes = themes;
        _paths = paths;
        _settings = AppSettings.Load(paths);
        _appVault = AppVault.Load(paths, protector);
        ProxyMode = _settings.ProxyMode;
        HttpProxy = _settings.HttpProxy;
        HttpsProxy = _settings.HttpsProxy;
        ProxyBypass = _settings.ProxyBypass;
        ProxyUser = _settings.ProxyUser;
        ProxyPassword = _appVault.Get(AppVault.ProxyPasswordKey) ?? "";
        CaBundle = _settings.CaBundle;
        foreach (var (host, pfx, crt, key) in _settings.Certificates)
            Certificates.Add(new CertificateRowViewModel { Host = host, Pfx = pfx, Crt = crt, Key = key, Passphrase = _appVault.Get(AppVault.CertificatePassphraseKey(host)) ?? "" });
        _loading = true;
        SelectedTheme = themes.Themes.FirstOrDefault(t => t.Id == themes.ThemeId) ?? ThemeFile.Olive;
        SelectedMode = themes.Mode;
        GlassPercent = Math.Round(themes.Glass * 30);
        CustomAccent = themes.AccentOverride?.ToString() ?? "";
        DefaultTimeoutMs = _settings.DefaultTimeoutMs.ToString(CultureInfo.InvariantCulture);
        HistoryKeep = Math.Max(0, Array.IndexOf(KeepDays, _settings.HistoryKeepDays));
        ResponseBeside = _settings.ResponseBeside;
        _loading = false;
    }

    public IReadOnlyList<ThemeFile> Themes => _themes.Themes;
    public static IReadOnlyList<AppearanceMode> Modes { get; } = Enum.GetValues<AppearanceMode>();

    /// <summary>WHDM's app colors.</summary>
    public IReadOnlyList<Swatch> Swatches { get; } =
    [
        new("Yellow", Color.Parse("#F2C230")), new("Orange", Color.Parse("#F08A3C")), new("Red", Color.Parse("#E5544B")),
        new("Green", Color.Parse("#6CC98A")), new("Blue", Color.Parse("#4DB3E0")), new("Purple", Color.Parse("#A98BF0")),
    ];

    [ObservableProperty] ThemeFile? _selectedTheme;
    [ObservableProperty] AppearanceMode _selectedMode;
    [ObservableProperty] double _glassPercent;
    [ObservableProperty] string _customAccent = "";
    [ObservableProperty] string _defaultTimeoutMs = "30000";
    [ObservableProperty] bool _responseBeside;
    [ObservableProperty] int _section;
    [ObservableProperty] ProxyMode _proxyMode = ProxyMode.System;
    [ObservableProperty] string _httpProxy = "";
    [ObservableProperty] string _httpsProxy = "";
    [ObservableProperty] string _proxyBypass = "";
    [ObservableProperty] string _proxyUser = "";
    [ObservableProperty] string _proxyPassword = "";
    [ObservableProperty] string _caBundle = "";

    public static IReadOnlyList<ProxyMode> ProxyModes { get; } = Enum.GetValues<ProxyMode>();
    public ObservableCollection<CertificateRowViewModel> Certificates { get; } = new();
    public bool IsCustomProxy => ProxyMode == ProxyMode.Custom;

    partial void OnProxyModeChanged(ProxyMode value) => OnPropertyChanged(nameof(IsCustomProxy));

    public CertificateRowViewModel AddCertificate()
    {
        var row = new CertificateRowViewModel();
        Certificates.Add(row);
        return row;
    }

    public void RemoveCertificate(CertificateRowViewModel row) => Certificates.Remove(row);

    public string GlassText => $"{GlassPercent:0}%";

    partial void OnSelectedThemeChanged(ThemeFile? value)
    {
        if (value is null) return;
        _themes.ThemeId = value.Id;
        // A theme brings its own signal color; picking one clears an accent override.
        if (!_loading) { _themes.AccentOverride = null; CustomAccent = ""; }
        Apply();
    }

    partial void OnSelectedModeChanged(AppearanceMode value)
    {
        _themes.Mode = value;
        Apply();
    }

    partial void OnGlassPercentChanged(double value)
    {
        _themes.Glass = Math.Clamp(value, 0, 60) / 30.0;
        OnPropertyChanged(nameof(GlassText));
        Apply();
    }

    partial void OnCustomAccentChanged(string value)
    {
        if (_loading) return;
        var v = value.Trim();
        if (v.Length == 0) { _themes.AccentOverride = null; Apply(); return; }
        if (Color.TryParse(v.StartsWith('#') ? v : "#" + v, out var c)) { _themes.AccentOverride = c; Apply(); }
    }

    public void SelectSwatch(Swatch swatch)
    {
        _themes.AccentOverride = swatch.Color;
        _loading = true;
        CustomAccent = swatch.Color.ToString();
        _loading = false;
        Apply();
    }

    void Apply()
    {
        if (Application.Current is { } app) _themes.Apply(app);
    }

    public void Save()
    {
        var s = AppSettings.From(_themes, _settings);
        s.DefaultTimeoutMs = int.TryParse(DefaultTimeoutMs, out var t) && t >= 0 ? t : 30000;
        s.ResponseBeside = ResponseBeside;
        s.HistoryKeepDays = KeepDays[Math.Clamp(HistoryKeep, 0, KeepDays.Length - 1)];
        s.ProxyMode = ProxyMode;
        s.HttpProxy = HttpProxy.Trim();
        s.HttpsProxy = HttpsProxy.Trim();
        s.ProxyBypass = ProxyBypass.Trim();
        s.ProxyUser = ProxyUser.Trim();
        s.CaBundle = CaBundle.Trim();
        s.Certificates = Certificates.Where(c => c.Host.Trim().Length > 0).Select(c => (c.Host.Trim(), c.Pfx.Trim(), c.Crt.Trim(), c.Key.Trim())).ToList();
        _appVault.Set(AppVault.ProxyPasswordKey, ProxyPassword.Length > 0 ? ProxyPassword : null);
        _appVault.RemovePrefix("cert/");
        foreach (var c in Certificates.Where(c => c.Host.Trim().Length > 0 && c.Passphrase.Length > 0))
            _appVault.Set(AppVault.CertificatePassphraseKey(c.Host.Trim()), c.Passphrase);
        _appVault.Save();
        s.Save(_paths);
        Session?.PruneHistory(s.HistoryKeepDays);
        AppSettings.RaiseChanged(s);
    }

    // ---- Data: what this workspace keeps on this computer ----

    /// <summary>The workspace whose history, runs and cookies the Data section clears (null when none is open).</summary>
    public WorkspaceSession? Session { get; set; }
    public bool HasSession => Session is not null;

    static readonly int[] KeepDays = [0, 90, 30, 7];
    public IReadOnlyList<string> HistoryKeepChoices { get; } = ["Forever", "90 days", "30 days", "7 days"];
    [ObservableProperty] int _historyKeep;
    [ObservableProperty] string _dataMessage = "";

    public void ClearHistory()
    {
        if (Session is null) return;
        Session.ClearHistory();
        DataMessage = "History cleared.";
    }

    public void ClearRuns()
    {
        if (Session is null) return;
        Session.ClearRuns();
        DataMessage = "Saved runs cleared.";
    }

    public void ClearCookies()
    {
        if (Session is null) return;
        Session.ClearCookies();
        DataMessage = "Cookies cleared.";
    }
}

public sealed class SectionConverter : Avalonia.Data.Converters.IValueConverter
{
    public static readonly SectionConverter Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is int i && int.TryParse(parameter as string, out var p) && i == p;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
