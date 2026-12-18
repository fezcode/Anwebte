using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class EnvironmentEditorView : UserControl
{
    public EnvironmentEditorView() => InitializeComponent();

    EnvironmentEditorViewModel? Vm => DataContext as EnvironmentEditorViewModel;

    void SaveClick(object? sender, RoutedEventArgs e) => Vm?.Save();
    void ResetClick(object? sender, RoutedEventArgs e) => Vm?.ResetCurrentToInitial();
    void UseClick(object? sender, RoutedEventArgs e) => Vm?.MakeActive();

    void RemoveClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is VariableRowViewModel row) Vm?.Remove(row);
    }

    async void DeleteClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not Window owner) return;
        if (await Dialogs.ConfirmAsync(owner, "Delete environment", $"Delete \"{vm.Name}\"? Its file and this computer's secrets for it are removed.", "Delete"))
        {
            vm.Delete();
        }
    }
}
