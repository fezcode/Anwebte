using Anwebte.App.Theming;
using Anwebte.App.Views;
using Anwebte.Core.Http;
using Anwebte.Core.State;
using Anwebte.Core.Storage;
using Avalonia.Controls;

namespace Anwebte.App.ViewModels;

/// <summary>One window per workspace; the start window when none is open.</summary>
public sealed class WindowManager
{
    readonly AppPaths _paths;
    readonly ISecretProtector _protector;
    readonly ThemeManager _themes;
    readonly Dictionary<string, MainWindow> _windows = new(StringComparer.OrdinalIgnoreCase);
    StartWindow? _start;

    public WindowManager(AppPaths paths, ISecretProtector protector, ThemeManager themes)
    {
        _paths = paths;
        _protector = protector;
        _themes = themes;
        Recent = new RecentStore(paths);
        AppSettings.Changed += s =>
        {
            var network = s.NetworkProfile(AppVault.Load(_paths, _protector));
            foreach (var w in _windows.Values)
                if (w.DataContext is MainWindowViewModel vm)
                {
                    vm.Session.Engine.SetDefaultTimeout(s.DefaultTimeoutMs);
                    vm.Session.Engine.Network = network;
                    vm.Session.PruneHistory(s.HistoryKeepDays);
                }
        };
    }

    public RecentStore Recent { get; }

    /// <summary>The start window while it is shown.</summary>
    public StartWindow? StartWindow => _start;
    public IReadOnlyCollection<MainWindow> Windows => _windows.Values;

    /// <summary>Opens the folder given on the command line, else the windows open at last exit, else the start window.</summary>
    public void Start(string[] args)
    {
        var opened = 0;
        foreach (var path in args.Where(a => !a.StartsWith('-')))
            if (OpenWorkspace(path) is not null) opened++;
        if (opened == 0)
            foreach (var path in Recent.Open.ToList())
                if (OpenWorkspace(path) is not null) opened++;
        if (opened == 0) ShowStart();
    }

    public MainWindow? OpenWorkspace(string path)
    {
        var full = Path.GetFullPath(path);
        if (_windows.TryGetValue(full, out var existing))
        {
            existing.Activate();
            return existing;
        }
        if (!WorkspaceStore.IsWorkspace(full)) return null;
        WorkspaceSession session;
        try { session = WorkspaceSession.Open(full, _paths, _protector); }
        catch (Exception e) when (e is InvalidOperationException or IOException or Piml.PimlException) { return null; }
        session.Engine.SetDefaultTimeout(AppSettings.Current.DefaultTimeoutMs);
        session.PruneHistory(AppSettings.Current.HistoryKeepDays);
        session.Engine.Network = AppSettings.Current.NetworkProfile(AppVault.Load(_paths, _protector));
        var vm = new MainWindowViewModel(session, _themes);
        var window = new MainWindow { DataContext = vm };
        window.WorkspaceManager = this;
        _windows[full] = window;
        Recent.Touch(full, session.Workspace.Name);
        Recent.SetOpen(full, true);
        window.Closed += (_, _) =>
        {
            _windows.Remove(full);
            // The last window closing is the app exiting: keep it so it reopens next time.
            if (_windows.Count > 0 || _start is not null) Recent.SetOpen(full, false);
        };
        window.Show();
        _start?.Close();
        _start = null;
        if (session.MissingSecrets().Count > 0) _ = MissingSecretsDialog.ShowAsync(window, new MissingSecretsViewModel(session));
        return window;
    }

    public void ShowStart()
    {
        if (_start is not null) { _start.Activate(); return; }
        _start = new StartWindow { DataContext = new StartViewModel(this, _paths, _protector) };
        _start.Closed += (_, _) => _start = null;
        _start.Show();
    }

    /// <summary>Creates a workspace in an empty or existing folder; an existing workspace is opened instead.</summary>
    public MainWindow? CreateWorkspace(string folder, string name)
    {
        if (!WorkspaceStore.IsWorkspace(folder)) WorkspaceFactory.CreateWithSample(folder, name, _protector, _paths);
        return OpenWorkspace(folder);
    }
}
