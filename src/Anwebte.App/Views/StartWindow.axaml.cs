using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace Anwebte.App.Views;

public partial class StartWindow : Window
{
    public StartWindow()
    {
        InitializeComponent();
        TrafficLights.IsVisible = Services.WindowChrome.UseTrafficLights;
        CloseButton.IsVisible = !Services.WindowChrome.UseTrafficLights;
    }

    StartViewModel? Vm => DataContext as StartViewModel;

    void TitlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) BeginMoveDrag(e);
    }

    void CloseClick(object? sender, RoutedEventArgs e) => Close();

    async void OpenClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Open an ANWEBTE workspace", AllowMultiple = false });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path) Vm?.OpenFolder(path);
    }

    async void NewClick(object? sender, RoutedEventArgs e) => await NewWorkspaceFlow.RunAsync(this, (folder, name) => Vm?.Create(folder, name) == true);

    void RecentOpen(object? sender, TappedEventArgs e)
    {
        if (RecentList.SelectedItem is RecentWorkspace r) Vm?.OpenRecent(r);
    }

    void RecentKey(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RecentList.SelectedItem is RecentWorkspace r) Vm?.OpenRecent(r);
    }

    void ForgetClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is RecentWorkspace r) Vm?.Forget(r);
    }
}

/// <summary>Pick a folder, then name the workspace (defaults to the folder name).</summary>
public static class NewWorkspaceFlow
{
    public static async Task RunAsync(Window owner, Func<string, string, bool> create)
    {
        var folders = await owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Choose a folder for the workspace (often your API's repository)",
            AllowMultiple = false,
        });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is not { } folder) return;
        var name = await Dialogs.PromptAsync(owner, "New workspace", "Name", Path.GetFileName(folder.TrimEnd('\\', '/')), "Create");
        if (name is not null) create(folder, name);
    }
}
