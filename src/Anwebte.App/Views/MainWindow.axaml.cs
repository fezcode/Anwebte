using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        (DataContext as IDisposable)?.Dispose();
    }

    void TitleBarPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && e.ClickCount == 1) BeginMoveDrag(e);
    }

    void TitleBarDoubleTapped(object? sender, TappedEventArgs e) => ToggleMaximize();

    void MinimizeClick(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    void MaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    void CloseClick(object? sender, RoutedEventArgs e) => Close();

    void ToggleMaximize() => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
}
