using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class RequestTabView : UserControl
{
    public RequestTabView()
    {
        InitializeComponent();
        UrlEditor.Submitted += (_, _) => Vm?.SendCommand.Execute(null);
    }

    RequestTabViewModel? Vm => DataContext as RequestTabViewModel;

    void ReloadClick(object? sender, RoutedEventArgs e) => Vm?.ReloadFromDisk();
    void KeepMineClick(object? sender, RoutedEventArgs e) => Vm?.KeepMine();
    void UndoCurlClick(object? sender, RoutedEventArgs e) => Vm?.UndoCurlPaste();
    void CancelClick(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void SaveClick(object? sender, RoutedEventArgs e) => Vm?.Save();

    public void FocusUrl() => UrlEditor.Focus();
}
