using Avalonia.Platform.Storage;
using Anwebte.App.ViewModels;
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
                MaximizeGlyph.Text = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        };
    }

    MainWindowViewModel? Vm => DataContext as MainWindowViewModel;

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

    void EnvButtonClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        foreach (var choice in vm.EnvironmentChoices)
        {
            var item = new MenuItem { Header = choice.Name };
            item.Click += (_, _) => vm.SelectEnvironment(choice);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var globals = new MenuItem { Header = "Edit globals" };
        globals.Click += (_, _) => vm.OpenEnvironment(null);
        menu.Items.Add(globals);
        var add = new MenuItem { Header = "New environment" };
        add.Click += (_, _) => vm.NewEnvironment();
        menu.Items.Add(add);
        menu.ShowAt(EnvButton);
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
