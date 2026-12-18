using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class CookieManagerView : UserControl
{
    public CookieManagerView() => InitializeComponent();

    CookieManagerViewModel? Vm => DataContext as CookieManagerViewModel;

    void DeleteClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CookieRowViewModel row) Vm?.Delete(row);
    }

    void AddClick(object? sender, RoutedEventArgs e)
    {
        Vm?.Add(NewName.Text ?? "", NewValue.Text ?? "");
        NewName.Text = "";
        NewValue.Text = "";
    }

    void ClearDomainClick(object? sender, RoutedEventArgs e) => Vm?.ClearDomain();
    void ClearAllClick(object? sender, RoutedEventArgs e) => Vm?.ClearAll();
}
