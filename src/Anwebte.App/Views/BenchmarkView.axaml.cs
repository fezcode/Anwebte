using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class BenchmarkView : UserControl
{
    public BenchmarkView() => InitializeComponent();

    async void RunClick(object? sender, RoutedEventArgs e) { if (DataContext is BenchmarkPageViewModel vm) await vm.RunCommand.ExecuteAsync(null); }
    void StopClick(object? sender, RoutedEventArgs e) => (DataContext as BenchmarkPageViewModel)?.Cancel();
}
