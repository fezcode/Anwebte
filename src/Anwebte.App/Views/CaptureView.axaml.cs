using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class CaptureView : UserControl
{
    public CaptureView() => InitializeComponent();

    CapturePageViewModel? Vm => DataContext as CapturePageViewModel;

    async void StartClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.StartAsync(); }
    async void StopClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.StopAsync(); }
    void InstallClick(object? sender, RoutedEventArgs e) => Vm?.InstallRoot();
    void RemoveClick(object? sender, RoutedEventArgs e) => Vm?.RemoveRoot();
    void SaveClick(object? sender, RoutedEventArgs e) => Vm?.SaveSelected();
    void HistoryClick(object? sender, RoutedEventArgs e) => Vm?.AddSelectedToHistory();
    void ClearClick(object? sender, RoutedEventArgs e) => Vm?.Clear();
}
