using Avalonia.Platform.Storage;
using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        AskUnsaved = unsaved => Dialogs.ChooseAsync(this, "Unsaved changes",
            $"These have unsaved changes:\n\n{string.Join("\n", unsaved.Take(12))}{(unsaved.Count > 12 ? "\n…" : "")}\n\nSave them before closing?",
            "Save all", "Discard", "Cancel");
        NewRequestMenu.Click += (_, _) => Vm?.SidebarVm.NewRequest();
        NewFolderMenu.Click += (_, _) => Vm?.SidebarVm.NewFolder();
        NewCollectionMenu.Click += (_, _) => Vm?.SidebarVm.NewCollection();
        NewEnvironmentMenu.Click += (_, _) => Vm?.NewEnvironment();
        SettingsLayer.Closed += () => SettingsLayer.IsVisible = false;
        PropertyChanged += (_, e) =>
        {
            if (e.Property == WindowStateProperty)
                MaximizeGlyph.Kind = WindowState == WindowState.Maximized ? Controls.IconKind.SquareMultiple : Controls.IconKind.Maximize;
        };
        DataContextChanged += (_, _) =>
        {
            if (_watched is not null) _watched.PropertyChanged -= ViewModelChanged;
            _watched = Vm;
            if (_watched is not null) _watched.PropertyChanged += ViewModelChanged;
            SyncEnvPicker();
        };
        Opened += (_, _) => SyncEnvPicker();
        TrafficLights.IsVisible = Services.WindowChrome.UseTrafficLights;
        WindowButtons.IsVisible = !Services.WindowChrome.UseTrafficLights;
        // The sidebar may not grow past the point where the title bar loses its middle (toolbar, picker, search, buttons).
        SizeChanged += (_, e) => Root.ColumnDefinitions[0].MaxWidth = Math.Clamp(e.NewSize.Width - 500, Root.ColumnDefinitions[0].MinWidth, 480);
    }

    // The environment picker is kept in step by hand: a two-way binding lost its selection while the window was being
    // built (with tabs restored, the picker came up blank though an environment was active).
    MainWindowViewModel? _watched;
    bool _syncingPicker;

    void ViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainWindowViewModel.ActiveChoice) or nameof(MainWindowViewModel.EnvironmentChoices))
            Avalonia.Threading.Dispatcher.UIThread.Post(SyncEnvPicker);
    }

    void SyncEnvPicker()
    {
        if (Vm is not { } vm) return;
        _syncingPicker = true;
        try { EnvPicker.SelectedItem = vm.ActiveChoice; }
        finally { _syncingPicker = false; }
    }

    void EnvPickerChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingPicker || Vm is not { } vm) return;
        if (EnvPicker.SelectedItem is MainWindowViewModel.EnvironmentChoice choice) vm.ActiveChoice = choice;
        // A selection lost to a list change is put back.
        else Avalonia.Threading.Dispatcher.UIThread.Post(SyncEnvPicker);
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

    /// <summary>
    /// Fits the title bar to its width. The window buttons dock first and always keep their room. The middle holds the
    /// environment picker (190) and the search box (220); when it is short they narrow, the picker down to its icon (52),
    /// the search box down to 90; when even that does not fit, the send/stop/run/folder icons step aside (More and
    /// New stay, and so do the shortcuts).
    /// </summary>
    void TitleDockSized(object? sender, SizeChangedEventArgs e) => FitTitleBar(e.NewSize.Width);

    void FitTitleBar(double width)
    {
        const double gaps = 24, picker = 190, search = 220, pickerMin = 52, searchMin = 90;
        CaptionButtons.Measure(Size.Infinity);
        ToolbarIcons.IsVisible = true;
        Toolbar.Measure(Size.Infinity);
        var room = width - CaptionButtons.DesiredSize.Width - Toolbar.DesiredSize.Width - gaps;
        if (room < pickerMin + searchMin)
        {
            ToolbarIcons.IsVisible = false;
            Toolbar.Measure(Size.Infinity);
            room = width - CaptionButtons.DesiredSize.Width - Toolbar.DesiredSize.Width - gaps;
        }
        room = Math.Max(0, room);
        double p = picker, q = search;
        if (room < picker + search)
        {
            // Share the room, letting the picker give up its text before the search box gives up width.
            q = Math.Max(searchMin, Math.Min(search, room * 0.54));
            p = Math.Max(pickerMin, Math.Min(picker, room - q));
        }
        EnvPicker.Width = p;
        SearchBox.Width = q;
    }

    /// <summary>Set by the window manager; opens and creates other workspaces.</summary>
    public WindowManager? WorkspaceManager { get; set; }

    async void OpenWorkspaceClick(object? sender, RoutedEventArgs e)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = "Open an ANWEBTE workspace" });
        if (folders.FirstOrDefault()?.TryGetLocalPath() is { } path && WorkspaceManager?.OpenWorkspace(path) is null)
            await Dialogs.ConfirmAsync(this, "Not a workspace", $"{path} has no anwebte.piml. Use New workspace to make one there.", "OK", destructive: false);
    }

    void ConsoleClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) vm.Console.IsOpen = !vm.Console.IsOpen; }

    async void ImportWsdlUrlClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var url = await Dialogs.PromptAsync(this, "Import WSDL from a URL", "WSDL address", "https://", "Import");
        if (url is not null) await Vm.ImportWsdlFromUrlAsync(url);
    }

    async void ImportClick(object? sender, RoutedEventArgs e) => await ImportAsync();

    void MocksClick(object? sender, RoutedEventArgs e) => Vm?.OpenMocks();
    void FlowsClick(object? sender, RoutedEventArgs e) => Vm?.OpenFlows();
    async void SendClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.SendActiveAsync(); }
    void StopClick(object? sender, RoutedEventArgs e) => Vm?.StopActive();
    void RunClick(object? sender, RoutedEventArgs e) => Vm?.RunActiveCollection();
    void FolderClick(object? sender, RoutedEventArgs e) => Vm?.OpenWorkspaceFolder();
    void DataFolderClick(object? sender, RoutedEventArgs e) => Vm?.OpenDataFolder();
    void SchedulesClick(object? sender, RoutedEventArgs e) => Vm?.OpenSchedules();
    void CaptureClick(object? sender, RoutedEventArgs e) => Vm?.OpenCapture();

    async void ImportBrunoClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Import a Bruno collection (the folder with bruno.json)" });
        await Vm.ImportFilesAsync(folders.Select(f => f.TryGetLocalPath()).Where(p => p is not null)!);
    }

    async Task ImportAsync()
    {
        if (Vm is null) return;
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import Postman, OpenAPI or Swagger, HAR, Insomnia, WSDL or .proto files",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Supported files") { Patterns = ["*.json", "*.yaml", "*.yml", "*.har", "*.wsdl", "*.xml", "*.proto"] }, FilePickerFileTypes.All],
        });
        await Vm.ImportFilesAsync(files.Select(f => f.TryGetLocalPath()).Where(p => p is not null)!);
    }

    async void NewWorkspaceClick(object? sender, RoutedEventArgs e) =>
        await NewWorkspaceFlow.RunAsync(this, (folder, name) => WorkspaceManager?.CreateWorkspace(folder, name) is not null);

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
        else if (ctrl && e.Key == Key.OemComma) { e.Handled = true; OpenSettings(); }
        else if (ctrl && e.Key == Key.O) { e.Handled = true; await ImportAsync(); }
        else if (ctrl && e.Key == Key.OemTilde) { e.Handled = true; Vm.Console.IsOpen = !Vm.Console.IsOpen; }
        else if (e.Key == Key.Escape && SettingsLayer.IsVisible) { e.Handled = true; SettingsLayer.IsVisible = false; }
    }

    bool _closeConfirmed;

    /// <summary>Asks what to do with unsaved items: 0 save all, 1 discard, 2 stay. Replaceable for tests.</summary>
    public Func<IReadOnlyList<string>, Task<int>> AskUnsaved { get; set; }

    /// <summary>Asks before closing with unsaved tabs or pages: save all, discard, or stay.</summary>
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed || Vm is null) return;
        var unsaved = Vm.UnsavedItems();
        if (unsaved.Count == 0) return;
        e.Cancel = true;
        var choice = await AskUnsaved(unsaved);
        if (choice == 0 && !Vm.SaveAll()) return;
        if (choice is 0 or 1)
        {
            _closeConfirmed = true;
            Close();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        (DataContext as IDisposable)?.Dispose();
    }

    public void OpenSettings()
    {
        if (Vm is null) return;
        SettingsLayer.DataContext = new SettingsViewModel(Vm.Themes, Vm.Session.Paths, Vm.Session.Protector) { Session = Vm.Session };
        SettingsLayer.IsVisible = true;
    }

    void SettingsClick(object? sender, RoutedEventArgs e) => OpenSettings();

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
