using System.Collections.ObjectModel;
using System.Globalization;
using Anwebte.Core.Model;
using Anwebte.Core.State;
using Anwebte.Mock;
using Anwebte.Mock.Capture;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>
/// The capture proxy: start it on a local port, point a browser or client at it, and keep what it records in history
/// or a collection. HTTPS is opened only with ANWEBTE's capture root installed, which only the buttons here do.
/// </summary>
public sealed partial class CapturePageViewModel : ObservableObject, IDisposable
{
    readonly WorkspaceSession _session;
    CaptureRoot? _root;

    public ObservableCollection<CapturedExchange> Exchanges { get; } = new();
    public IReadOnlyList<CollectionItem> Collections => _session.Store.Workspace.Collections;

    [ObservableProperty] string _port = "8899";
    [ObservableProperty] bool _decryptHttps;
    [ObservableProperty] bool _isRunning;
    [ObservableProperty] string _status = "Stopped";
    [ObservableProperty] string _message = "";
    [ObservableProperty] string _filter = "";
    [ObservableProperty] CapturedExchange? _selected;
    [ObservableProperty] CollectionItem? _saveTarget;
    [ObservableProperty] bool _rootInstalled;

    public CapturePageViewModel(WorkspaceSession session)
    {
        _session = session;
        SaveTarget = Collections.FirstOrDefault();
        if (session.Capture is { IsRunning: true } running) Attach(running);
        else Rebuild();
        RefreshRoot();
    }

    public string ProxyUrl => _session.Capture?.Url ?? $"http://127.0.0.1:{Port}";
    string RootDir => Path.Combine(_session.Paths.Root, "capture");
    CaptureRoot Root => _root ??= CaptureRoot.LoadOrCreate(RootDir, _session.Protector);

    void RefreshRoot()
    {
        // Looking costs nothing; the root is only made when the user asks to install it.
        RootInstalled = File.Exists(Path.Combine(RootDir, "capture-root.bin")) && OperatingSystem.IsWindows() && Root.IsInstalled();
    }

    bool Shown(CapturedExchange e) => Filter.Length == 0 || e.Url.Contains(Filter, StringComparison.OrdinalIgnoreCase);

    // The list always shows what the filter lets through, and Save / Add to history act only on that.
    partial void OnFilterChanged(string value) => Rebuild();

    void Rebuild()
    {
        Exchanges.Clear();
        foreach (var e in (_session.Capture?.Log.Snapshot() ?? []).Where(Shown)) Exchanges.Add(e);
        if (Selected is not null && !Exchanges.Contains(Selected)) Selected = null;
    }

    void Attach(CaptureProxy proxy)
    {
        Exchanges.Clear();
        foreach (var e in proxy.Log.Snapshot().Where(Shown)) Exchanges.Add(e);
        proxy.Log.Added += OnCaptured;
        IsRunning = true;
        Status = $"Recording on {proxy.Url}";
        OnPropertyChanged(nameof(ProxyUrl));
    }

    void OnCaptured(CapturedExchange e) => _session.Post(() =>
    {
        if (!Shown(e)) return;
        Exchanges.Add(e);
        while (Exchanges.Count > CaptureLog.Capacity) Exchanges.RemoveAt(0);
    });

    public async Task StartAsync()
    {
        if (IsRunning) return;
        if (!int.TryParse(Port, NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535) { Status = "The port is a number from 1 to 65535."; return; }
        var proxy = new CaptureProxy(new CaptureOptions(port, DecryptHttps ? Root : null));
        try
        {
            await proxy.StartAsync();
            _session.Capture = proxy;
            Attach(proxy);
            if (DecryptHttps && !RootInstalled) Message = "HTTPS is opened with ANWEBTE's capture root, which clients reject until it is installed.";
        }
        catch (MockException e)
        {
            await proxy.DisposeAsync();
            Status = e.Message;
        }
    }

    public async Task StopAsync()
    {
        if (_session.Capture is { } proxy)
        {
            proxy.Log.Added -= OnCaptured;
            _session.Capture = null;
            await proxy.DisposeAsync();
        }
        IsRunning = false;
        Status = "Stopped";
    }

    public void InstallRoot()
    {
        try { Root.Install(); }
        catch (System.Security.Cryptography.CryptographicException e) { Message = "The certificate was not installed: " + e.Message; }
        RefreshRoot();
    }

    public void RemoveRoot()
    {
        try { Root.Uninstall(); }
        catch (System.Security.Cryptography.CryptographicException e) { Message = "The certificate was not removed: " + e.Message; }
        RefreshRoot();
    }

    IReadOnlyList<CapturedExchange> Chosen() => Selected is { } one ? [one] : Exchanges.Where(Shown).ToList();

    /// <summary>Saves the selected exchange (or all shown) into the chosen collection, credentials moved to the vault.</summary>
    public void SaveSelected()
    {
        if (SaveTarget is null) { Message = "Choose a collection to save into."; return; }
        var report = CaptureImport.Save(Chosen(), SaveTarget, _session.Store);
        Message = report.Summary();
    }

    /// <summary>
    /// Adds the selected exchange (or all shown) to today's history. Captured traffic is new to the vault, so credentials
    /// are found by name: secret-named query values and body fields are replaced, and known vault values masked too.
    /// </summary>
    public void AddSelectedToHistory()
    {
        var mask = Core.Run.SecretMask.FromVault(_session.Vault);
        var n = 0;
        foreach (var e in Chosen().Where(e => !e.Tunnel))
        {
            var url = mask.Mask(Core.Interop.Credentials.RedactUrl(e.Url));
            var type = e.ResponseHeaders.FirstOrDefault(h => h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)).Value ?? "";
            var body = type.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) ? Core.Interop.Credentials.RedactForm(e.ResponseBody) : Core.Interop.Credentials.RedactJson(e.ResponseBody);
            var spec = new RequestSpec { Method = e.Method, Url = url };
            try { _session.History.Add(new HistoryEntry(e.At, e.Method, url, e.Status, e.Ms, e.ResponseBody.Length, e.Error, spec, mask.Mask(body))); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Message = "Could not add to history: " + ex.Message; return; }
            n++;
        }
        Message = $"Added {n} request{(n == 1 ? "" : "s")} to history.";
    }

    public void Clear()
    {
        _session.Capture?.Log.Clear();
        Exchanges.Clear();
    }

    public void Dispose()
    {
        if (_session.Capture is { } proxy) proxy.Log.Added -= OnCaptured;
    }
}
