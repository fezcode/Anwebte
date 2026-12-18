using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class WorkspaceEditorView : UserControl
{
    public WorkspaceEditorView() => InitializeComponent();

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    async void CloseTabClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is RequestTabViewModel tab) await CloseTab(tab);
    }

    async void TabPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton == MouseButton.Middle && (sender as Control)?.DataContext is RequestTabViewModel tab) await CloseTab(tab);
    }

    public async Task CloseTab(RequestTabViewModel tab)
    {
        if (Vm is null) return;
        if (tab.IsDirty && TopLevel.GetTopLevel(this) is Window owner)
        {
            var save = await Dialogs.ConfirmAsync(owner, "Unsaved changes", $"Save changes to \"{tab.Title}\" before closing?", "Save", destructive: false);
            if (save) tab.Save();
        }
        Vm.Close(tab);
    }

    void NewRequestClick(object? sender, RoutedEventArgs e) => Vm?.SidebarVm.NewRequest();

    void DismissErrorClick(object? sender, RoutedEventArgs e) => Vm?.DismissError();
}
