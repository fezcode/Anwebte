using System.Collections.ObjectModel;
using Anwebte.Core.State;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Anwebte.App.ViewModels;

public sealed partial class StartViewModel : ObservableObject
{
    readonly WindowManager _manager;

    public StartViewModel(WindowManager manager, AppPaths paths, ISecretProtector protector)
    {
        _manager = manager;
        foreach (var r in manager.Recent.Items) Recent.Add(r);
    }

    public ObservableCollection<RecentWorkspace> Recent { get; } = new();
    public bool HasRecent => Recent.Count > 0;

    [ObservableProperty] string _message = "";

    public bool OpenFolder(string path)
    {
        if (_manager.OpenWorkspace(path) is not null) return true;
        Message = $"{path} is not an ANWEBTE workspace. Use New workspace to make one there.";
        return false;
    }

    public bool Create(string folder, string name) => _manager.CreateWorkspace(folder, name) is not null;

    public void OpenRecent(RecentWorkspace r)
    {
        if (!OpenFolder(r.Path)) Message = $"{r.Path} is no longer an ANWEBTE workspace.";
    }

    public void Forget(RecentWorkspace r)
    {
        _manager.Recent.Forget(r.Path);
        Recent.Remove(r);
        OnPropertyChanged(nameof(HasRecent));
    }
}
