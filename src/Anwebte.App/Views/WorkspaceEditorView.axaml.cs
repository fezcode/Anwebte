using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class WorkspaceEditorView : UserControl
{
    MainWindowViewModel? _vm;

    public WorkspaceEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm is not null) _vm.PropertyChanged -= VmChanged;
            _vm = Vm;
            if (_vm is not null) _vm.PropertyChanged += VmChanged;
            if (_vm is not null) _vm.Console.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ConsoleViewModel.IsOpen)) LayoutConsole(); };
            LayoutSplit();
            LayoutConsole();
        };
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    void VmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SplitTab)) LayoutSplit();
    }

    /// <summary>Two equal panes while a split is open; the main pane takes the whole width otherwise.</summary>
    void LayoutSplit()
    {
        var split = Vm?.SplitTab is not null;
        var cols = EditorArea.ColumnDefinitions;
        cols[0].Width = new Avalonia.Controls.GridLength(1, Avalonia.Controls.GridUnitType.Star);
        cols[1].Width = split ? Avalonia.Controls.GridLength.Auto : new Avalonia.Controls.GridLength(0);
        cols[2].Width = split ? new Avalonia.Controls.GridLength(1, Avalonia.Controls.GridUnitType.Star) : new Avalonia.Controls.GridLength(0);
    }

    double _consoleHeight = 240;

    /// <summary>The console takes the bottom rows while open; its height is kept between openings.</summary>
    void LayoutConsole()
    {
        var row = EditorRows.RowDefinitions[4];
        if (row.Height.IsAbsolute && row.Height.Value > 0) _consoleHeight = row.Height.Value;
        row.Height = new Avalonia.Controls.GridLength(_vm?.Console.IsOpen == true ? _consoleHeight : 0);
    }

    void SplitRightClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is RequestTabViewModel tab) Vm?.SplitRight(tab);
    }

    void CloseSplitClick(object? sender, RoutedEventArgs e) => Vm?.CloseSplit();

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
