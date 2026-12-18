using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class ConsoleView : UserControl
{
    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            // New sends scroll into view.
            if (DataContext is ConsoleViewModel vm)
                vm.Groups.CollectionChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => Scroll.ScrollToEnd());
        };
    }

    void ClearClick(object? sender, RoutedEventArgs e) => (DataContext as ConsoleViewModel)?.Clear();
    void CloseClick(object? sender, RoutedEventArgs e) { if (DataContext is ConsoleViewModel vm) vm.IsOpen = false; }
}
