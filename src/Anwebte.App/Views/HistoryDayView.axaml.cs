using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class HistoryDayView : UserControl
{
    public HistoryDayView() => InitializeComponent();

    void DeleteEntryClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HistoryRow row && DataContext is HistoryDayPageViewModel vm) vm.DeleteEntry(row);
    }

    void DeleteDayClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button b && DataContext is HistoryDayPageViewModel vm) ConfirmTwice.Click(b, vm.DeleteDay);
    }

    void SaveAsClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HistoryRow row && DataContext is HistoryDayPageViewModel vm)
        {
            try { vm.SaveAsRequest(row); }
            catch (InvalidOperationException) { }
        }
    }
}
