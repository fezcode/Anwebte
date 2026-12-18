using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class SchedulesView : UserControl
{
    public SchedulesView() => InitializeComponent();

    SchedulesPageViewModel? Vm => DataContext as SchedulesPageViewModel;
    static ScheduleRowViewModel? Row(object? sender) => (sender as Control)?.DataContext as ScheduleRowViewModel;

    void AddClick(object? sender, RoutedEventArgs e) => Vm?.Add();
    async void RunNowClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r && Vm is { } vm) await vm.RunNowAsync(r); }
    void ToggleClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r) Vm?.Toggle(r); }
    void RemoveClick(object? sender, RoutedEventArgs e) { if (Row(sender) is { } r) Vm?.Remove(r); }
}
