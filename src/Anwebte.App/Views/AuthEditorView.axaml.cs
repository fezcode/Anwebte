using System.Diagnostics;
using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class AuthEditorView : UserControl
{
    public AuthEditorView() => InitializeComponent();

    async void GetTokenClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is OAuth2PanelViewModel panel)
            await panel.GetNewTokenAsync(uri =>
            {
                // The system browser does the sign-in; ANWEBTE waits on 127.0.0.1 for the redirect.
                // Only http(s) URLs reach here (checked in the flow).
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return Task.CompletedTask;
            });
    }

    void DeleteTokenClick(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is OAuth2TokenRow row && (DataContext as AuthEditorViewModel)?.OAuth2 is { } panel) panel.Delete(row);
    }
}
