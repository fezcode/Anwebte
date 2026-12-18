using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class MocksView : UserControl
{
    public MocksView() => InitializeComponent();

    MocksPageViewModel? Vm => DataContext as MocksPageViewModel;
    static MockRowViewModel? Row(object? sender) => (sender as Control)?.DataContext as MockRowViewModel;

    void AddClick(object? sender, RoutedEventArgs e) => Vm?.Add();
    async void StartClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r) await r.StartAsync(); }
    async void StopClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r) await r.StopAsync(); }
    async void RemoveClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r && Vm is { } vm) await vm.RemoveAsync(r); }
}
