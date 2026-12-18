using Anwebte.App.Theming;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

/// <summary>One window = one workspace.</summary>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    public MainWindowViewModel(WorkspaceSession session, ThemeManager themes)
    {
        Session = session;
        Themes = themes;
        Session.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceSession.Workspace)) OnPropertyChanged(nameof(Title));
        };
    }

    public WorkspaceSession Session { get; }
    public ThemeManager Themes { get; }

    public string WorkspaceName => Session.Workspace.Name;
    public string Title => $"{WorkspaceName} · ANWEBTE";
    public string WorkspacePath => Session.Workspace.Root;

    [ObservableProperty] object? _sidebar;
    [ObservableProperty] object? _editor;

    public void Dispose() => Session.Dispose();
}
