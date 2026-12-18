using Anwebte.App.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        NewRequestMenu.Click += (_, _) => Vm?.SidebarVm.NewRequest();
        NewFolderMenu.Click += (_, _) => Vm?.SidebarVm.NewFolder();
        NewCollectionMenu.Click += (_, _) => Vm?.SidebarVm.NewCollection();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || Vm is null) return;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        if (ctrl && e.Key == Key.Enter && Vm.ActiveTab is { } send) { e.Handled = true; await send.SendCommand.ExecuteAsync(null); }
        else if (ctrl && e.Key == Key.S && Vm.ActiveTab is { } save) { e.Handled = true; save.Save(); }
        else if (ctrl && e.Key == Key.W && Vm.ActiveTab is { } close) { e.Handled = true; await EditorHost.CloseTab(close); }
        else if (ctrl && e.Key == Key.N) { e.Handled = true; Vm.SidebarVm.NewRequest(); }
        else if (ctrl && e.Key == Key.K) { e.Handled = true; SearchBox.Focus(); }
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
