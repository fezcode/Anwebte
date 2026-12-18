using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class SettingsOverlay : UserControl
{
    public SettingsOverlay() => InitializeComponent();

    public event Action? Closed;

    SettingsViewModel? Vm => DataContext as SettingsViewModel;

    void SwatchClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is Swatch s) Vm?.SelectSwatch(s);
    }

    void ClearHistoryClick(object? sender, RoutedEventArgs e) { if (sender is Button b) ConfirmTwice.Click(b, () => Vm?.ClearHistory()); }
    void ClearRunsClick(object? sender, RoutedEventArgs e) { if (sender is Button b) ConfirmTwice.Click(b, () => Vm?.ClearRuns()); }
    void ClearCookiesClick(object? sender, RoutedEventArgs e) { if (sender is Button b) ConfirmTwice.Click(b, () => Vm?.ClearCookies()); }

    void DoneClick(object? sender, RoutedEventArgs e)
    {
        Vm?.Save();
        Closed?.Invoke();
    }

    void AddCertificateClick(object? sender, RoutedEventArgs e) => Vm?.AddCertificate();

    void RemoveCertificateClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is CertificateRowViewModel row) Vm?.RemoveCertificate(row);
    }

    void DimPressed(object? sender, PointerPressedEventArgs e) => DoneClick(sender, e);
}
