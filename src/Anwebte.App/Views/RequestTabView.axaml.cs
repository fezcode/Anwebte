using Anwebte.App.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Anwebte.App.Views;

public partial class RequestTabView : UserControl
{
    public RequestTabView()
    {
        InitializeComponent();
        UrlEditor.Submitted += (_, _) => Vm?.SendCommand.Execute(null);
    }

    RequestTabViewModel? Vm => DataContext as RequestTabViewModel;

    void ReloadClick(object? sender, RoutedEventArgs e) => Vm?.ReloadFromDisk();
    void KeepMineClick(object? sender, RoutedEventArgs e) => Vm?.KeepMine();
    void UndoCurlClick(object? sender, RoutedEventArgs e) => Vm?.UndoCurlPaste();
    async void LoadGrpcClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is RequestTabViewModel vm) await vm.LoadGrpcMethodsAsync();
    }

    async void AddProtoClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new Avalonia.Platform.Storage.FilePickerOpenOptions
        {
            Title = "Add the service's .proto files", AllowMultiple = true,
            FileTypeFilter = [new Avalonia.Platform.Storage.FilePickerFileType("Protocol Buffers") { Patterns = ["*.proto"] }],
        });
        var paths = files.Select(f => Avalonia.Platform.Storage.StorageProviderExtensions.TryGetLocalPath(f)).OfType<string>().ToList();
        if (paths.Count > 0) await vm.AddProtoFilesAsync(paths);
    }

    void RemoveProtoClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is string file) Vm?.RemoveProtoFile(file); }
    async void UseReflectionClick(object? sender, RoutedEventArgs e) { if (Vm is { } vm) await vm.UseServerReflectionAsync(); }

    /// <summary>Opening an empty method list loads the methods (from the .proto files, or by asking the server).</summary>
    async void GrpcMethodsOpened(object? sender, EventArgs e)
    {
        if (Vm is { GrpcMethods.Count: 0, IsLoadingGrpc: false } vm) await vm.LoadGrpcMethodsAsync();
    }

    void GrpcTemplateClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as RequestTabViewModel)?.FillGrpcTemplate();

    void CancelClick(object? sender, RoutedEventArgs e) => Vm?.Cancel();
    void SaveClick(object? sender, RoutedEventArgs e) => Vm?.Save();
    void UseEnvironmentClick(object? sender, RoutedEventArgs e) { if ((sender as Control)?.DataContext is Anwebte.Core.Model.EnvironmentDef env) Vm?.UseEnvironment(env); }

    async void CopyCodeClick(object? sender, RoutedEventArgs e)
    {
        if (Vm is { } vm && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(vm.CodeText);
    }

    public void FocusUrl() => UrlEditor.Focus();

    protected override void OnAttachedToVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AppSettings.Changed += SettingsChanged;
        ApplyLayout(AppSettings.Current.ResponseBeside);
    }

    protected override void OnDetachedFromVisualTree(Avalonia.VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        AppSettings.Changed -= SettingsChanged;
    }

    void SettingsChanged(AppSettings s) => ApplyLayout(s.ResponseBeside);

    /// <summary>Stacked (response below) or beside (response on the right).</summary>
    void ApplyLayout(bool beside)
    {
        Split.RowDefinitions.Clear();
        Split.ColumnDefinitions.Clear();
        if (beside)
        {
            Split.ColumnDefinitions.AddRange([new ColumnDefinition(GridLength.Star), new ColumnDefinition(5, GridUnitType.Pixel), new ColumnDefinition(GridLength.Star)]);
            foreach (var c in new Control[] { SectionTabs, Splitter, ResponseHost, ResponseEmpty, SocketHost }) Grid.SetRow(c, 0);
            Grid.SetColumn(SectionTabs, 0);
            Grid.SetColumn(Splitter, 1);
            Grid.SetColumn(ResponseHost, 2);
            Grid.SetColumn(ResponseEmpty, 2);
            Grid.SetColumn(SocketHost, 2);
            Splitter.ResizeDirection = GridResizeDirection.Columns;
            Splitter.Width = 1;
            Splitter.Height = double.NaN;
            Splitter.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
            Splitter.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch;
        }
        else
        {
            Split.RowDefinitions.AddRange([new RowDefinition(GridLength.Star), new RowDefinition(5, GridUnitType.Pixel), new RowDefinition(GridLength.Star)]);
            foreach (var c in new Control[] { SectionTabs, Splitter, ResponseHost, ResponseEmpty, SocketHost }) Grid.SetColumn(c, 0);
            Grid.SetRow(SectionTabs, 0);
            Grid.SetRow(Splitter, 1);
            Grid.SetRow(ResponseHost, 2);
            Grid.SetRow(ResponseEmpty, 2);
            Grid.SetRow(SocketHost, 2);
            Splitter.ResizeDirection = GridResizeDirection.Rows;
            Splitter.Height = 1;
            Splitter.Width = double.NaN;
            Splitter.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch;
            Splitter.VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
        }
    }

    async void SaveExampleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not RequestTabViewModel tab || TopLevel.GetTopLevel(this) is not Window owner) return;
        ExamplesButton.Flyout?.Hide();
        var status = tab.Response?.StatusText ?? "";
        var name = await Dialogs.PromptAsync(owner, "Save example", "Name", status.Length > 0 ? status : "Example", "Save");
        if (name is not null) await tab.SaveAsExampleAsync(name);
    }

    void ShowExampleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is RequestTabViewModel tab && (sender as Control)?.DataContext is Anwebte.Core.Model.ExampleSpec ex)
        {
            ExamplesButton.Flyout?.Hide();
            tab.ShowExample(ex);
        }
    }

    async void DeleteExampleClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not RequestTabViewModel tab || (sender as Control)?.DataContext is not Anwebte.Core.Model.ExampleSpec ex
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        ExamplesButton.Flyout?.Hide();
        if (await Dialogs.ConfirmAsync(owner, "Delete example", $"Delete the example \"{ex.Name}\"?", "Delete")) await tab.DeleteExampleAsync(ex);
    }

    void PreSnippetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Snippet(sender, pre: true);
    void TestSnippetClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Snippet(sender, pre: false);

    void Snippet(object? sender, bool pre)
    {
        if (DataContext is not RequestTabViewModel tab || (sender as Control)?.DataContext is not ScriptSnippet snippet) return;
        (pre ? PreSnippetsButton : TestSnippetsButton).Flyout?.Hide();
        tab.InsertSnippet(snippet, pre);
    }

    void AddAssertionClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as RequestTabViewModel)?.Checks.AddAssertion();
    void AddCaptureClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as RequestTabViewModel)?.Checks.AddCapture();

    void RemoveCheckClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is { } row) (DataContext as RequestTabViewModel)?.Checks.Remove(row);
    }

    async void ApproveSnapshotClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ExamplesButton.Flyout?.Hide();
        if (DataContext is RequestTabViewModel tab) await tab.ApproveSnapshotAsync();
    }

    void RemoveSnapshotClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        ExamplesButton.Flyout?.Hide();
        (DataContext as RequestTabViewModel)?.RemoveSnapshot();
    }

    void SaveSnapshotIgnoreClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as RequestTabViewModel)?.SaveSnapshotIgnore();

    void BenchmarkClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => (DataContext as RequestTabViewModel)?.RequestBenchmark();

    async void ConnectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (DataContext is RequestTabViewModel tab) await tab.Socket.ConnectAsync(); }
    async void DisconnectClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (DataContext is RequestTabViewModel tab) await tab.Socket.DisconnectAsync(); }
    async void SendMessageClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) { if (DataContext is RequestTabViewModel tab) await tab.Socket.SendAsync(); }

    void UseSavedClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is RequestTabViewModel tab && (sender as Control)?.DataContext is Anwebte.Core.Model.SavedMessage m) tab.Socket.UseSaved(m);
    }

    void RemoveSavedClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is RequestTabViewModel tab && (sender as Control)?.DataContext is Anwebte.Core.Model.SavedMessage m) tab.Socket.RemoveSaved(m);
    }

    async void SaveMessageClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not RequestTabViewModel tab || TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = await Dialogs.PromptAsync(owner, "Save message", "Name", "Message", "Save");
        if (name is not null) tab.Socket.SaveComposer(name);
    }
}
