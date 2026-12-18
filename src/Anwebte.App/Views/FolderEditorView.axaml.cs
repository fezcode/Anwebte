using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class FolderEditorView : UserControl
{
    public FolderEditorView() => InitializeComponent();

    FolderEditorViewModel? Vm => DataContext as FolderEditorViewModel;

    void SaveClick(object? sender, RoutedEventArgs e) => Vm?.Save();

    void RemoveVariable(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is VariableRowViewModel row) Vm?.Variables.Remove(row);
    }
}
